namespace UnityAssetExplorer.Core.Assets.Common.Managed;

/// <summary>
/// Resolves the managed assembly folder strictly from the folder the user selected in the host UI.
/// UAE never searches sibling folders, <c>*_Data</c> folders or parent directories on its own:
/// assemblies are only ever read from an explicit user choice.
/// </summary>
public static class ManagedAssemblyDirectory
{
    /// <summary>Returns the explicitly selected folder when it still exists; otherwise <see langword="null"/>.</summary>
    public static string? ResolveSelected(string? selectedDirectory)
        => !string.IsNullOrWhiteSpace(selectedDirectory) && Directory.Exists(selectedDirectory)
            ? selectedDirectory
            : null;
}
