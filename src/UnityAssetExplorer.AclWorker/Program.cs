using NativeAclWorker = UnityAssetExplorer.Native.Assets.Animation.Acl.AclWorker;

namespace UnityAssetExplorer.AclWorker;

/// <summary>A console-only, single-request native decoder host. No App/WinForms/WPF dependency.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is not [var libraryPath])
        {
            Console.Error.WriteLine("This internal ACL worker requires one explicit local ACL library path.");
            return 2;
        }

        return NativeAclWorker.Run(libraryPath, Console.OpenStandardInput(), Console.OpenStandardOutput());
    }
}
