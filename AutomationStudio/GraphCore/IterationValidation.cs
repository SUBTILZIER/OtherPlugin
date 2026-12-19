using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Same range and scope rules for F7 and the runtime preflight.
/// Never evaluate a random draw or run an upstream operation to validate it.</summary>
internal static class IterationValidation
{
    internal static void Check(GraphExecutionPlan plan, NumericInputAnalysis analysis, ICollection<GraphValidationIssue> issues)
    {
        foreach (var node in plan.Nodes.Where(n => !n.Disabled && IterationCatalog.IsControl(n.NodeKind)))
        {
            try
            {
                if (node.NodeKind == NodeKind.ForRange)
                {
                    double? Get(string key) => analysis.Literal(node, key);
                    if (Get("step") == 0) throw new FormatException("步长不能为 0。正数递增，负数递减。");
                    if (Get("first_index") is { } a && Get("last_index") is { } b && Get("step") is { } d &&
                        IterationCatalog.Count((int)a, (int)b, (int)d) > IterationCatalog.Maximum)
                        throw new FormatException($"单次范围循环上限为 {IterationCatalog.Maximum} 次。");
                }
                if (node.NodeKind == NodeKind.ForEachLoop && !plan.Index.HasInputConnection(node.Id, "items"))
                    _ = ArrayValue.Parse(node.ArrayKind ?? PinKind.StringArray, node.ValueInputs?.GetValueOrDefault("items") ?? "[]");
            }
            catch (FormatException e) { Add(node, e.Message); }
        }
        var markers = plan.Nodes.Where(n => n.NodeKind is NodeKind.LoopBreak or NodeKind.LoopContinue).ToArray();
        var exits = plan.Connections.Where(c => c.SourcePinName == IterationCatalog.ConditionExit &&
            plan.Index.GetNode(c.SourceNodeId) is { } producer && IterationCatalog.IsLoop(producer.NodeKind)).ToArray();
        if (markers.Length == 0 && exits.Length == 0) return;
        var execution = ExecutionRoutes(plan).ToLookup(c => c.SourceNodeId, StringComparer.Ordinal);
        if (exits.Length > 0) CheckExitReads(plan, execution, exits, Add);
        if (markers.Length == 0) return;

        // Visit both states at a join. A valid incoming body does not make
        // an outside path legal. A nested completion resumes its caller.
        var visited = new HashSet<(string Id, bool Inside)>();
        var queue = new Queue<(string Id, bool Inside)>();
        foreach (var n in plan.Nodes)
        {
            if (n.NodeKind is NodeKind.Start or NodeKind.CustomEvent or NodeKind.FunctionEntry)
                queue.Enqueue((n.Id, false));
            if (IterationCatalog.IsLoop(n.NodeKind) &&
                plan.Index.GetExecutionConnection(n.Id, "exec_loop_body") is { } first)
                queue.Enqueue((first.TargetNodeId, true));
        }
        while (queue.TryDequeue(out var path))
        {
            if (!visited.Add(path)) continue;
            foreach (var edge in execution[path.Id])
            {
                bool inside = edge.SourcePinName == "exec_loop_body" ||
                    path.Inside && !edge.SourcePinName.StartsWith("exec_thread_", StringComparison.Ordinal);
                queue.Enqueue((edge.TargetNodeId, inside));
            }
        }
        // A truly dynamic destination is not proof that an otherwise wired
        // marker is outside the loop. Its actual context is checked at runtime.
        var possible = new HashSet<string>(StringComparer.Ordinal);
        var targets = new Queue<string>();
        foreach (var jump in plan.Nodes.Where(n => n.NodeKind == NodeKind.ToDo && visited.Contains((n.Id, true)) &&
            !plan.Index.FilterFor(n).Exact))
            foreach (var target in plan.Index.PossibleTargets(jump)) targets.Enqueue(target.Id);
        while (targets.TryDequeue(out var target))
        {
            if (!possible.Add(target)) continue;
            if (plan.Index.GetNode(target) is { NodeKind: NodeKind.ToDo } next && !plan.Index.FilterFor(next).Exact)
                foreach (var candidate in plan.Index.PossibleTargets(next)) targets.Enqueue(candidate.Id);
            foreach (var edge in execution[target])
                if (!edge.SourcePinName.StartsWith("exec_thread_", StringComparison.Ordinal))
                    targets.Enqueue(edge.TargetNodeId);
        }
        foreach (var marker in markers)
            if (visited.Contains((marker.Id, false)) ||
                !visited.Contains((marker.Id, true)) && !possible.Contains(marker.Id))
                Add(marker, "每条进入路径都须位于当前图表的循环体内，请检查「完成」和并行分支的连线。");
            else if (!visited.Contains((marker.Id, true)))
                issues.Add(new(GraphValidationSeverity.Warning, $"「{marker.Title}」的动态跳转目标将在运行时检查循环范围。")
                    { NodeId = marker.Id });

        void Add(GraphRuntimeNode n, string message) =>
            issues.Add(new(GraphValidationSeverity.Error, $"「{n.Title}」{message}") { NodeId = n.Id });
    }

