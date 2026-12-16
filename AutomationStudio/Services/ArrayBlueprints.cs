using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

/// <summary>Small editable subgraphs, all made from ordinary public nodes.
/// Callers put each expansion inside one GraphCommandService transaction.</summary>
internal static class ArrayBlueprints
{
    internal static PinViewModel? Output(NodeBaseViewModel node) =>
        node.OutputPins.FirstOrDefault(p => ArrayKinds.IsArray(p.Kind));

    internal static PinKind ArrayType(PinViewModel pin)
    {
        var type = ArrayKinds.Hint(pin);
        return ArrayKinds.IsTyped(type) ? type : PinKind.StringArray;
    }

    internal static IterationNodeViewModel Loop(GraphEditorService graph, NodeFactory factory, PinViewModel source,
        bool byIndex, bool print = true)
    {
        if (!source.IsOutput || !ArrayKinds.IsArray(source.Kind) || !graph.Nodes.Contains(source.Owner))
            throw new InvalidOperationException("请选择有效的数组输出。");
        PinKind type = ArrayType(source);
        var root = source.Owner;
        double x = Math.Max(0, root.X + root.Width + 82);
        double y = Math.Max(0, root.Y - (byIndex ? 336 : 170));
        var loop = (IterationNodeViewModel)factory.CreateNode(byIndex ? NodeKind.ForRange : NodeKind.ForEachLoop, x, y);
        NodeBaseViewModel Place(NodeKind kind, double left, double top)
        {
            var n = factory.CreateNode(kind, left, top);
            if (ArrayPinInference.Kind(n).HasValue) ArrayPinInference.Apply(n, type);
            n.Y = NumericSourceBuilder.FreeRow(graph, n, top);
            graph.AddNode(n);
            return n;
        }
        void Connect(NodeBaseViewModel a, string output, NodeBaseViewModel b, string input) =>
            graph.CreateConnection(a.OutputPins.Single(p => p.Name == output), b.InputPins.Single(p => p.Name == input));

        graph.RunBatchedEdit(() =>
        {
            if (!byIndex) loop.ChangeArrayType(type);
            loop.Y = NumericSourceBuilder.FreeRow(graph, loop, y);
            graph.AddNode(loop);
            if (byIndex)
            {
                var last = Place(NodeKind.ArrayLastIndex, root.X, Math.Max(0, root.Y - 160));
                Connect(root, source.Name, last, "items");
                loop.SetBound("last_index", -1);
                Connect(last, "value", loop, "last_index");
            }
            if (!byIndex) Connect(root, source.Name, loop, "items");
            // Never replace a workflow the user already wired.
            var owner = root.InputPins.Any(p => p.IsExecution) ? root : graph.Nodes.FirstOrDefault(n => n.NodeKind == NodeKind.Start);
            if (owner?.FindPin("exec_out") is { IsOutput: true } exec &&
                !graph.Connections.Any(c => c.SourcePin == exec))
                graph.CreateConnection(exec, loop.FindPin("exec_in")!);

            NodeBaseViewModel item = loop;
            string itemPin = "item";
            double next = x + loop.Width + 72;
            if (byIndex)
            {
                item = Place(NodeKind.ArrayGet, x, Math.Max(root.Y, loop.Y + loop.Height + 120));
                itemPin = "value";
                Connect(root, source.Name, item, "items");
                Connect(loop, "index", item, "index");
                next = x + loop.Width + 92;
            }
            if (print)
            {
                var fmt = (ValueToolNodeViewModel)Place(NodeKind.FormatText, next, Math.Max(item.Y, loop.Y + 208));
                fmt.ChangePattern("[{索引}] {元素}");
                Connect(loop, "index", fmt, "arg_索引");
                Connect(item, itemPin, fmt, "arg_元素");
                var log = Place(NodeKind.PrintLog, next, loop.Y);
                Connect(loop, "exec_loop_body", log, "exec_in");
                Connect(fmt, "value", log, "message");
            }
            graph.UpdatePinConnectionStates();
        });
        return loop;
    }

