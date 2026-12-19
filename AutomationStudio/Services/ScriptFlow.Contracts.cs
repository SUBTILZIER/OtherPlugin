using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal static partial class ScriptFlow
{
    // Only a successful preflight on this exact plan/library pair can skip
    // the cold-path check. Never reuse results by graph name, asset ID or tag.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RuntimeAssetLibrary,
        GraphExecutionPlan> Prepared = new();

    internal static void MarkPrepared(GraphExecutionPlan main, RuntimeAssetLibrary assets) =>
        Prepared.AddOrUpdate(assets, main);

    internal static GraphValidationIssue? CheckUnprepared(GraphExecutionPlan main, RuntimeAssetLibrary assets)
    {
        if (Prepared.TryGetValue(assets, out var verified) && ReferenceEquals(verified, main)) return null;
        if (main.Index.FirstNode(NodeKind.Start) is not { } start) return null;
        if (!main.Index.HasJoins && assets.Functions.Count == 0 && assets.CustomEvents.Count == 0 &&
            main.Nodes.Count < FlowSemantics.MaxChainSteps && main.Index.FirstNode(NodeKind.CustomEventCall) == null) return null;
        var plans = assets.Functions.Values.Concat(assets.CustomEvents.Values.Select(e => e.Plan))
            .Prepend(main).Distinct<GraphExecutionPlan>(ReferenceEqualityComparer.Instance).ToArray();
        return NeedsStructuralWalk(main, plans, assets) ? CheckChains(main, assets, start.Id) : null;
    }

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

    internal static bool CheckContracts(GraphDependencyIndex index, string owner, GraphExecutionPlan main,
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
        if (main.Index.FirstNode(NodeKind.Start) is not { } start || !NeedsStructuralWalk(main, plans, assets))
            return false;
        if (CheckChains(main, assets, start.Id) is { GraphId: { } graph } issue)
            issues.Add(issue with { AssetId = OwnerOf(graph) });
        return true;
    }

    private static GraphValidationIssue? CheckChains(GraphExecutionPlan main, RuntimeAssetLibrary assets, string start)
    {
        var paths = new PathAnalysis(assets, null);
        var incomplete = paths.Inspect(main, start);
        if (incomplete == null || paths.StructuralIssue is { Severity: GraphValidationSeverity.Error })
            return paths.StructuralIssue;
        // The topology pass already found a possible cycle or an oversized
        // execution chain. Exhausting the proof budget is not permission to run.
        return new GraphValidationIssue(GraphValidationSeverity.Error, $"控制流检查未完成：{incomplete}。")
            { GraphId = main.GraphId, NodeId = start };
    }

    private readonly record struct Site(GraphExecutionIndex Graph, string Node);

    // A diamond is not a cycle. Walk from the real entry, not every
    // disconnected scratch node. Edges to a control port end that chain;
    // they never traverse the gate's normal output.
    private static bool NeedsStructuralWalk(GraphExecutionPlan main, IEnumerable<GraphExecutionPlan> plans,
        RuntimeAssetLibrary assets)
    {
        if (assets.Functions.Count + assets.CustomEvents.Count > FlowCall.MaxDepth ||
            plans.Any(p => p.Nodes.Count >= FlowSemantics.MaxChainSteps)) return true;
        if (assets.Functions.Count == 0 && assets.CustomEvents.Count == 0 && !main.Index.HasJoins)
            return false;
        var outgoing = new Dictionary<Site, List<Site>>();
        void Add(Site from, Site to)
        {
            if (!outgoing.TryGetValue(from, out var next)) outgoing[from] = next = [];
            next.Add(to);
        }
        foreach (var plan in plans)
        {
            foreach (var edge in IterationValidation.ExecutionRoutes(plan))
            {
                if (edge.TargetPinName is "exec_open" or "exec_close" or "exec_toggle" or "exec_reset") continue;
                Add(new(plan.Index, edge.SourceNodeId), new(plan.Index, edge.TargetNodeId));
            }
            foreach (var node in plan.Nodes)
                if (!node.Disabled && node.NodeKind is NodeKind.FunctionCall or NodeKind.CustomEventCall &&
                    FlowCall.Resolve(plan, node, assets, out var call, out _))
                    Add(new(plan.Index, node.Id), new(call.Plan.Index, call.Entry.Id));
        }
        var visited = new HashSet<Site>();
        var active = new HashSet<Site>();
        var pending = new Stack<(Site Site, bool Leave)>();
        pending.Push((new(main.Index, main.Index.FirstNode(NodeKind.Start)!.Id), false));
        while (pending.TryPop(out var item))
        {
            var site = item.Site;
            if (item.Leave) { active.Remove(site); continue; }
            if (active.Contains(site)) return true;
            if (!visited.Add(site)) continue;
            if (site.Graph.GetNode(site.Node) is { NodeKind: NodeKind.ToDo } jump &&
                !site.Graph.FilterFor(jump).Exact) return true;
            if (!outgoing.TryGetValue(site, out var targets)) continue;
            active.Add(site);
            pending.Push((site, true));
            foreach (var next in targets) pending.Push((next, false));
        }
        return false;
    }
}
