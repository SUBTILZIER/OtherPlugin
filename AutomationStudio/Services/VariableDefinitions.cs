using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Services;

/// <summary>Definitions live on a graph even before the first Get/Set is placed.
/// The legacy per-node value remains a portable fallback for copied subgraphs.</summary>
internal static class VariableDefinitions
{
    internal static bool Same(VariableBinding a, VariableBinding b) => a.Scope == b.Scope &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    internal static VariableBinding? Find(IEnumerable<VariableBinding> declarations, VariableBinding reference) =>
        declarations.FirstOrDefault(v => Same(v, reference));

    internal static IEnumerable<VariableNodeViewModel> References(GraphEditorService graph, VariableBinding variable) =>
        graph.Nodes.OfType<VariableNodeViewModel>().Where(n => Same(n.Binding, variable));

    internal static string? Check(GraphEditorService graph, VariableBinding? previous, VariableBinding next,
        IReadOnlyList<VariableBinding>? outside = null)
    {
        try
        {
            RuntimeVariables.ValidateName(next);
            if (next.Scope == VariableScope.Script && (graph.CurrentAssetKind != GraphAssetKind.EventGraph ||
                graph.CurrentEntryRole == GraphEntryRole.AuxiliaryEvent))
                return "请在主事件图中定义脚本变量。这里可以直接读写已有脚本变量。";
            if (previous is not null && !graph.Variables.Contains(previous)) return "变量已更改，请重新打开。";
            if (graph.Variables.Any(d => d != previous && Same(d, next))) return "同一作用域已有此名称的变量。";
            if (previous is not null && previous.Type != next.Type && References(graph, previous).Any())
                return "已有读写节点引用此变量。请先移除引用或创建另一种类型的变量。";
            if (outside is not null && previous is { Scope: VariableScope.Script } &&
                (next.Name != previous.Name || next.Scope != previous.Scope || next.Type != previous.Type) &&
                outside.Any(v => Same(v, previous)))
                return "其他图表仍在使用此脚本变量。可以修改默认值，重命名或改类型前请移除跨图引用。";
            if (graph.Nodes.OfType<VariableNodeViewModel>().Any(n => Same(n.Binding, next) &&
                    (previous is null || !Same(n.Binding, previous)) && n.Binding.Type != next.Type) ||
                outside?.Any(v => Same(v, next) && v.Type != next.Type) == true)
                return "同名读写节点的类型不一致，请更换名称。";
            if (previous is not null && !Same(previous, next) &&
                (References(graph, next).Any() || outside?.Any(v => Same(v, next)) == true))
                return "目标名称已有读写节点，请更换名称。";
            _ = RuntimeVariables.Parse(next);
            return null;
        }
        catch (FormatException ex) { return ex.Message; }
    }

    internal static void Save(GraphEditorService graph, VariableBinding? previous, VariableBinding next,
        IReadOnlyList<VariableBinding>? outside = null)
    {
        next = next with { Name = next.Name.Trim() };
        if (Check(graph, previous, next, outside) is { } error) throw new FormatException(error);
        if (previous == next) return;
        graph.RunBatchedEdit(() =>
        {
            if (previous is null) graph.Variables.Add(next);
            else graph.Variables[graph.Variables.IndexOf(previous)] = next;
            foreach (var node in References(graph, previous ?? next).ToArray())
                node.Binding = node.NodeKind == NodeKind.SetVariable ? next with { Literal = node.Binding.Literal } : next;
            graph.NotifyMetadataChanged();
        });
    }

    internal static string DefaultFor(PinViewModel pin)
    {
        string fallback = VariableBinding.Default(ArrayKinds.Hint(pin));
        if (!pin.IsInput) return pin.Owner is NumberNodeViewModel { IsLiteral: true } constant ?
            NumberText.Literal(constant.Default("literal"),pin.Kind) : fallback;
        return pin.Owner switch
        {
            ValueToolNodeViewModel tool => tool.Default(pin.Name),
            NumberNodeViewModel number => NumberText.Literal(number.Default(pin.Name),pin.Kind),
            FlowNodeViewModel flow when pin.IsData => flow.Default(pin.Name),
            IterationNodeViewModel range when pin.Kind == PinKind.Integer => range.Bound(pin.Name).ToString(),
            IterationNodeViewModel each when pin.Name == "items" => each.Items,
            ForLoopNodeViewModel count when pin.Name == "loop_count" => count.LoopCount.ToString(),
            DelayNodeViewModel delay => delay.DelayMs.ToString(),
            IfNodeViewModel condition => condition.ConditionValue.ToString(),
            PrintLogNodeViewModel log => log.Message,
            VariableNodeViewModel variable => variable.Binding.Literal,
            _ => fallback
        };
    }

    internal static VariableNodeViewModel Promote(GraphEditorService graph, NodeFactory factory, PinViewModel pin,
        VariableBinding binding, double x, double y, IReadOnlyList<VariableBinding>? outside = null)
    {
        if (!graph.Nodes.Contains(pin.Owner) || !pin.IsData || binding.Type != ArrayKinds.Hint(pin) ||
            !(pin.IsInput ? pin.Owner.InputPins : pin.Owner.OutputPins).Contains(pin) ||
            (pin.IsInput && graph.Connections.Any(w => w.TargetPin == pin)))
            throw new FormatException("引脚已改变，请重新选择。");
        var access = new VariableNodeViewModel(factory.CreateNodeId(),
            pin.IsInput ? NodeKind.GetVariable : NodeKind.SetVariable, binding);
        access.X = Math.Max(0, pin.IsInput ? x - access.Width : x);
        access.Y = NumericSourceBuilder.FreeRow(graph, access, Math.Max(0, y - 48));
        var from = pin.IsInput ? access.FindPin("value")! : pin;
        var to = pin.IsInput ? pin : access.FindPin("input")!;
        if (!graph.CanConnect(from, to, out var why)) throw new FormatException(why);
        graph.RunBatchedEdit(() =>
        {
            Save(graph, null, binding, outside);
            graph.AddNode(access);
            graph.CreateConnection(from, to);
            if (pin.IsOutput && pin.Owner.FindPin("exec_out") is { IsExecution: true, IsOutput: true } exec &&
                !graph.Connections.Any(w => w.SourcePin == exec))
                graph.CreateConnection(exec, access.FindPin("exec_in")!);
        });
        return access;
    }

    internal static bool Remove(GraphEditorService graph, VariableBinding value, IReadOnlyList<VariableBinding>? outside = null)
    {
        if (References(graph, value).Any() || outside?.Any(v => Same(v, value)) == true ||
            !graph.Variables.Remove(value)) return false;
        graph.NotifyMetadataChanged();
        return true;
    }
}
