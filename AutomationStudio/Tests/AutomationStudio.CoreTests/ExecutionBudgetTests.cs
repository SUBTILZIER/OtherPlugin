using AutomationStudioWpf.Runtime;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExecutionBudgetTests
{
    [TestMethod]
    public void AManualScopeMasksThePreviousLimitAndRestoresItOnExit()
    {
        using var timed = new ExecutionBudget(TimeSpan.FromMilliseconds(60), default);
        using (var manual = new ExecutionBudget(null, default))
        {
            Assert.IsTrue(timed.Token.WaitHandle.WaitOne(3000));
            Assert.IsFalse(manual.Token.CanBeCanceled);
            Assert.IsFalse(ExecutionBudget.CurrentToken.CanBeCanceled);
            ExecutionBudget.Checkpoint(default);
        }
        Assert.ThrowsExactly<OperationCanceledException>(() => ExecutionBudget.Checkpoint(default));
    }

    [TestMethod]
    public void QueueingAndRecoveryDoNotGrantMoreTime()
    {
        using var timeout = new ExecutionBudget(TimeSpan.FromMilliseconds(70), default);
        var gate = new DeviceGate(() => timeout.Token.WaitHandle.WaitOne(3000));
        var holds = new ExecutionHolds();
        int attempts = 0;
        Assert.ThrowsExactly<OperationCanceledException>(() => gate.Run(holds, default, () => attempts++));
        Assert.AreEqual(0, attempts);
        gate.Run(holds, default, () => attempts++, cleanup: true);
        Assert.AreEqual(1, attempts);
    }

    [TestMethod]
    public void EarlierExpirationsAndRemovedTasksDoNotAffectLongRunningPeers()
    {
        using var user = new CancellationTokenSource();
        using var first = new ExecutionBudget(TimeSpan.FromHours(999), user.Token);
        var timeouts = new List<CancellationToken>();
        for (int i = 0; i < 100; i++)
        {
            using var early = new ExecutionBudget(TimeSpan.FromSeconds(1), default);
            timeouts.Add(early.Token);
        }
        using (var next = new ExecutionBudget(TimeSpan.FromMilliseconds(40), default))
        {
            Assert.IsTrue(next.Token.WaitHandle.WaitOne(3000));
            Assert.IsTrue(next.Expired);
        }
        Assert.IsFalse(timeouts.Any(t => t.IsCancellationRequested));
        Assert.IsFalse(first.Token.IsCancellationRequested);
        Assert.IsFalse(first.Expired);
        user.Cancel();
        Assert.IsTrue(first.Token.IsCancellationRequested);
        Assert.IsFalse(first.Expired);
    }

    [TestMethod]
    public void AnExpiredGestureCannotPassWhileTheClockIsSignallingAnotherRun()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var peer = new ExecutionBudget(TimeSpan.FromMilliseconds(100), default);
        using var block = peer.Token.Register(() => { started.Set(); release.Wait(3000); });
        try
        {
            Assert.IsTrue(started.Wait(3000));
            using var next = new ExecutionBudget(TimeSpan.FromMilliseconds(20), default);
            CancellationWait.WaitOrThrow(40, default);
            Assert.IsTrue(next.Expired);
            bool sent = false;
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                new DeviceGate().Run(new ExecutionHolds(), default, () => sent = true));
            Assert.IsFalse(sent);
            Assert.IsTrue(next.Token.IsCancellationRequested);
        }
        finally { release.Set(); }
    }
}