    internal static IEnumerable<GraphRuntimeConnection> ExecutionRoutes(GraphExecutionPlan plan)
    {
        foreach (var edge in plan.Connections)
            if (edge.SourcePinKind == PinKind.Execution &&
                plan.Index.GetNode(edge.SourceNodeId) is not { NodeKind: NodeKind.ToDo, ReturnAfterTarget: false })
                yield return edge;

        // A resolved jump is also an edge for break/continue, return and
        // parallel reentry validation. Never execute dynamic inputs here.
        foreach (var jump in plan.Nodes.Where(n => n.NodeKind == NodeKind.ToDo))
            foreach (var target in GraphValidator.FindStaticToDoTargets(plan, jump))
                yield return new(jump.Id, "exec_jump", PinKind.Execution, target.Id, "exec_in", PinKind.Execution);
    }

    private static void CheckExitReads(GraphExecutionPlan plan, ILookup<string, GraphRuntimeConnection> execution,
        GraphRuntimeConnection[] exits, Action<GraphRuntimeNode, string> add)
    {
        var data = plan.Connections.Where(c => c.SourcePinKind != PinKind.Execution)
            .ToLookup(c => c.SourceNodeId, StringComparer.Ordinal);
        // A dynamic returning jump is uncertain only for its continuation,
        // not for every unrelated branch in this graph.
        var dynamicReturns = new List<string>();
        foreach (var jump in plan.Nodes.Where(n => n.NodeKind == NodeKind.ToDo))
        {
            if (plan.Index.StaticJump(jump) == null)
            {
                if (jump.ReturnAfterTarget && plan.Index.GetExecutionConnection(jump.Id, "exec_out") is { } next)
                    dynamicReturns.Add(next.TargetNodeId);
            }
        }
        var incoming = execution.SelectMany(g => g).ToLookup(c => c.TargetNodeId, StringComparer.Ordinal);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var entries = new Queue<string>(plan.Nodes.Where(n => n.NodeKind is
            NodeKind.Start or NodeKind.CustomEvent or NodeKind.FunctionEntry).Select(n => n.Id));
        while (entries.TryDequeue(out var entry))
            if (reachable.Add(entry))
                foreach (var edge in execution[entry]) entries.Enqueue(edge.TargetNodeId);
        foreach (var sources in exits.GroupBy(e => e.SourceNodeId))
        {
            var loop = plan.Index.GetNode(sources.Key)!;
            var body = new HashSet<string>(StringComparer.Ordinal) { loop.Id };
            var path = new Queue<string>();
            if (plan.Index.GetExecutionConnection(loop.Id, "exec_loop_body") is { } first)
                path.Enqueue(first.TargetNodeId);
            while (path.TryDequeue(out var id))
                if (body.Add(id))
                    foreach (var edge in execution[id]) path.Enqueue(edge.TargetNodeId);

            // An action feeding the loop entrance cannot read this call's
            // result. Exclude paths reachable from Completed (a legal back edge).
            var after = new HashSet<string>(StringComparer.Ordinal) { loop.Id };
            if (plan.Index.GetExecutionConnection(loop.Id, "exec_completed") is { } done)
                path.Enqueue(done.TargetNodeId);
            var before = new HashSet<string>(StringComparer.Ordinal);
            var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var ancestors = new Queue<string>();
            ancestors.Enqueue(loop.Id);
            while (ancestors.TryDequeue(out var prior))
            {
                if (!before.Add(prior)) continue;
                foreach (var entry in incoming[prior])
                {
                    var id = entry.SourceNodeId;
                    if (id == loop.Id || plan.Index.GetNode(id) is not { } parent) continue;
                    ancestors.Enqueue(id);
                    // A result can reach later Sequence steps, but never an
                    // earlier step. Threads only publish at successful join.
                    string pin = entry.SourcePinName;
                    if (parent.NodeKind is NodeKind.Sequence or NodeKind.MultiThread)
                    {
                        if (!owners.TryGetValue(id, out var ports))
                            owners[id] = ports = new(StringComparer.Ordinal);
                        ports.Add(pin);
                    }
                    if (parent.NodeKind == NodeKind.Sequence && PathIndex(pin) is int ordinal)
                    {
                        foreach (var sibling in execution[id])
                            if (sibling.SourcePinName == "exec_out" || PathIndex(sibling.SourcePinName) > ordinal)
                                path.Enqueue(sibling.TargetNodeId);
                    }
                    else if ((parent.NodeKind == NodeKind.MultiThread && pin.StartsWith("exec_thread_", StringComparison.Ordinal) ||
                        IterationCatalog.IsLoop(parent.NodeKind) && pin == "exec_loop_body") &&
                        plan.Index.GetExecutionConnection(id, "exec_completed") is { } resume)
                        path.Enqueue(resume.TargetNodeId);
                    else if (parent.NodeKind == NodeKind.ToDo && parent.ReturnAfterTarget && pin == "exec_jump" &&
                        plan.Index.GetExecutionConnection(id, "exec_out") is { } returned)
                        path.Enqueue(returned.TargetNodeId);
                }
            }
            foreach (var item in dynamicReturns) path.Enqueue(item);
            while (path.TryDequeue(out var next))
                if (after.Add(next))
                    foreach (var edge in execution[next]) path.Enqueue(edge.TargetNodeId);

            // A single consumer may be wired to a valid continuation AND
            // to an earlier step or sibling thread. Check both invocations.
            var premature = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (owner, ports) in owners)
            {
                int earliest = ports.Select(PathIndex).Min() ?? int.MaxValue;
                foreach (var edge in execution[owner])
                {
                    string pin = edge.SourcePinName;
                    if (ports.Contains(pin)) continue;
                    if (PathIndex(pin) < earliest || pin.StartsWith("exec_thread_", StringComparison.Ordinal))
                        path.Enqueue(edge.TargetNodeId);
                }
                while (path.TryDequeue(out var other))
                    if (other != owner && other != loop.Id && premature.Add(other))
                        foreach (var edge in execution[other]) path.Enqueue(edge.TargetNodeId);
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var consumers = new Queue<GraphRuntimeConnection>(sources);
            while (consumers.TryDequeue(out var edge))
            {
                if (plan.Index.GetNode(edge.TargetNodeId) is not { Disabled: false } target) continue;
                if (!AlwaysRead(plan, target, edge.TargetPinName)) continue;
                if (!seen.Add(target.Id)) continue;
                if (NodeTraits.IsPure(target.NodeKind) || target.NodeKind == NodeKind.Reroute)
                {
                    foreach (var next in data[target.Id]) consumers.Enqueue(next);
                }
                else if (body.Contains(target.Id) || premature.Contains(target.Id) || !after.Contains(target.Id) &&
                    (before.Contains(target.Id) || reachable.Contains(target.Id)))
                    add(target, $"读取了尚未完成的「{loop.Title}」的「条件退出」。请移到该循环「完成」后。");
            }
        }
    }

