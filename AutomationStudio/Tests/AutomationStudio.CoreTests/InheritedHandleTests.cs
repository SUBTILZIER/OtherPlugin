using System.Diagnostics;
using System.IO;
using AutomationStudioWpf.Services;
namespace AutomationStudio.CoreTests;
[TestClass]
public sealed class InheritedHandleTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void SuspendedChildInheritsOnlyItsOwnStandardHandles(bool input, bool output)
    {
        // Hold a separate exclusive, inheritable handle while the child is
        // created. No code in the child ever runs, and no Python is required.
        string path = Path.Combine(ApplicationPaths.ReleaseTestRoot!, Guid.NewGuid().ToString("N") + ".tmp");
        using var owner = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Inheritable);
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = ApplicationPaths.ReleaseTestRoot!,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = input,
            RedirectStandardOutput = output,
            RedirectStandardError = output
        };
        using var child = OwnedProcessHandle.Launch(info);
        try
        {
            Assert.IsFalse(child.Process.HasExited);
            owner.Dispose();
            // A duplicate inherited by the suspended process would keep the
            // exclusive native file handle alive even after the owner closes.
            using var reopened = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.AreEqual(input, child.StandardInput != null);
            Assert.AreEqual(output, child.StandardOutput != null);
            Assert.AreEqual(output, child.StandardError != null);
        }
        finally
        {
            Assert.IsTrue(PythonEnvironmentService.TerminateProcess(child.Process));
        }
    }
}