    internal static IterationNodeViewModel ConvertCount(GraphEditorService graph, NodeFactory factory, ForLoopNodeViewModel old)
    {
        if (!graph.Nodes.Contains(old)) throw new InvalidOperationException("原循环已移除。");
        var range = new IterationNodeViewModel(old.Id, NodeKind.ForRange)
        {
            NodeNumber = old.NodeNumber,
            X = old.X,
            Y = old.Y,
            Breakpoint = old.Breakpoint,
            Annotation = old.Annotation,
            EndCondition = old.EndConditionValue
        };
        if (old.Title != Interaction.NodePresentationCatalog.Get(NodeKind.ForLoop).DisplayName) range.Title = old.Title;
        range.SetBound("last_index", old.LoopCount - 1);
        var edges = graph.Connections.Where(c => c.SourcePin.Owner == old || c.TargetPin.Owner == old)
            .Select(c => (From: c.SourcePin, To: c.TargetPin)).ToArray();
        graph.RunBatchedEdit(() =>
        {
            graph.RemoveNode(old);
            graph.AddNode(range);
            foreach (var edge in edges)
            {
                var from = edge.From.Owner == old ? range.FindPin(edge.From.Name)! : edge.From;
                if (edge.To.Owner == old && edge.To.Name == "loop_count")
                {
                    var minus = (NumberNodeViewModel)factory.CreateNode(NodeKind.IntegerSubtract, Math.Max(0, range.X - 354), 0);
                    minus.TrySetDefault("b", 1);
                    minus.Y = NumericSourceBuilder.FreeRow(graph, minus, range.Y + 128);
                    graph.AddNode(minus);
                    graph.CreateConnection(from, minus.FindPin("a")!);
                    graph.CreateConnection(minus.FindPin("value")!, range.FindPin("last_index")!);
                    continue;
                }
                var to = edge.To.Owner == old ? range.FindPin(edge.To.Name)! : edge.To;
                graph.CreateConnection(from, to);
            }
            graph.UpdatePinConnectionStates();
        });
        return range;
    }

    internal static NodeBaseViewModel FromVariable(GraphEditorService graph, NodeFactory factory, VariableBinding v, string operation)
    {
        var start = graph.Nodes.FirstOrDefault(n => n.NodeKind == NodeKind.Start);
        double left = Math.Max(40, start?.X ?? 0);
        double top = Math.Max(164, (start?.Y ?? 0) + (operation == "range" ? 336 : 170));
        var read = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.GetVariable, v) { X = left };
        read.Y = NumericSourceBuilder.FreeRow(graph, read, top);
        graph.AddNode(read);
        if (operation is "each" or "range")
            return Loop(graph, factory, read.FindPin("value")!, operation == "range");
        var kind = operation switch
        {
            "get" => NodeKind.ArrayGet,
            "add" => NodeKind.ArrayAdd,
            "set" => NodeKind.ArraySet,
            "remove" => NodeKind.ArrayRemoveAt,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var tool = (ValueToolNodeViewModel)factory.CreateNode(kind, left + read.Width + 80, top);
        tool.ChangeArrayType(v.Type);
        tool.Y = NumericSourceBuilder.FreeRow(graph, tool, read.Y);
        graph.AddNode(tool);
        graph.CreateConnection(read.FindPin("value")!, tool.FindPin("items")!);
        if (kind != NodeKind.ArrayGet)
        {
            var write = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.SetVariable, v)
            {
                X = tool.X + tool.Width + 82
            };
            write.Y = NumericSourceBuilder.FreeRow(graph, write, Math.Max(0, tool.Y - 130));
            graph.AddNode(write);
            graph.CreateConnection(tool.FindPin("value")!, write.FindPin("input")!);
            if (start?.FindPin("exec_out") is { } exec && !graph.Connections.Any(c => c.SourcePin == exec))
                graph.CreateConnection(exec, write.FindPin("exec_in")!);
        }
        graph.UpdatePinConnectionStates();
        return tool;
    }
}
