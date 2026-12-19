using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Controls;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class VisionDeadlineTests
{
    [TestMethod]
    public void PollsUseTheFullBudgetButDoNotAcceptALateSuccess()
    {
        int queries = 0;
        Assert.IsTrue(new WaitDeadline(0).WaitFor(ms =>
        {
            Assert.AreEqual(int.MaxValue, ms);
            return ++queries == 3;
        }, default));
        Assert.AreEqual(3, queries);
        Assert.AreEqual(int.MaxValue, new WaitDeadline(TimeSpan.FromDays(40)).Slice(int.MaxValue));

        var shortWait = new WaitDeadline(TimeSpan.FromMilliseconds(10));
        Assert.IsFalse(shortWait.WaitFor(_ =>
        {
            CancellationWait.WaitOrThrow(25, default);
            return true;
        }, default));
        Assert.IsFalse(shortWait.WaitFor(_ => throw new AssertFailedException("Late poll."), default));

        using var stop = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() => new WaitDeadline(1000).WaitFor(_ =>
        {
            stop.Cancel();
            return true;
        }, stop.Token));
    }

    [TestMethod]
    public void PipeCompletionCannotRestartAnExpiredBudget()
    {
        var ok = Task.FromResult("ok");
        var output = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deadline = new WaitDeadline(12);
        Assert.IsFalse(PythonEnvironmentService.TryDrainOutput(ok, output.Task, deadline, default, out _, out _));
        output.SetResult("");
        Assert.IsFalse(PythonEnvironmentService.TryDrainOutput(ok, output.Task, deadline, default, out _, out _));
        Assert.IsTrue(PythonEnvironmentService.TryDrainOutput(ok, output.Task, new WaitDeadline(5000), default,
            out var text, out _));
        Assert.AreEqual("ok", text);
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            PythonEnvironmentService.TryDrainOutput(ok, ok, new WaitDeadline(5000), new(true), out _, out _));
    }

    private sealed class Payload(Action onRead)
    {
        public string Message { get { onRead(); return "probe"; } }
    }

    // No Python validation, process or desktop. Cancellation/expiry must
    // win before even looking up an executable, for both protocol paths.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PreDispatchCancellationAndTimeoutAreNotSentToAWorker(bool persistent)
    {
        using var environment = new PythonEnvironmentService();
        var adapter = new PythonScriptAdapter(environment);
        var fixture = typeof(VisionDeadlineTests).Assembly.Location;
        PythonScriptResult Run(Action read, int budget, CancellationToken ct = default) => persistent
            ? environment.Vision.Execute(fixture, new Payload(read), new WaitDeadline(budget), ct)
            : adapter.RunJsonScript(fixture, new Payload(read), TimeSpan.FromMilliseconds(budget), ct);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() => Run(stop.Cancel, 5000, stop.Token));
        var result = Run(() => CancellationWait.WaitOrThrow(30, default), 10);
        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.TimedOut, result.Message);
        Assert.IsNull(environment.Vision.ProcessId);
    }

    [TestMethod]
    public void NonPositiveAdapterTimeoutDoesNotMeanAnUnlimitedProcess()
    {
        using var environment = new PythonEnvironmentService();
        var adapter = new PythonScriptAdapter(environment);
        var payload = new Payload(() => throw new AssertFailedException("Should not serialize."));
        foreach (var span in new[] { TimeSpan.Zero, TimeSpan.FromTicks(-1) })
        {
            var result = adapter.RunJsonScript(typeof(VisionDeadlineTests).Assembly.Location, payload, span, default);
            Assert.IsFalse(result.Success);
            Assert.IsTrue(result.TimedOut);
        }
    }

    [STATestMethod]
    public void PreviewOnlyDrawsTheFileTheWorkerActuallyRead()
    {
        string path = Path.Combine(ApplicationPaths.ReleaseTestRoot!, "source-" + Guid.NewGuid().ToString("N") + ".bmp");
        string Write(Color color)
        {
            using var image = new Bitmap(16, 9);
            using (var g = Graphics.FromImage(image)) g.Clear(color);
            image.Save(path, ImageFormat.Bmp);
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }
        var first = Write(Color.Lime);
        Assert.IsNotNull(EditorSurfaceControl.ReadLocalThumbnail(path, expectedHash: first));
        var second = Write(Color.Navy);
        Assert.IsNull(EditorSurfaceControl.ReadLocalThumbnail(path, expectedHash: first));
        Assert.IsNotNull(EditorSurfaceControl.ReadLocalThumbnail(path, expectedHash: second));
    }

    [STATestMethod]
    public void HitTooltipAndSummaryAgreeOnNonPerfectValues()
    {
        const string json = """
            {"found":true,"sourceHash":"abc","score":0.9999999999999999,"sourceWidth":10,"sourceHeight":20,
             "matches":[{"centerX":4,"centerY":5,"score":0.9999999999999999}]}
            """;
        var report = ImageRecognitionReport.Parse(json);
        var preview = new ImageMatchPreview();
        preview.Show(report);
        Assert.AreEqual("abc", report.SourceHash);
        StringAssert.Contains(report.Summary, "非满分");
        StringAssert.Contains(preview.ToolTip.ToString()!, "非满分");
        StringAssert.Contains(ImageRecognitionReport.Similarity(1), "100");
    }
}
