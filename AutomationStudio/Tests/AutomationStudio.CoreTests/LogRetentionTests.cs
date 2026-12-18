using System.IO;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class LogRetentionTests
{
    private static string TestDirectory() =>
        Directory.CreateDirectory(Path.Combine(ApplicationPaths.ReleaseTestRoot!, Guid.NewGuid().ToString("N"))).FullName;

    [TestMethod]
    public void LongHourRollsFilesWithoutDroppingLinesAcrossMidnight()
    {
        string root = TestDirectory();
        var store = new LogFileStore(root, 15, 90);
        var hour = DateTime.Today.AddHours(23);
        store.Append(hour, "中文一\n");
        store.Append(hour, "中文二\n");
        store.Append(hour.AddHours(1), "次日\n");
        string current = Path.Combine(root, LogFileStore.FileName(hour));
        string tomorrow = Path.Combine(root, LogFileStore.FileName(hour.AddHours(1)));
        Assert.AreEqual("中文一\n", File.ReadAllText(Directory.GetFiles(root, "*.part-*.txt").Single()));
        Assert.AreEqual("中文二\n", File.ReadAllText(current));
        Assert.AreEqual("次日\n", File.ReadAllText(tomorrow));
        Assert.AreEqual(3, Directory.GetFiles(root).Length);
    }

    [TestMethod]
    public void CleanupTouchesOnlyManagedFilesAndPreservesNewest()
    {
        string root = TestDirectory();
        var hour = DateTime.Now;
        string unrelated = Path.Combine(root, "Log_个人工作记录.txt");
        string unsupported = Path.Combine(root, "Log_2025_01_01_02.part-other.txt");
        string expired = Path.Combine(root, LogFileStore.FileName(hour.AddDays(-8)));
        foreach (string file in new[] { unrelated, unsupported, expired })
        {
            File.WriteAllText(file,"preserve");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-8));
        }
        var store = new LogFileStore(root, 8, 24);
        for (int i = 0; i < 9; i++) store.Append(hour, $"line-{i:D2}\n");
        Assert.AreEqual("preserve", File.ReadAllText(unrelated));
        Assert.AreEqual("preserve", File.ReadAllText(unsupported));
        Assert.IsFalse(File.Exists(expired));
        Assert.AreEqual("line-08\n", File.ReadAllText(Path.Combine(root,LogFileStore.FileName(hour))));
        var segments = Directory.GetFiles(root, "*.part-*.txt").Where(p => p != unsupported).ToArray();
        Assert.HasCount(2, segments);
        Assert.AreEqual(16L, segments.Sum(p => new FileInfo(p).Length));
    }
}
