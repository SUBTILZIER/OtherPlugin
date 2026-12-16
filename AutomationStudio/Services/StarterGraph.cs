using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Services;

/// <summary>A deterministic first run: no desktop input, external processes or files.</summary>
internal static class StarterGraph
{
    // A local stand-in for a match: changing either producer updates the log,
    // but an example run never captures the screen or injects desktop input.
    internal static GraphFileModel CreateFormat(string name)
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode(0, 20);
        var label = (ValueToolNodeViewModel)factory.CreateNode(NodeKind.TextLiteral, 0, 182);
        label.Title = "示例结果";
        label.SetDefault("text", "成功");
        var point = (NumberNodeViewModel)factory.CreateNode(NodeKind.MakePoint, 0, 326);
        point.TrySetDefault("x", 320);
        point.TrySetDefault("y", 180);
        var text = (ValueToolNodeViewModel)factory.CreateNode(NodeKind.FormatText, 356, 192);
        text.ChangePattern(GraphCore.TextPattern.ImageExample);
        var print = factory.CreateNode(NodeKind.PrintLog, 764, 20);
        editor.RunBatchedEdit(() =>
        {
            foreach (var n in new NodeBaseViewModel[] { start, label, point, text, print }) editor.AddNode(n);
            editor.CreateConnection(start.FindPin("exec_out")!, print.FindPin("exec_in")!);
            editor.CreateConnection(label.FindPin("value")!, text.FindPin("arg_x")!);
            editor.CreateConnection(point.FindPin("value")!, text.FindPin("arg_y")!);
            editor.CreateConnection(text.FindPin("value")!, print.FindPin("message")!);
        });
        return editor.ExportGraphModel(name);
    }

    internal static GraphFileModel CreateIndexedArray(string name) => ArrayDemo(name, true);

    internal static GraphFileModel CreatePointArray(string name) => ArrayDemo(name, false);

    private static GraphFileModel ArrayDemo(string name, bool range)
    {
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        graph.AddNode(factory.CreateStartNode(45, 50));
        var binding = range
            ? new VariableBinding("等待毫秒", Type: PinKind.IntegerArray, Literal: "[100,200,300,400,500]")
            : new VariableBinding("目标坐标", Type: PinKind.PointArray, Literal: "[[120,80],[-24,255],[620,360]]");
        VariableDefinitions.Save(graph, null, binding);
        var loop = (IterationNodeViewModel)ArrayBlueprints.FromVariable(graph, factory, binding, range ? "range" : "each");
        if (range)
        {
            loop.SetBound("first_index", 1);
            loop.SetBound("step", 2);
        }
        else graph.Nodes.OfType<ValueToolNodeViewModel>().Single(n => n.IsFormat)
            .ChangePattern("第 {索引} 项：X={元素:X}，Y={元素:Y}");
        return graph.ExportGraphModel(name);
    }

    internal static GraphFileModel CreateAccumulator(string name)
    {
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var numbers = new VariableBinding("分值", Type: PinKind.IntegerArray, Literal: "[10,20,30]");
        var total = new VariableBinding("总分", Type: PinKind.Integer, Literal: "0");
        var entry = factory.CreateStartNode(20, 20);
        var items = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.GetVariable, numbers) { X = 20, Y = 174 };
        var each = (IterationNodeViewModel)factory.CreateNode(NodeKind.ForEachLoop, 380, 20);
        var previous = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.GetVariable, total) { X = 380, Y = 306 };
        var add = factory.CreateNode(NodeKind.IntegerAdd, 765, 188);
        var assign = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.SetVariable, total) { X = 1114, Y = 20 };
        var result = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.GetVariable, total) { X = 748, Y = 492 };
        var log = factory.CreateNode(NodeKind.PrintLog, 1114, 366);
        graph.RunBatchedEdit(() =>
        {
            graph.AddNode(entry);
            VariableDefinitions.Save(graph, null, numbers);
            VariableDefinitions.Save(graph, null, total);
            foreach (var n in new NodeBaseViewModel[] { items, each, previous, add, assign, result, log }) graph.AddNode(n);
            graph.CreateConnection(entry.FindPin("exec_out")!, each.FindPin("exec_in")!);
            graph.CreateConnection(items.FindPin("value")!, each.FindPin("items")!);
            graph.CreateConnection(each.FindPin("exec_loop_body")!, assign.FindPin("exec_in")!);
            graph.CreateConnection(each.FindPin("item")!, add.FindPin("a")!);
            graph.CreateConnection(previous.FindPin("value")!, add.FindPin("b")!);
            graph.CreateConnection(add.FindPin("value")!, assign.FindPin("input")!);
            graph.CreateConnection(each.FindPin("exec_completed")!, log.FindPin("exec_in")!);
            graph.CreateConnection(result.FindPin("value")!, log.FindPin("message")!);
        });
        return graph.ExportGraphModel(name);
    }

    internal static GraphFileModel CreateConversion(string name)
    {
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var number = new VariableBinding("原值", Type: PinKind.Float, Literal: "-3.75");
        var entry = factory.CreateStartNode(20,20);
        var read = new VariableNodeViewModel(factory.CreateNodeId(), NodeKind.GetVariable, number) { X = 20, Y = 152 };
        var truncate = factory.CreateNode(NodeKind.MathTruncate,380,246);
        var widen = factory.CreateNode(NodeKind.IntegerToFloat,735,412);
        var format = (ValueToolNodeViewModel)factory.CreateNode(NodeKind.FormatText, 735, 160);
        format.ChangePattern("{原值:F2} → {整数} → {浮点:F2}");
        var log = factory.CreateNode(NodeKind.PrintLog, 735, 20);
        graph.RunBatchedEdit(() =>
        {
            graph.AddNode(entry);
            VariableDefinitions.Save(graph,null,number);
            foreach (var n in new NodeBaseViewModel[] { read, truncate, widen, format, log }) graph.AddNode(n);
            graph.CreateConnection(entry.FindPin("exec_out")!,log.FindPin("exec_in")!);
            graph.CreateConnection(read.FindPin("value")!,truncate.FindPin("input")!);
            graph.CreateConnection(truncate.FindPin("value")!,widen.FindPin("input")!);
            graph.CreateConnection(read.FindPin("value")!,format.FindPin("arg_原值")!);
            graph.CreateConnection(truncate.FindPin("value")!,format.FindPin("arg_整数")!);
            graph.CreateConnection(widen.FindPin("value")!,format.FindPin("arg_浮点")!);
            graph.CreateConnection(format.FindPin("value")!,log.FindPin("message")!);
        });
        return graph.ExportGraphModel(name);
    }

    internal static GraphFileModel CreateDataFlow(string name)
    {
        var editor = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode(0, 88);
        var random = (NumberNodeViewModel)factory.CreateNode(NodeKind.RandomInteger, 0, 234);
        random.TrySetDefault("min", 200);
        random.TrySetDefault("max", 800);
        var delay = (DelayNodeViewModel)factory.CreateNode(NodeKind.Delay, 352, 88);
        var log = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 680, 88);
        log.Title = "打印本次时长";
        editor.RunBatchedEdit(() =>
        {
            foreach (var node in new NodeBaseViewModel[] { start, random, delay, log }) editor.AddNode(node);
            editor.CreateConnection(start.FindPin("exec_out")!, delay.FindPin("exec_in")!);
            editor.CreateConnection(random.FindPin("value")!, delay.FindPin("delay_ms")!);
            editor.CreateConnection(delay.FindPin("exec_out")!, log.FindPin("exec_in")!);
            // Use the consumed value. Reading a random source in a second
            // action deliberately samples again.
            editor.CreateConnection(delay.FindPin("duration_ms")!, log.FindPin("message")!);
        });
        return editor.ExportGraphModel(name);
    }

    internal static GraphFileModel Create(string name)
    {
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode(20, 160);
        var delay = (DelayNodeViewModel)factory.CreateNode(NodeKind.Delay, 264, 160);
        delay.DelayMs = 800;
        var branch = (IfNodeViewModel)factory.CreateNode(NodeKind.If, 524, 160);
        branch.ConditionValue = true;
        var yes = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 812, 60);
        var no = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 812, 260);
        yes.Message = "条件成立，任务已完成";
        no.Message = "条件不成立，稍后再试";

        graph.RunBatchedEdit(() =>
        {
            foreach (var node in new NodeBaseViewModel[] { start, delay, branch, yes, no })
                graph.AddNode(node);
            graph.CreateConnection(start.FindPin("exec_out")!, delay.FindPin("exec_in")!);
            graph.CreateConnection(delay.FindPin("exec_out")!, branch.FindPin("exec_in")!);
            graph.CreateConnection(branch.FindPin("exec_true")!, yes.FindPin("exec_in")!);
            graph.CreateConnection(branch.FindPin("exec_false")!, no.FindPin("exec_in")!);
        });
        return graph.ExportGraphModel(name);
    }
}
