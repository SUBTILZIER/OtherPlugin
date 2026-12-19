using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    // Reuse the plans just validated by the editor. A partial compile may
    // reference a public library outside the selection: read only its snapshot.
    internal static void CheckCompiledScripts(GraphDependencyIndex index,
        Dictionary<string, GraphExecutionPlan> plans, List<GraphValidationIssue> issues, IEnumerable<string> owners)
    {
        if (plans.Count == 0) return;
        var builder = new GraphRuntimePlanBuilder();
        foreach (string owner in owners)
        {
            if (index.GetMainEvent(owner) is not { } main || !plans.TryGetValue(main.Id, out var start)) continue;
            var ids = index.GetMainEventReachability(owner).GraphIds;
            if (issues.Any(i => i.Severity == GraphValidationSeverity.Error && i.GraphId != null && ids.Contains(i.GraphId)))
                continue;
            foreach (var id in ids)
                if (!plans.ContainsKey(id) && index.FindGraph(id) is { } snapshot && builder.Build(snapshot).Plan is { } plan)
                    plans.Add(id, plan);
            if (ids.Any(id => !plans.ContainsKey(id))) continue;
            var library = GraphExecutionPreflightService.BuildRuntimeAssetLibrary(index, owner, ids, plans, []);
            if (library != null) CheckContracts(index, owner, start, library, ids.Select(id => plans[id]), issues);
        }
    }

    internal static void CheckContracts(GraphDependencyIndex index, string owner, GraphExecutionPlan main,
        RuntimeAssetLibrary assets, IEnumerable<GraphExecutionPlan> plans, List<GraphValidationIssue> issues)
    {
        string OwnerOf(string graphId) => index.FindFunction(graphId)?.OwnerAssetId ?? owner;
        // Initialize() checks declarations even if a child never reads them.
        // Use the main graph first, independently of dictionary enumeration.
        var types = new Dictionary<string, PinKind>(StringComparer.OrdinalIgnoreCase);
        void Check(VariableBinding? binding, string graphId, string? node)
        {
            if (binding is not { Scope: VariableScope.Script, Name: { } name }) return;
            if (types.TryAdd(name, binding.Type) || types[name] == binding.Type) return;
            issues.Add(new(GraphValidationSeverity.Error,
                $"脚本变量「{name}」跨图表类型不一致，应为{VariableBinding.TypeLabel(types[name])}。")
                { AssetId = OwnerOf(graphId), GraphId = graphId, NodeId = node });
        }
        foreach (var definition in main.Variables) Check(definition, main.GraphId, null);
        foreach (var plan in plans)
            if (!ReferenceEquals(plan, main))
                foreach (var definition in plan.Variables) Check(definition, plan.GraphId, null);
        foreach (var plan in plans)
            foreach (var node in plan.Nodes)
                if (!node.Disabled) Check(node.Variable, plan.GraphId, node.Id);

        // Merely having references A -> B -> A in the asset index is not an
        // execution cycle: a call may be disabled, on the empty side of an If,
        // in another event, or disconnected. Walk from the actual Start.
        if (main.Index.FirstNode(NodeKind.Start) is not { } start || !NeedsStructuralWalk(plans, assets))
            return;
        var paths = new PathAnalysis(assets, null);
        paths.Inspect(main, start.Id);
        if (paths.StructuralIssue is { GraphId: { } graph } issue)
            issues.Add(issue with { AssetId = OwnerOf(graph) });
    }

    private readonly record struct Site(string Graph, string Node);

    // A diamond is not a cycle. Eliminate acyclic execution/call graphs in
    // linear time before considering histories of random gates or branches.
    // Calls lead to their actual entry; returning to the caller is implicit.
    private static bool NeedsStructuralWalk(IEnumerable<GraphExecutionPlan> plans, RuntimeAssetLibrary assets)
    {
        if (assets.Functions.Count + assets.CustomEvents.Count > FlowCall.MaxDepth ||
            plans.Any(p => p.Nodes.Count >= FlowSemantics.MaxChainSteps)) return true;
        if (assets.Functions.Count == 0 && assets.CustomEvents.Count == 0 && !plans.Any(p => p.Index.HasJoins))
            return false;

        var degree = new Dictionary<Site, int>();
        var outgoing = new Dictionary<Site, List<Site>>();
        void Add(Site from, Site to)
        {
            degree.TryAdd(from, 0);
            degree[to] = degree.GetValueOrDefault(to) + 1;
            if (!outgoing.TryGetValue(from, out var next)) outgoing[from] = next = [];
            next.Add(to);
        }
        foreach (var plan in plans)
        {
            foreach (var edge in IterationValidation.ExecutionRoutes(plan))
                Add(new(plan.GraphId, edge.SourceNodeId), new(plan.GraphId, edge.TargetNodeId));
            foreach (var node in plan.Nodes)
            {
                if (node.Disabled) continue;
                if (node.NodeKind == NodeKind.ToDo && plan.Index.StaticJump(node) == null) return true;
                if (node.NodeKind is NodeKind.FunctionCall or NodeKind.CustomEventCall &&
                    FlowCall.Resolve(plan, node, assets, out var call, out _))
                    Add(new(plan.GraphId, node.Id), new(call.Plan.GraphId, call.Entry.Id));
            }
        }
        var ready = new Stack<Site>(degree.Where(p => p.Value == 0).Select(p => p.Key));
        int removed = 0;
        while (ready.TryPop(out var from))
        {
            removed++;
            if (outgoing.TryGetValue(from, out var targets))
                foreach (var target in targets)
                    if (--degree[target] == 0) ready.Push(target);
        }
        return removed != degree.Count;
    }
}
