using System.IO;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class TestDataIsolation
{
    private static string? _root;

    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        string root = Path.Combine(ReleaseTestEnvironment.AllowedRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ReleaseTestEnvironment.MarkerFileName), ReleaseTestEnvironment.MarkerContent);
        Environment.SetEnvironmentVariable("AUTOMATION_STUDIO_LIBRARY_DIR", null);
        ApplicationPaths.ConfigureReleaseTestRoot(root);
        _root = root;
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (_root == null || _root != ApplicationPaths.ReleaseTestRoot) return;
        if (!Logger.FinishFileWrites(TimeSpan.FromSeconds(5))) return;
        if (ReleaseTestEnvironment.ValidateRoot(_root) == _root) Directory.Delete(_root, recursive: true);
    }
}