    internal static int? PathIndex(string pin)
    {
        const string prefix = "exec_path_";
        return pin.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(pin.AsSpan(prefix.Length), out int i)
            ? i : null;
    }

    // Follow only the arm selected by a known constant. Dynamic choices
    // remain lazy at runtime; validating them must never consume a draw.
    internal static bool AlwaysRead(GraphExecutionPlan plan, GraphRuntimeNode node, string pin)
    {
        if (pin == "condition" || node.NodeKind is not (NodeKind.SelectInteger or NodeKind.SelectFloat or
            NodeKind.SelectBoolean or NodeKind.SelectText or NodeKind.SelectArray or NodeKind.SelectPoint or
            NodeKind.SelectColor or NodeKind.SelectRect or NodeKind.SelectImage or NodeKind.SelectWindowValue or
            NodeKind.SelectDate)) return true;
        bool selected;
        if (plan.Index.GetInputConnection(node.Id, "condition") is { } wire)
        {
            for (int i = 0; i < 128 && plan.Index.GetNode(wire.SourceNodeId)?.NodeKind == NodeKind.Reroute; i++)
            {
                if (plan.Index.GetInputConnection(wire.SourceNodeId, "in") is not { } previous) return false;
                wire = previous;
            }
            if (plan.Index.GetNode(wire.SourceNodeId) is not { NodeKind: NodeKind.BooleanLiteral } literal ||
                plan.Index.HasInputConnection(literal.Id, "input")) return false;
            selected = Flag(literal.ValueInputs?.GetValueOrDefault("input") ?? "False");
        }
        else selected = node.NodeKind is NodeKind.SelectInteger or NodeKind.SelectFloat
            ? (node.NumericInputs?.GetValueOrDefault("condition", 1) ?? 1) == 1
            : Flag(node.ValueInputs?.GetValueOrDefault("condition") ?? "True");
        return pin == (node.NodeKind == NodeKind.SelectArray
            ? selected ? "items" : "other"
            : selected ? "a" : "b");

        static bool Flag(string text) => text.Trim() == "1" || bool.TryParse(text, out bool value) && value;
    }
}
