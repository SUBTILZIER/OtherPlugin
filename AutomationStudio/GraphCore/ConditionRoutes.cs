using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.GraphCore;

// An execution result is local to its invocation. Only a preceding action
// in that frame (or a successfully joined worker) can supply a required pin.
// This is a may-reach check, not a second executor: uncertain values remain
// guarded by RuntimeContext when a concrete branch runs.
internal sealed class ConditionRoutes
{
    private readonly GraphExecutionPlan _plan;
    private readonly ILookup<string, GraphRuntimeConnection> _outgoing;
    private readonly ILookup<string, GraphRuntimeConnection> _incoming;
    private readonly HashSet<string> _reachable;
    private readonly HashSet<string> _active;
    private readonly bool _dynamic;
    private readonly HashSet<string> _emptyLoops = new(StringComparer.Ordinal);
    private readonly HashSet<string> _repeats = new(StringComparer.Ordinal);
    private readonly HashSet<string> _oneShot = new(StringComparer.Ordinal);
    private readonly HashSet<string> _noGateValue = new(StringComparer.Ordinal);
    private readonly HashSet<string> _controlled;
    private readonly Dictionary<(string Gate, string Consumer), bool> _gateChecks = [];

    private ConditionRoutes(GraphExecutionPlan plan)
    {
        _plan = plan;
        // Reset/open/close/toggle are command ports. They change state
        // without traversing the gate's normal output or producing a value.
        var raw = IterationValidation.ExecutionRoutes(plan).ToArray();
        var commands = raw.Where(w => w.TargetPinName is "exec_reset" or "exec_open" or "exec_close" or "exec_toggle")
            .ToLookup(w => w.TargetNodeId, w => w.TargetPinName, StringComparer.Ordinal);
        var blocked = new HashSet<string>(StringComparer.Ordinal);
        _controlled = commands.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var node in plan.Nodes)
        {
            if (node.Disabled) continue;
            int? limit = node.NodeKind == NodeKind.DoN ? ScriptFlow.KnownGateLimit(plan, node) : null;
            if ((node.NodeKind == NodeKind.DoOnce || limit == 1) &&
                !commands[node.Id].Contains("exec_reset")) _oneShot.Add(node.Id);
            if (limit == 0)
            {
                blocked.Add(node.Id);
                if (node.NodeKind == NodeKind.DoN) _noGateValue.Add(node.Id);
            }
            if (node.NodeKind is NodeKind.Gate or NodeKind.DoOnce)
            {
                var defaults = FlowCatalog.Find(node.NodeKind)!.Defaults(node.ValueInputs);
                if (bool.TryParse(defaults["closed"], out bool closed) && closed &&
                    !commands[node.Id].Any(p => p is "exec_open" or "exec_toggle" or "exec_reset"))
                    blocked.Add(node.Id);
            }
            else if (IterationCatalog.IsLoop(node.NodeKind))
            {
                // Empty ranges/arrays never test even their first condition.
                // Invalid bounds are diagnosed by IterationValidation itself.
                try
                {
                    long? count = ScriptFlow.KnownLoopCount(plan, node);
                    if (count == 0) _emptyLoops.Add(node.Id);
                    else if (count > 1) _repeats.Add(node.Id);
                }
                catch (FormatException) { }
            }
        }
        var edges = raw.Where(w => !commands[w.TargetNodeId].Contains(w.TargetPinName) &&
            !blocked.Contains(w.SourceNodeId) &&
            (w.SourcePinName != FlowSemantics.Body || !_emptyLoops.Contains(w.SourceNodeId))).ToArray();
        _outgoing = edges.ToLookup(e => e.SourceNodeId, StringComparer.Ordinal);
        _incoming = edges.ToLookup(e => e.TargetNodeId, StringComparer.Ordinal);
        _reachable = Reachable(false);
        _active = Reachable(true);
        _dynamic = plan.Nodes.Any(n => _reachable.Contains(n.Id) && DynamicJump(n));
    }

    internal static void Check(GraphExecutionPlan plan, List<GraphValidationIssue> issues)
    {
        ConditionRoutes? routes = null;
        foreach (var node in plan.Nodes)
        {
            if (node.Disabled) continue;
            foreach (var input in plan.Index.GetNonExecutionInputs(node.Id))
            {
                string pin = input.TargetPinName;
                if (RequiredPin(node, input) is not { } label) continue;
                foreach (var (producer, output) in RequiredProducers(plan, input))
                {
                    // Only the pre-test can use this pass's index/item. The
                    // loop budget and collection are evaluated before entry.
                    if (producer.Id == node.Id && IterationCatalog.IsLoop(node.NodeKind) &&
                        pin == FlowSemantics.Condition(node.NodeKind)) continue;
                    routes ??= new(plan);
                    if (routes._emptyLoops.Contains(node.Id) && pin == FlowSemantics.Condition(node.NodeKind)) continue;
                    if (routes.CheckProducer(node, producer, output, label) is { } issue)
                        issues.Add(issue);
                }
            }
        }
    }

    // Include only inputs whose missing upstream value would terminate the
    // chain. A missing image/coordinate, for instance, may legitimately skip
    // an action. DoN's reset command doesn't read its limit either.
    private static string? RequiredPin(GraphRuntimeNode node, GraphRuntimeConnection wire)
    {
        var kind = node.NodeKind;
        string pin = wire.TargetPinName;
        if (IterationCatalog.IsLoop(kind) && pin == FlowSemantics.Condition(kind)) return "条件";
        return kind switch
        {
            NodeKind.If or NodeKind.WaitUntil when pin == "condition" => "条件",
            NodeKind.WaitUntil when pin == WaitInputs.Timeout => "超时时间",
            NodeKind.WaitUntil when pin == WaitInputs.Interval => "检查间隔",
            NodeKind.SwitchInteger or NodeKind.SwitchString when pin == "selection" => "选择值",
            NodeKind.Delay when pin == "delay_ms" => "时长",
            NodeKind.DoN when pin == "limit" => "放行次数",
            NodeKind.ForLoop when pin == "loop_count" => "循环次数",
            NodeKind.WhileLoop when node.WhileLoopMode != WhileLoopMode.Infinite && pin == "max_iterations" => "最大次数",
            NodeKind.ForRange => IterationCatalog.RangeInputs.FirstOrDefault(p => p.Name == pin)?.Label,
            NodeKind.ForEachLoop when pin == "items" => "数组",
            NodeKind.ToDo when pin == "target_title" => "目标名称",
            NodeKind.ToDo when pin == "target_number" => "目标编号",
            NodeKind.FunctionCall or NodeKind.CustomEventCall or NodeKind.FunctionReturn
                when wire.TargetPinKind == PinKind.Boolean => "布尔参数",
            _ => null
        };
    }

    private static IEnumerable<(GraphRuntimeNode, string)> RequiredProducers(GraphExecutionPlan plan,
        GraphRuntimeConnection input)
    {
        var pending = new Stack<GraphRuntimeConnection>();
        var seen = new HashSet<(string Id, string Pin)>();
        pending.Push(input);
        while (pending.TryPop(out var wire))
        {
            if (wire.SourcePinName == IterationCatalog.ConditionExit || !seen.Add((wire.SourceNodeId, wire.SourcePinName)) ||
                plan.Index.GetNode(wire.SourceNodeId) is not { } source) continue;
            if (source.NodeKind != NodeKind.Reroute && !NodeTraits.IsPure(source.NodeKind))
            {
                yield return (source, wire.SourcePinName);
                continue;
            }
            foreach (var upstream in plan.Index.GetNonExecutionInputs(source.Id))
            {
                string pin = upstream.TargetPinName;
                if (source.NodeKind == NodeKind.ArrayShuffle && pin == "seed" ||
                    source.NodeKind is NodeKind.ArraySet or NodeKind.ArrayInsert && pin == "item") continue;
                if (IterationValidation.AlwaysRead(plan, source, pin)) pending.Push(upstream);
            }
        }
    }

    private static bool Entry(GraphRuntimeNode n) => n.NodeKind is
        NodeKind.Start or NodeKind.CustomEvent or NodeKind.FunctionEntry;

    private bool DynamicJump(GraphRuntimeNode n) =>
        n.NodeKind == NodeKind.ToDo && _plan.Index.StaticJump(n) == null;

    // Keep possible sources on both sides of a switch, but do not diagnose
    // consumers parked behind an unselected literal branch.
    private HashSet<string> Reachable(bool selectedOnly)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(_plan.Nodes.Where(Entry).Select(n => n.Id));
        while (pending.TryPop(out var id))
        {
            if (!seen.Add(id) || _plan.Index.GetNode(id) is not { } n) continue;
            string? selected = selectedOnly ? ScriptFlow.KnownPath(_plan, n) : null;
            foreach (var edge in _outgoing[id])
                if (selected == null || edge.SourcePinName == selected) pending.Push(edge.TargetNodeId);
        }
        return seen;
    }

    private bool BlockedByCommand(GraphRuntimeNode consumer, GraphRuntimeNode source)
    {
        // Only query gates on the producer's unique incoming chain. Never
        // impose the history of a different entry, caller or sibling worker.
        if (_controlled.Count == 0 || _dynamic || _plan.Index.FirstNode(NodeKind.MultiThread) != null) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var n = source; seen.Add(n.Id);)
        {
            if (_controlled.Contains(n.Id) && n.NodeKind is NodeKind.Gate or NodeKind.DoN or NodeKind.DoOnce
                && _plan.Index.IsJoin(n.Id) && n.Id != consumer.Id)
            {
                var key = (n.Id, consumer.Id);
                if (!_gateChecks.TryGetValue(key, out bool blocked))
                    _gateChecks[key] = blocked = ScriptFlow.NeverPassedBefore(_plan, n.Id, consumer.Id);
                if (blocked) return true;
            }
            var incoming = _incoming[n.Id];
            if (incoming.Count() != 1 || _plan.Index.GetNode(incoming.First().SourceNodeId) is not { } parent) break;
            n = parent;
        }
        return false;
    }

    private GraphValidationIssue? CheckProducer(GraphRuntimeNode consumer, GraphRuntimeNode source, string output, string label)
    {
        if (!_active.Contains(consumer.Id)) return null;
        if (BlockedByCommand(consumer, source))
            return new(GraphValidationSeverity.Error,
                $"「{consumer.Title}」的{label}依赖「{source.Title}」，读取前门控未放行或已被重新触发。请调整门控顺序或先保存到变量。")
                { NodeId = consumer.Id };
        if (output == "count" && _noGateValue.Contains(source.Id))
            return new(GraphValidationSeverity.Error, $"「{consumer.Title}」的{label}依赖「{source.Title}」的次数，但该门控不会放行。")
                { NodeId = consumer.Id };
        // Disabled actions provide a false result flag, not a value payload.
        if (source.Disabled && output != "result" && !output.StartsWith("__", StringComparison.Ordinal))
            return new(GraphValidationSeverity.Error, $"「{consumer.Title}」的{label}依赖已禁用的「{source.Title}」，本次不会产生所需的值。")
                { NodeId = consumer.Id };
        bool supplied = false, skipped = false, repeatable = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var before = new Stack<string>();
        var prior = new Stack<(string Id, bool Repeated, bool Once)>();
        before.Push(consumer.Id);
        while (before.TryPop(out var id))
        {
            if (!seen.Add(id) || _plan.Index.GetNode(id) is not { } node) continue;
            if (Entry(node)) { skipped = true; continue; }
            foreach (var edge in _incoming[id])
            {
                if (!_dynamic && !_reachable.Contains(edge.SourceNodeId)) continue;
                if (_plan.Index.GetNode(edge.SourceNodeId) is not { } parent) continue;
                string port = edge.SourcePinName;
                if (parent.Id == source.Id && source.Id != consumer.Id)
                {
                    if (parent.NodeKind == NodeKind.MultiThread && IsWorker(port)) skipped = true;
                    else supplied = true;
                    continue;
                }
                if (DynamicJump(parent) && parent.ReturnAfterTarget) return null;
                if (_oneShot.Count != 0 && _repeats.Contains(parent.Id)) repeatable = true;
                foreach (var other in _outgoing[parent.Id])
                    if (Earlier(parent.NodeKind, other.SourcePinName, port))
                        prior.Push((other.TargetNodeId, false, false));
                before.Push(parent.Id);
            }
        }
        if (!skipped) return null;

        // An earlier sibling can supply the result even without an ordinary
        // wire from it to the consumer. Later steps, concurrent siblings and
        // the preceding pass of a loop are not earlier siblings.
        var priorPaths = new HashSet<(string, bool, bool)>();
        bool onceOnly = false;
        while (prior.TryPop(out var path))
        {
            if (!priorPaths.Add(path) || _plan.Index.GetNode(path.Id) is not { } node) continue;
            if (DynamicJump(node)) return null;
            if (path.Id == source.Id)
            {
                if (path.Once) onceOnly = true;
                else if (_active.Contains(path.Id) || _dynamic) return null;
                // A structurally valid route exists, but its current literal
                // branch skips the producer. As for an ordinary split, warn.
                supplied = true;
                continue;
            }
            bool repeated = repeatable || path.Repeated;
            bool once = path.Once || repeated && _oneShot.Contains(path.Id);
            foreach (var edge in _outgoing[path.Id])
                prior.Push((edge.TargetNodeId, repeated || edge.SourcePinName == FlowSemantics.Body &&
                    _repeats.Contains(path.Id), once));
        }
        if (onceOnly)
            return new(GraphValidationSeverity.Warning,
                $"{label}来源「{source.Title}」受一次性门控限制。再次循环时，「{consumer.Title}」可能读不到值。请检查门控重置或使用变量。")
                { NodeId = consumer.Id };
        if (supplied)
            return new(GraphValidationSeverity.Warning,
                $"有执行路径跳过「{source.Title}」后进入「{consumer.Title}」。{label}缺值时将停止，请调整执行线或显式使用变量。")
                { NodeId = consumer.Id };
        string reason = !_incoming.Contains(source.Id) && !Entry(source)
            ? "其执行输入未接线" : "该结果在当前执行路径上尚不可用";
        return new(GraphValidationSeverity.Error,
            $"「{consumer.Title}」的{label}来自「{source.Title}」，但{reason}。请先执行来源节点，或在汇合后读取。")
            { NodeId = consumer.Id };
    }

    private static bool IsWorker(string pin) => pin.StartsWith("exec_thread_", StringComparison.Ordinal);

    private static bool Earlier(NodeKind kind, string other, string current) => kind switch
    {
        NodeKind.Sequence => IterationValidation.PathIndex(other) is int i &&
            (current == FlowSemantics.Out || i < IterationValidation.PathIndex(current)),
        NodeKind.MultiThread => IsWorker(other) && current == MultiThreadNodeViewModel.CompletedPinName,
        NodeKind.ToDo => other == "exec_jump" && current == FlowSemantics.Out,
        _ => IterationCatalog.IsLoop(kind) && other == FlowSemantics.Body && current == FlowSemantics.Completed
    };
}
