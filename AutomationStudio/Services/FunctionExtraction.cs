using System.Text.Json;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

/// <summary>Build both graphs before touching the current session. Only one
/// execution chain is extracted. Fan-in, branches, jumps and local scope changes
/// are not guessed. Data wires crossing the boundary become typed parameters.</summary>
internal sealed record FunctionExtraction(GraphListItemViewModel Function, FunctionCallNodeViewModel Call,
    List<(PinViewModel Source, PinViewModel Target)> Replacements)
{
    public static FunctionExtraction Plan(GraphEditorService editor, NodeFactory factory, string name)
    {
        var selected = editor.Nodes.Where(n => n.IsSelected).ToHashSet();
        if (selected.Count == 0 || selected.Any(n => !n.CanDelete || n.NodeKind is NodeKind.CustomEvent or NodeKind.ToDo ||
            n is VariableNodeViewModel { Binding.Scope: VariableScope.Local }))
            throw new InvalidOperationException("请选择普通动作链，入口、跳转和局部变量不参与折叠。");
        if (editor.Nodes.OfType<ToDoNodeViewModel>().Any(t => selected.Any(n => n.Id == t.TargetNodeId)))
            throw new InvalidOperationException("所选节点是跳转目标，请先处理跳转。");
        var actionNodes = selected.Where(n => n.InputPins.Concat(n.OutputPins).Any(p => p.IsExecution)).ToHashSet();
        var edges = editor.Connections.Where(c => selected.Contains(c.SourcePin.Owner) || selected.Contains(c.TargetPin.Owner)).ToList();
        var incoming = edges.Where(c => !selected.Contains(c.SourcePin.Owner)).ToList();
        var outgoing = edges.Where(c => !selected.Contains(c.TargetPin.Owner)).ToList();
        var enters = incoming.Where(c => c.SourcePin.IsExecution).ToList();
        var exits = outgoing.Where(c => c.SourcePin.IsExecution).ToList();
        if (enters.Count != 1 || exits.Count > 1 || actionNodes.Count == 0 ||
            actionNodes.Any(n => n.InputPins.Count(p => p.IsExecution) != 1 || n.OutputPins.Count(p => p.IsExecution) != 1))
            throw new InvalidOperationException("折叠需要单入口、单出口的连续执行链。");
        var first = enters[0].TargetPin.Owner;
        var last = first;
        while (actionNodes.Remove(last))
        {
            var next = edges.Where(c => c.SourcePin.Owner == last && c.SourcePin.IsExecution).ToArray();
            if (next.Length == 0 || !selected.Contains(next[0].TargetPin.Owner)) break;
            if (next.Length != 1 || !actionNodes.Contains(next[0].TargetPin.Owner))
                throw new InvalidOperationException("请先拆开分支或环路。");
            last = next[0].TargetPin.Owner;
        }
        if (actionNodes.Count != 0 || (exits.Count > 0 && exits[0].SourcePin.Owner != last))
            throw new InvalidOperationException("所选动作没有连续连接。");

        var body = new GraphEditorService();
        body.NewFunctionGraph();
        var start = body.Nodes.OfType<FunctionEntryNodeViewModel>().Single();
        var end = body.Nodes.OfType<FunctionReturnNodeViewModel>().Single();
        start.Title = name + "开始";
        var inner = new Dictionary<NodeBaseViewModel, NodeBaseViewModel>();
        double dx = 420 - selected.Min(n => n.X), dy = 210 - first.Y;
        foreach (var n in editor.Nodes.Where(selected.Contains))
        {
            var file = NodeSerializer.ToFileModel(n);
            file.Id = $"node_{inner.Count + 3:000}";
            file.NodeNumber = "";
            file.X += dx;
            file.Y += dy;
            var clone = NodeSerializer.FromFileModel(file) ?? throw new InvalidOperationException("节点转换失败。");
            inner[n] = clone;
            body.AddNode(clone);
        }
        end.X = inner.Values.Max(n => n.X + n.Width) + 90;
        end.Y = inner[last].Y;
        var inputMap = new Dictionary<ConnectionViewModel, GraphParameterDefinition>();
        var outputMap = new Dictionary<PinViewModel, GraphParameterDefinition>();
        foreach (var c in incoming.Where(c => c.SourcePin.IsData))
        {
            var parameter = Parameter(c.TargetPin, start.Parameters.Count + 1, "输入");
            inputMap.Add(c, parameter);
            start.Parameters.Add(parameter);
        }
        foreach (var c in outgoing.Where(c => c.SourcePin.IsData))
        {
            if (outputMap.ContainsKey(c.SourcePin)) continue;
            var parameter = Parameter(c.SourcePin, end.Parameters.Count + 1, "输出");
            outputMap.Add(c.SourcePin, parameter);
            end.Parameters.Add(parameter);
        }
        start.SyncPins();
        end.SyncPins();
        var id = Guid.NewGuid().ToString("N");
        var call = factory.CreateFunctionCallNode(id, name, start.Parameters, end.Parameters, first.X, first.Y);
        var replacements = new List<(PinViewModel, PinViewModel)>();
        body.RunBatchedEdit(() =>
        {
            foreach (var c in edges)
            {
                bool from = selected.Contains(c.SourcePin.Owner);
                bool to = selected.Contains(c.TargetPin.Owner);
                if (from && to) Link(Resolve(c.SourcePin), Resolve(c.TargetPin));
                else if (!from)
                {
                    string? pin = c.SourcePin.IsExecution ? null : inputMap[c].Id;
                    Link(start.FindPin(pin ?? "exec_out")!, Resolve(c.TargetPin));
                    replacements.Add((c.SourcePin, call.FindPin(pin ?? "exec_in")!));
                }
                else if (c.SourcePin.IsExecution)
                    replacements.Add((call.FindPin("exec_out")!, c.TargetPin));
                else replacements.Add((call.FindPin(outputMap[c.SourcePin].Id)!, c.TargetPin));
            }
            foreach (var (pin, binding) in outputMap) Link(Resolve(pin), end.FindPin(binding.Id)!);
            Link(inner[last].OutputPins.Single(p => p.IsExecution), end.FindPin("exec_in")!);
        });
        foreach (var (a, b) in replacements)
            if (!editor.CanConnect(a, b, out var error)) throw new InvalidOperationException(error);
        var item = new GraphListItemViewModel
        {
            Id = id, Kind = GraphAssetKind.Function, Name = name, IsDirty = true, IsCompileDirty = true,
            Graph = body.ExportGraphModel(name, GraphAssetKind.Function),
        };
        return new(item, call, replacements);

        PinViewModel Resolve(PinViewModel p) => (p.IsInput ? inner[p.Owner].InputPins : inner[p.Owner].OutputPins)
            .Single(candidate => candidate.Name == p.Name);
        void Link(PinViewModel a, PinViewModel b)
        {
            if (!body.CanConnect(a, b, out var error)) throw new InvalidOperationException(error);
            body.CreateConnection(a, b);
        }
    }

    private static GraphParameterDefinition Parameter(PinViewModel pin, int number, string prefix)
    {
        var type = pin.Kind switch
        {
            PinKind.Boolean => GraphParameterType.Boolean,
            PinKind.Vector2D => GraphParameterType.Vector2D,
            PinKind.Integer => GraphParameterType.Integer,
            PinKind.Float => GraphParameterType.Real,
            PinKind.String => GraphParameterType.String,
            PinKind.Array => GraphParameterType.Array,
            PinKind.StringArray => GraphParameterType.StringArray,
            PinKind.IntegerArray => GraphParameterType.IntegerArray,
            PinKind.FloatArray => GraphParameterType.FloatArray,
            PinKind.BooleanArray => GraphParameterType.BooleanArray,
            PinKind.PointArray => GraphParameterType.PointArray,
            PinKind.ColorArray => GraphParameterType.ColorArray,
            _ => throw new InvalidOperationException($"函数边界暂不支持 {pin.KindLabel}，请把关联节点一起选中。"),
        };
        return new GraphParameterDefinition
        {
            Name = $"{prefix}{number}_{pin.DisplayName}",
            Type = type,
            DefaultValue = GraphParameterDefinition.DefaultValueForType(type),
        };
    }
}

/// <summary>An undo must never delete a function that someone has since
/// edited or referenced elsewhere, even if its original call is removed.</summary>
internal sealed class FunctionHistoryChange(
    IList<GraphListItemViewModel> functions, IList<GraphListItemViewModel> events,
    GraphListItemViewModel function, string callerId)
{
    private readonly string _snapshot = JsonSerializer.Serialize(function.Graph);
    private readonly string _name = function.Name;
    internal long EstimatedBytes => _snapshot.Length * 2L;

    internal void Apply(bool undo)
    {
        var existing = functions.FirstOrDefault(f => f.Id == function.Id);
        if (!undo)
        {
            if (existing is null) functions.Add(function);
            return;
        }
        if (existing is null || existing.Name != _name || existing.IsPublicToLibrary || JsonSerializer.Serialize(existing.Graph) != _snapshot ||
            functions.Concat(events).Where(g => g.Id != callerId)
                .SelectMany(g => g.Graph.Nodes).Any(n => n.FunctionId == function.Id)) return;
        functions.Remove(existing);
    }
}
