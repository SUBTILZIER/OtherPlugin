using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

// Inspect execution paths, not data links or every node on the canvas.
// Never evaluate a condition, draw a sample, or start an adapter here.
internal static class ContinuousInputs
{
    [Flags]
    internal enum Effects { None = 0, Sends = 1, Holds = 2, Repeats = 4, InfiniteLoop = 8, Waits = 16 }

    // Summary only: it can prove that no input policy is needed, never that
    // an input is reachable. Include legacy default-press actions and combine
    // facts across the script, called functions and auxiliary events.
    internal static Effects Classify(NodeFileModel node)
    {
        if (node.Disabled || NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey) is not { } kind) return Effects.None;
        if (kind is NodeKind.Keyboard or NodeKind.MouseClick or NodeKind.KeyChord)
        {
            if (string.Equals(node.NodeTypeKey, "mouse_double_click", StringComparison.OrdinalIgnoreCase))
                return Effects.Sends;
            var mode = Enum.TryParse<PressReleaseMode>(node.OperationMode, true, out var action) ? action :
                kind == NodeKind.KeyChord ? PressReleaseMode.Click : PressReleaseMode.Press;
            return Effects.Sends | (node.TriggerCount == 0 ? Effects.Repeats : Effects.None) |
                (mode == PressReleaseMode.Press ? Effects.Holds : Effects.None);
        }
        if (kind == NodeKind.MouseMove) return Effects.Sends;
        if (kind == NodeKind.ScrollWheel)
        {
            var action = Enum.TryParse<ScrollWheelAction>(node.ScrollAction, true, out var scroll)
                ? scroll : ScrollWheelAction.ScrollForward;
            if (action == ScrollWheelAction.Press) return Effects.Sends | Effects.Holds;
            return node.ScrollDuration == 0 && action != ScrollWheelAction.Release
                ? Effects.Sends | Effects.Repeats : Effects.Sends;
        }
        if (kind == NodeKind.WhileLoop &&
            Enum.TryParse<WhileLoopMode>(node.WhileLoopMode ?? node.ScrollAction, true, out var loop) &&
            loop == WhileLoopMode.Infinite) return Effects.InfiniteLoop;
        return FlowSemantics.MayBlock(kind) ? Effects.Waits : Effects.None;
    }

    internal static bool Candidate(ContentAssetViewModel asset) =>
        asset.EventGraphs.Concat(asset.Functions).Any(g => g.Graph.Nodes.Any(n =>
            (Classify(n) & (Effects.Repeats | Effects.InfiniteLoop)) != 0));

    private static bool NeedsAnalysis(GraphWorkspaceReadModel model, string assetId)
    {
        var facts = Effects.None;
        foreach (string id in model.GetMainEventReachability(assetId).GraphIds)
        {
            facts |= model.DependencyIndex.FindGraph(id)?.InputEffects ?? Effects.None;
            if ((facts & Effects.Repeats) != 0 ||
                (facts & (Effects.Sends | Effects.InfiniteLoop)) == (Effects.Sends | Effects.InfiniteLoop) ||
                (facts & (Effects.Holds | Effects.Waits)) == (Effects.Holds | Effects.Waits)) return true;
        }
        // A finite gesture can repeat indefinitely via an ordinary execution
        // wire (including a jump or a called graph), without a While node.
        return (facts & Effects.Sends) != 0 && model.ConfiguredPlan(assetId).MayReenter;
    }

    internal static bool NeedsStop(ScriptRunSettings settings) =>
        (settings.LoopMode != ScriptLoopMode.Duration ||
            settings.DurationHours == 0 && settings.DurationMinutes == 0 && settings.DurationSeconds == 0) &&
        (HotkeyAddress.Resolve(settings.StopHotkey) == null ||
            ScriptHotkeyService.SameHotkey(settings.StartHotkey, settings.StopHotkey));

    internal static string Message(string name, string node) =>
        $"「{name}」中的「{node}」可能持续发送输入或保持按下。请设置独立的终止热键，或改为按时长运行。";

    internal static string? Find(GraphWorkspaceReadModel model, string assetId) => Find(model, assetId, out _);

    internal static string? Find(GraphWorkspaceReadModel model, string assetId, out LoopBounds? bounds)
    {
        bounds = null;
        if (model.DependencyIndex.GetMainEvent(assetId) == null) return null;
        if (!NeedsAnalysis(model, assetId)) return null;
        var preflight = model.ConfiguredPlan(assetId);
        if (preflight.MainPlan is not { } main || preflight.AssetLibrary is not { } assets) return null;
        return ScriptFlow.Inspect(main, assets, out bounds);
    }

    // A hotkey caller normally runs the same immutable plan it preflighted.
    // A replaced or rebuilt plan is checked on its own merits; matching IDs
    // alone never grant the replacement the previous loop allowance.
    internal static LoopBounds? ResolveBounds(LoopBounds? prior, GraphExecutionPlan main, RuntimeAssetLibrary assets)
    {
        if (prior != null && prior.Matches(main, assets)) return prior;
        ScriptFlow.Inspect(main, assets, out var bounds);
        return bounds;
    }
}
