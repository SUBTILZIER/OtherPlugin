using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Nodes;
using AutomationStudioWpf.Runtime;

internal static partial class Program
{
    // Run in a fresh process. Shutdown is intentionally irreversible; do
    // not reset the production gate or install any hooks for this check.
    private sealed class ShutdownFixture(ManualResetEventSlim entered) : IWindowAdapter, IProcessAdapter
    {
        internal int Waits, Starts;

        public WindowSelectionResult WaitWindowByProcessName(string name, int timeout, int interval, CancellationToken ct)
        {
            Interlocked.Increment(ref Waits);
            if (name == "waiting")
            {
                Require(timeout == 0, "The fixture needs an unbounded wait.");
                entered.Set();
                // Only the runtime's global shutdown token can wake this
                // call. No script cancellation or polling timer is wired.
                if (!ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Shutdown did not interrupt unbounded wait.");
                ct.ThrowIfCancellationRequested();
            }
            RuntimeShutdownGate.BeginShutdown();
            return new(true, name, "found");
        }

        public ProcessStartResult StartProgram(string path, int timeout, ProgramStartFailureAction action,
            int retries, CancellationToken ct)
        {
            Starts++;
            return new(true, "fixture", "started");
        }

        public WindowSelectionResult SelectWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult CloseWindowByProcessName(string name) => throw new NotSupportedException();
        public WindowSelectionResult WindowExists(string name) => throw new NotSupportedException();
        public WindowInfoResult GetForegroundWindowInfo() => throw new NotSupportedException();
        public List<string> GetRunningWindowNames() => throw new NotSupportedException();
    }

    private static void CheckShutdownGuard()
    {
        static void MustCancel(Action action, string description)
        {
            try { action(); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException($"Shutdown did not stop {description}.");
        }

        Require(!RuntimeShutdownGate.IsShutdownStarted, "Needs a fresh process.");
        string path = typeof(ShutdownFixture).Assembly.Location;
        using var entered = new ManualResetEventSlim();
        var fixture = new ShutdownFixture(entered);
        var adapters = new RuntimeAdapters(null!, null!, fixture, fixture, null!, null!);
        var runtime = new GraphRuntimeExecutor(adapters, NodeRegistry.CreateDefault());
        GraphExecutionPlan Plan(string name, int timeout) => new([
            GraphRuntimeNode.ForStart("start", "Start"),
            GraphRuntimeNode.ForCommon("wait", "Wait", NodeKind.WaitWindow, name, "", "", timeout, 50, 0, 0, false),
            GraphRuntimeNode.ForStartProgram("launch", "Launch", path, 20, ProgramStartFailureAction.None, 0)
        ], [
            new("start", "exec_out", PinKind.Execution, "wait", "exec_in", PinKind.Execution),
            new("wait", "exec_out", PinKind.Execution, "launch", "exec_in", PinKind.Execution)
        ]);

        // The stop token is not yet cancelled when the OS wait finishes.
        // No further node is allowed to run, even for opaque legacy adapters.
        var pending = Task.Factory.StartNew(() => runtime.Execute(Plan("waiting", 0), "."), TaskCreationOptions.LongRunning);
        Require(entered.Wait(5000), "Did not reach an unbounded wait.");
        var plan = Plan("fixture", 2000);
        MustCancel(() => runtime.Execute(plan, "."), "the active execution");
        MustCancel(() => pending.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(), "an unbounded wait");
        MustCancel(() => runtime.Execute(plan, "."), "a new execution");
        Require(fixture.Waits == 2 && fixture.Starts == 0, "A command ran after shutdown.");

        var gate = new DeviceGate();
        var holds = new ExecutionHolds();
        bool sent = false, cleaned = false;
        MustCancel(() => gate.Run(holds, default, () => sent = true), "a device action");
        gate.Run(holds, default, () => cleaned = true, cleanup: true);
        Require(!sent && cleaned, "Shutdown must prohibit gestures but allow cleanup.");

        var process = new ProcessAdapter(_ => { fixture.Starts++; return null; });
        MustCancel(() => process.StartProgram(path, 20, ProgramStartFailureAction.Retry, 2, default), "a launch");
        Require(fixture.Starts == 0, "A launch reached the mock OS after shutdown.");
        Console.WriteLine("PASS shutdown guard: unbounded wait, active graph, new graph, device gestures, cleanup and process launch");
    }
}
