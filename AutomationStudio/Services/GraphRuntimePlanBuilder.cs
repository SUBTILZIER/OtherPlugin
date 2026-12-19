using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

internal sealed record GraphRuntimePlanBuildResult(
    GraphExecutionPlan? Plan,
    IReadOnlyList<GraphValidationIssue> Issues)
{
    public bool Success => Plan is not null && Issues.All(issue => issue.Severity != GraphValidationSeverity.Error);
}

internal sealed class GraphRuntimePlanBuilder
{
    public GraphRuntimePlanBuildResult Build(GraphSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string graphLabel = string.IsNullOrWhiteSpace(snapshot.Name) ? snapshot.Id : snapshot.Name;
        var issues = new List<GraphValidationIssue>();
        var nodesById = new Dictionary<string, NodeBaseViewModel>(StringComparer.Ordinal);

        foreach (var saved in snapshot.Nodes)
        {
            var fileNode = saved.ToMutableModel();
            if (string.IsNullOrWhiteSpace(fileNode.Id))
            {
                issues.Add(Error(graphLabel, "存在空节点 ID。"));
                continue;
            }
            if (nodesById.ContainsKey(fileNode.Id))
            {
                issues.Add(Error(graphLabel, $"节点 ID 重复：{fileNode.Id}。"));
                continue;
            }

            NodeBaseViewModel? node;
            try
            {
                node = NodeSerializer.FromFileModel(fileNode);
            }
            catch (Exception ex)
            {
                issues.Add(Error(graphLabel, $"节点无法读取：{fileNode.Id}：{ex.Message}") with { NodeId = fileNode.Id });
                continue;
            }

            if (node is null)
            {
                issues.Add(Error(graphLabel, $"未知或已移除的节点类型：{fileNode.NodeTypeKey}。") with { NodeId = fileNode.Id });
                continue;
            }
            nodesById.Add(fileNode.Id, node);
        }

        var plan = Assemble(snapshot, graphLabel, nodesById, issues);
        return new GraphRuntimePlanBuildResult(issues.Any(i => i.Severity == GraphValidationSeverity.Error) ? null : plan,
            issues.AsReadOnly());
    }

    // Editor compile has already materialized the nodes. Use exactly the same
    // port lookup, compatibility and runtime conversion for both entry points.
    internal static GraphExecutionPlan Assemble(GraphSnapshot graph, string graphLabel,
        IReadOnlyDictionary<string, NodeBaseViewModel> nodesById, ICollection<GraphValidationIssue> issues)
    {
        var runtimeNodes = new List<GraphRuntimeNode>(nodesById.Count);
        foreach (NodeBaseViewModel node in nodesById.Values)
        {
            try
            {
                runtimeNodes.Add(NodeSerializer.ToRuntimeNode(node));
            }
            catch (Exception ex)
            {
                issues.Add(Error(graphLabel, $"节点无法生成运行模型：{node.Title}（{node.Id}）：{ex.Message}") with { NodeId = node.Id });
            }
        }

        var runtimeConnections = new List<GraphRuntimeConnection>(graph.Connections.Count);
        foreach (var connection in graph.Connections)
        {
            if (!nodesById.TryGetValue(connection.SourceNodeId, out NodeBaseViewModel? sourceNode))
            {
                issues.Add(Error(graphLabel, $"连线源节点不存在：{connection.SourceNodeId}。") with { NodeId = connection.SourceNodeId });
                continue;
            }
            if (!nodesById.TryGetValue(connection.TargetNodeId, out NodeBaseViewModel? targetNode))
            {
                issues.Add(Error(graphLabel, $"连线目标节点不存在：{connection.TargetNodeId}。") with { NodeId = connection.TargetNodeId });
                continue;
            }

            PinViewModel? sourcePin = sourceNode.OutputPins.FirstOrDefault(pin => pin.Name == connection.SourcePinName);
            PinViewModel? targetPin = targetNode.InputPins.FirstOrDefault(pin => pin.Name == connection.TargetPinName);
            if (sourcePin is null)
            {
                issues.Add(Error(graphLabel, $"连线源引脚不存在：{connection.SourceNodeId}.{connection.SourcePinName}。") with { NodeId = connection.SourceNodeId });
                continue;
            }
            if (targetPin is null)
            {
                issues.Add(Error(graphLabel, $"连线目标引脚不存在：{connection.TargetNodeId}.{connection.TargetPinName}。") with { NodeId = connection.TargetNodeId });
                continue;
            }
            if (!PinCompatibility.Accepts(sourcePin.Kind, targetPin.Kind))
            {
                issues.Add(Error(
                    graphLabel,
                    $"非法连线类型：{connection.SourceNodeId}.{connection.SourcePinName}({sourcePin.Kind}) -> " +
                    $"{connection.TargetNodeId}.{connection.TargetPinName}({targetPin.Kind})。") with { NodeId = connection.TargetNodeId });
                continue;
            }

            runtimeConnections.Add(new GraphRuntimeConnection(
                sourceNode.Id,
                sourcePin.Name,
                sourcePin.Kind,
                targetNode.Id,
                targetPin.Name,
                targetPin.Kind));
        }

        return new GraphExecutionPlan(runtimeNodes, runtimeConnections) { GraphId = graph.Id, Variables = graph.Variables };
    }

    private static GraphValidationIssue Error(string graphLabel, string message) =>
        new(GraphValidationSeverity.Error, $"{graphLabel}: {message}");
}
