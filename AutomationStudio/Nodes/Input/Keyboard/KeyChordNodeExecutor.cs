using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Nodes.Input;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Input.Keyboard;

public sealed class KeyChordNodeExecutor : INodeExecutor
{
    private const int ClickHoldMs = 50;

    public NodeKind NodeKind => NodeKind.KeyChord;

    public NodeExecutionResult Execute(NodeExecutionRequest request)
    {
        string chord = request.Node.Text ?? string.Empty;
        if (KeyboardKeys.ParseChord(chord, out var keys) is { } error)
            return NodeExecutionResult.Fatal(error);
        if (keys.Length == 0)
        {
            request.Context.Set(request.Node.Id, "result", false);
            Logger.Warn("组合键：未设置按键。");
            return NodeExecutionResult.Warn($"已跳过节点：{request.Node.Title} 缺少组合键");
        }

        int interval = Math.Max(1, request.Node.TriggerIntervalMs);
        Logger.Info($"组合键：{string.Join("+", keys)} {request.Node.OperationMode}，触发 {TriggerRepeatRunner.CountLabel(request.Node.TriggerCount)}，间隔 {interval}ms");
        TriggerRepeatRunner.Run(
            request,
            interval,
            () => ExecuteChord(request, keys, request.Node.OperationMode));

        request.Context.Set(request.Node.Id, "result", true);
        return NodeExecutionResult.Ok($"组合键{string.Join("+", keys)}{request.Node.OperationMode}，触发 {TriggerRepeatRunner.CountLabel(request.Node.TriggerCount)}");
    }

    internal static void ExecuteChord(NodeExecutionRequest request, IReadOnlyList<string> keys, PressReleaseMode mode)
    {
        var keyboard = request.Adapters.Keyboard;
        var held = request.Context.Holds;
        var token = request.CancellationToken;
        token.ThrowIfCancellationRequested();
        if (mode == PressReleaseMode.Release)
        {
            Release(keys);
            return;
        }

        var acquired = new List<string>(keys.Count);
        bool keep = false;
        try
        {
            foreach (string key in keys)
            {
                token.ThrowIfCancellationRequested();
                byte physical = KeyboardKeys.PhysicalKey(key);
                // Borrow already held modifiers. An ordinary key still needs
                // a new key-down with the modifiers active. Press repeats a
                // held key without creating another hold or releasing it.
                if (mode == PressReleaseMode.Click && held.IsHeld(physical) &&
                    KeyboardKeys.IsModifier(physical)) continue;
                keyboard.ExecuteKey(key, PressReleaseMode.Press);
                if (held.PressKey(key)) acquired.Add(key);
            }
            if (mode == PressReleaseMode.Click) TriggerRepeatRunner.Wait(ClickHoldMs, token);
            token.ThrowIfCancellationRequested();
            keep = mode == PressReleaseMode.Press;
        }
        finally
        {
            // A cancelled partial press must not latch a modifier. Never
            // release a key borrowed from an earlier press in this run.
            if (!keep) Release(acquired);
        }

        void Release(IReadOnlyList<string> down)
        {
            RuntimeExecutionInputContext.ReleaseEach(down.Reverse(), key =>
            {
                if (held.AlreadyReleased(key)) return;
                keyboard.ExecuteKey(key, PressReleaseMode.Release);
                held.ReleaseKey(key);
            });
        }
    }
}
