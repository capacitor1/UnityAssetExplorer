namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Only requests whose possible output names overlap share a publication sequence. Independent
/// names never wait for an unrelated slow asset. Numeric suffix aliases belong to the same group.
/// </summary>
internal sealed class ExportCommitPlan
{
    private readonly IReadOnlyList<ExportPathClaim>?[] _paths;
    private readonly ExportCommitOrder?[] _orders;
    private readonly int[] _positions;
    private readonly bool[] _waitBeforeWrite;

    private ExportCommitPlan(IReadOnlyList<ExportPathClaim>?[] paths)
    {
        _paths = paths;
        _orders = new ExportCommitOrder?[paths.Length];
        _positions = new int[paths.Length];
        _waitBeforeWrite = new bool[paths.Length];
    }

    public static ExportCommitPlan Create(IReadOnlyList<ExportPathClaim>?[] paths,
        CancellationToken cancellationToken)
    {
        var plan = new ExportCommitPlan(paths);
        var parents = new int[paths.Length];
        var pathOwners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var directoryOwners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fileOwners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var unplanned = -1;
        var hasUnplanned = false;
        for (var index = 0; index < parents.Length; index++) parents[index] = index;

        for (var index = 0; index < paths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (paths[index] is not { } claims)
            {
                unplanned = index;
                hasUnplanned = true;
                continue;
            }

            foreach (var claim in claims)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Register(pathOwners, ExportPathPolicy.CollisionKey(claim.Path), index);
                if (claim.IsDirectory) Register(directoryOwners, claim.Path, index);
                else Register(fileOwners, ExportPathPolicy.CollisionKey(claim.Path), index);
            }
        }

        for (var index = 0; index < paths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (hasUnplanned)
            {
                Union(unplanned, index);
                // Unknown paths can also create a parent directory occupied by another output
                // file. Without declarations, even directory publication must stay ordered.
                plan._waitBeforeWrite[index] = true;
            }
            if (paths[index] is not { } claims) continue;
            foreach (var claim in claims)
            {
                if (claim.IsDirectory && fileOwners.TryGetValue(ExportPathPolicy.CollisionKey(claim.Path), out var fileOwner))
                    OrderDirectory(fileOwner, index);
                // Registering every directory claim first also covers a directory declared by a
                // later request, without retaining or rescanning all of its descendant claims.
                for (var parent = Path.GetDirectoryName(claim.Path); parent is not null;
                     parent = Path.GetDirectoryName(parent))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (directoryOwners.TryGetValue(parent, out var owner)) Union(owner, index);
                    if (fileOwners.TryGetValue(ExportPathPolicy.CollisionKey(parent), out var parentFileOwner))
                        OrderDirectory(parentFileOwner, index);
                }
            }
        }

        var groups = new Dictionary<int, List<int>>();
        for (var index = 0; index < paths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = Find(index);
            if (!groups.TryGetValue(root, out var members)) groups.Add(root, members = []);
            members.Add(index);
        }
        foreach (var members in groups.Values)
        {
            if (members.Count < 2) continue;
            var order = new ExportCommitOrder(members.Count);
            for (var position = 0; position < members.Count; position++)
            {
                plan._orders[members[position]] = order;
                plan._positions[members[position]] = position;
            }
        }
        return plan;

        void Register(Dictionary<string, int> owners, string path, int index)
        {
            if (owners.TryGetValue(path, out var owner)) Union(owner, index);
            else owners.Add(path, index);
        }

        void OrderDirectory(int fileOwner, int index)
        {
            Union(fileOwner, index);
            // Creating "name.ext/child" publishes the name before a file move. A commit-only
            // wait is too late to keep this file/directory collision deterministic.
            plan._waitBeforeWrite[index] = true;
        }

        int Find(int index)
        {
            var root = index;
            while (parents[root] != root) root = parents[root];
            while (parents[index] != index)
            {
                var next = parents[index];
                parents[index] = root;
                index = next;
            }
            return root;
        }

        void Union(int left, int right)
        {
            left = Find(left);
            right = Find(right);
            if (left != right) parents[Math.Max(left, right)] = Math.Min(left, right);
        }
    }

    public void ValidatePath(int index, string targetPath)
    {
        if (_paths[index] is not { } claims) return;
        var fullPath = Path.GetFullPath(targetPath);
        foreach (var claim in claims)
        {
            if (string.Equals(fullPath, claim.Path, StringComparison.OrdinalIgnoreCase)) return;
            if (claim.IsDirectory && fullPath.StartsWith(
                    Path.EndsInDirectorySeparator(claim.Path) ? claim.Path : claim.Path + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) return;
        }
        throw new InvalidDataException($"Exporter attempted an undeclared output path '{fullPath}'.");
    }

    public void WaitForTurn(int index, CancellationToken cancellationToken)
        => _orders[index]?.WaitForTurn(_positions[index], cancellationToken);

    public void WaitBeforeWrite(int index, CancellationToken cancellationToken)
    {
        if (_waitBeforeWrite[index]) WaitForTurn(index, cancellationToken);
    }

    public void Complete(int index) => _orders[index]?.Complete(_positions[index]);
}
