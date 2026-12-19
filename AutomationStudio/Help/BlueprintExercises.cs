using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudioWpf.Help;

/// <summary>Real editable graphs; never generate these in a personal workspace
/// on startup. All examples use local data and log output only.</summary>
internal sealed partial class BlueprintExercises
{
    private readonly GraphEditorService _graph = new();
    private readonly NodeFactory _factory = new();

    private NodeBaseViewModel Add(NodeKind kind, int x, int y)
    {
        var n = kind == Start ? _factory.CreateStartNode(x, y) : _factory.CreateNode(kind, x, y);
        _graph.AddNode(n);
        return n;
    }

    private NodeBaseViewModel Connect(NodeBaseViewModel from, NodeBaseViewModel to, string output = "exec_out", string input = "exec_in")
    {
        var a = from.OutputPins.Single(p => p.Name == output);
        var b = to.InputPins.Single(p => p.Name == input);
        if (!_graph.CanConnect(a, b, out string reason)) throw new InvalidOperationException(reason);
        _graph.CreateConnection(a, b);
        return to;
    }

    private ValueToolNodeViewModel Tool(NodeKind kind, int x, int y, params string[] values)
    {
        var node = (ValueToolNodeViewModel)Add(kind, x, y);
        for (int i = 0; i < values.Length; i++) node.SetDefault(node.Fields[i].Name, values[i]);
        return node;
    }

    private NumberNodeViewModel MathNode(NodeKind kind, int x, int y, params double[] inputs)
    {
        var node = (NumberNodeViewModel)Add(kind, x, y);
        for (int i = 0; i < inputs.Length; i++)
            if (!node.TrySetDefault(node.Spec.Arguments[i].Name, inputs[i]))
                throw new InvalidOperationException(node.Title);
        return node;
    }

    private NodeBaseViewModel Print(NodeBaseViewModel source, int x, int y, string text = "", string exec = "exec_out")
    {
        var print = (PrintLogNodeViewModel)Add(PrintLog, x, y);
        print.Message = text;
        return Connect(source, print, exec);
    }

    private void Format(NodeBaseViewModel print, int x, int y, string pattern,
        params (string key, NodeBaseViewModel source, string output)[] values)
    {
        var format = Tool(FormatText, x, y);
        format.ChangePattern(pattern);
        foreach (var (key, source, output) in values) Connect(source, format, output, TextPattern.Pin(key));
        Connect(format, print, "value", "message");
    }

    private ForLoopNodeViewModel Loop(NodeBaseViewModel start, int count)
    {
        var loop = (ForLoopNodeViewModel)Add(ForLoop, 270, 70);
        loop.LoopCount = count;
        Connect(start, loop);
        return loop;
    }

    internal GraphFileModel Build(int number)
    {
        var start = Add(Start, 30, 70);
        switch (number)
        {
            case 26:
                {
                    var values = Tool(ArrayLiteral, 24, 310);
                    values.ChangeArrayType(PinKind.IntegerArray);
                    values.SetDefault("items", "[493,794,224,497,384]");
                    var loop = (IterationNodeViewModel)Add(ForEachLoop, 336, 70);
                    loop.ChangeArrayType(PinKind.IntegerArray);
                    var delay = Add(Delay, 698, 70);
                    var branch = Add(If, 1190, 70);
                    var test = MathNode(IntegerGreater, 959, 238, 0, 500);
                    Connect(start, loop); Connect(values, loop, "value", "items");
                    Connect(loop, delay, "exec_loop_body"); Connect(loop, delay, "item", "delay_ms");
                    Connect(delay, branch); Connect(delay, test, "duration_ms", "a");
                    Connect(test, branch, "value", "condition");
                    var left = _factory.CreateRerouteNode(PinKind.Integer, 938, 363);
                    var right = _factory.CreateRerouteNode(PinKind.Integer, 1398, 363);
                    _graph.AddNode(left);
                    _graph.AddNode(right);
                    Connect(delay, left, "duration_ms", "in");
                    Connect(left, right, "out", "in");
                    Connect(right, Print(branch, 1468, 70, "", "exec_true"), "out", "message");
                    Print(loop, 692, 448, "结束循环", "exec_completed");
                    break;
                }
            case 27:
                {
                    var eq = Tool(TextEqual, 300, 230, "001", "1");
                    var branch = Connect(start, Add(If, 620, 70));
                    Connect(eq, branch, "value", "condition");
                    Print(branch, 960, 30, "编号相同", "exec_true");
                    Print(branch, 960, 230, "编号不同", "exec_false");
                    break;
                }
            case 28:
                {
                    var n = MathNode(IntegerConstant, 42, 222, 497);
                    var f = MathNode(IntegerToFloat, 322, 394);
                    Connect(n, f, "value", "input");
                    Format(Print(start, 1020, 70), 620, 226, "整数 {i} · 浮点 {f} · 两位 {f:F2}", ("i", n, "value"), ("f", f, "value"));
                    break;
                }
            case 29:
                {
                    var parse = Tool(TextToInt, 54, 270, "12x");
                    var choice = MathNode(SelectInteger, 484, 210, 1, 0, -1);
                    Connect(parse, choice, "valid", "condition"); Connect(parse, choice, "value", "a");
                    Connect(choice, Print(start, 826, 70), "value", "message");
                    break;
                }
            case 30:
                {
                    var loop = Loop(start, 3);
                    var sw = Add(SwitchInteger, 656, 70);
                    Connect(loop, sw, "exec_loop_body"); Connect(loop, sw, "index", "selection");
                    Print(sw, 1060, 15, "首次", FlowSpec.Path(0)); Print(sw, 1060, 180, "第二次", FlowSpec.Path(1));
                    Print(sw, 1060, 345, "其他", "exec_default");
                    break;
                }
            case 31:
                {
                    var loop = Loop(start, 3);
                    var seq = (FlowNodeViewModel)Add(Sequence, 650, 70);
                    seq.AddDynamicPin();
                    Connect(loop, seq, "exec_loop_body");
                    var once = Connect(seq, Add(DoOnce, 1010, 20), FlowSpec.Path(0));
                    var twice = Connect(seq, Add(DoN, 1010, 210), FlowSpec.Path(1));
                    ((FlowNodeViewModel)twice).SetDefault("limit", "2");
                    var flip = Connect(seq, Add(FlipFlop, 1010, 420), FlowSpec.Path(2));
                    Print(once, 1390, 20, "初始化"); Print(twice, 1390, 210, "前两次");
                    Print(flip, 1390, 388, "A", "exec_a"); Print(flip, 1390, 560, "B", "exec_b");
                    break;
                }
            case 32:
                {
                    var values = Tool(ArrayLiteral, 20, 254);
                    values.ChangeArrayType(PinKind.IntegerArray);
                    values.SetDefault("items", "[8,2,8,5]");
                    var unique = Tool(ArrayUnique, 352, 254);
                    var sort = Tool(ArraySort, 676, 254);
                    var avg = Add(IntegerArrayAverage, 1000, 380);
                    Connect(values, unique, "value", "items"); Connect(unique, sort, "value", "items");
                    Connect(sort, avg, "value", "items");
                    Format(Print(start, 1740, 70), 1350, 218, "去重排序 {a} · 平均 {b}", ("a", sort, "value"), ("b", avg, "value"));
                    break;
                }
            case 33:
                {
                    var loop = Loop(start, 5);
                    var r = MathNode(StreamInteger, 340, 292, 1, 10, 42);
                    var check = MathNode(IntegerInRange, 714, 345, 0, 3, 7, 1, 0);
                    Connect(r, check, "value", "input");
                    Format(Print(loop, 1460, 70, "", "exec_loop_body"), 1040, 225, "抽到 {x} · 在区间内 {ok}", ("x", r, "value"), ("ok", check, "value"));
                    break;
                }
            case 34:
                {
                    var a = Tool(TextToColor, 34, 270, "#4FA3FF");
                    var test = Tool(ColorNearlyEqual, 440, 225, "#4FA3FF", "#50AAFF", "8");
                    Connect(a, test, "value", "a");
                    var branch = Connect(start, Add(If, 840, 70));
                    Connect(test, branch, "value", "condition");
                    Print(branch, 1150, 24, "颜色接近", "exec_true"); Print(branch, 1150, 232, "差异较大", "exec_false");
                    break;
                }
            case 35:
                {
                    var rect = Tool(MakeRect, 46, 245, "100", "80", "60", "40");
                    var center = Tool(RectCenter, 410, 245);
                    var dist = Tool(PointDistance, 770, 245, "0,0", "100,60");
                    Connect(rect, center, "value", "rect"); Connect(center, dist, "value", "a");
                    Format(Print(start, 1500, 70), 1110, 228, "中心 {p} · 距离 {d}", ("p", center, "value"), ("d", dist, "value"));
                    break;
                }
            case 36:
                {
                    var cond = Tool(BooleanLiteral, 34, 255, "False");
                    var wait = (FlowNodeViewModel)Add(WaitUntil, 430, 70);
                    wait.SetDefault("timeout_ms", "100");
                    Connect(start, wait); Connect(cond, wait, "value", "condition");
                    Print(wait, 884, 24, "条件成立"); Print(wait, 884, 217, "已超时", "exec_timeout");
                    break;
                }
            case 37:
                {
                    var variable = new VariableBinding("触发数", Type: PinKind.Integer, Literal: "0");
                    VariableDefinitions.Save(_graph, null, variable);
                    var loop = Loop(start, 5);
                    var seq = Connect(loop, Add(Sequence, 640, 70), "exec_loop_body");
                    var gate = Add(Gate, 988, 70);
                    Connect(seq, gate, FlowSpec.Path(0), "exec_toggle"); Connect(seq, gate, FlowSpec.Path(1));
                    var counter = (VariableNodeViewModel)Add(Increment, 1310, 70);
                    counter.Binding = variable;
                    Connect(gate, counter);
                    Connect(counter, Print(counter, 1600, 70), "value", "message");
                    break;
                }
            case 38:
                {
                    var ease = MathNode(EaseInOut, 42, 240, 0, 100, .25, 2);
                    var angle = MathNode(DeltaAngle, 42, 480, 350, 10);
                    Format(Print(start, 918, 70), 468, 252, "缓动 {x} · 最短角度差 {a}", ("x", ease, "value"), ("a", angle, "value"));
                    break;
                }
            case 39:
                {
                    var loop = Loop(start, 4);
                    var gate = (FlowNodeViewModel)Add(MultiGate, 646, 70);
                    gate.SetDefault("loop", "True"); gate.AddDynamicPin();
                    Connect(loop, gate, "exec_loop_body");
                    for (int i = 0; i < 3; i++) Print(gate, 1030, 15 + 174 * i, $"出口 {i}", FlowSpec.Path(i));
                    break;
                }
            case 40:
                {
                    var loop = Loop(start, 5);
                    var random = MathNode(RandomInteger, 170, 310, 200, 800);
                    var convert = MathNode(IntegerToFloat, 462, 355);
                    var delay = Add(Delay, 738, 70);
                    var compare = MathNode(IntegerGreater, 1010, 252, 0, 500);
                    var branch = Add(If, 1260, 70);
                    Connect(loop, delay, "exec_loop_body");
                    Connect(random, convert, "value", "input");
                    Connect(convert, delay, "value", "delay_ms");
                    Connect(delay, branch);
                    Connect(delay, compare, "duration_ms", "a");
                    Connect(compare, branch, "value", "condition");
                    var asFloat = MathNode(IntegerToFloat, 1140, 405);
                    Connect(delay, asFloat, "duration_ms", "input");
                    Connect(asFloat, Print(branch, 1550, 70, "", "exec_true"), "value", "message");
                    break;
                }
            case 41:
                {
                    var original = Tool(TextToDate, 30, 260, "2026-12-18T23:59:59.500+08:00");
                    var later = Tool(DateAddSeconds, 415, 352, "2000-01-01T00:00:00Z", "0.5");
                    var diff = Tool(DateDiffSeconds, 832, 215);
                    Connect(original, later, "value", "time");
                    Connect(original, diff, "value", "start");
                    Connect(later, diff, "value", "end");
                    Format(Print(start, 1610, 70), 1192, 268, "间隔 {d} 秒 · 结束 {t:yyyy-MM-dd HH:mm:ss}",
                        ("d", diff, "value"), ("t", later, "value"));
                    break;
                }
            case 42:
                {
                    var draw = MathNode(StreamInteger, 30, 302, 1, 10, 42);
                    var stop = MathNode(IntegerGreater, 346, 216, 0, 5);
                    var loop = (ForLoopNodeViewModel)Add(ForLoop, 634, 70);
                    loop.LoopCount = 5;
                    var text = Tool(IntegerToText, 658, 340);
                    var branch = Add(If, 1076, 326);
                    Connect(start, loop);
                    Connect(draw, stop, "value", "a");
                    Connect(stop, loop, "value", "end_condition");
                    Connect(draw, text, "value", "input");
                    Connect(text, Print(loop, 1076, 40, "", "exec_loop_body"), "value", "message");
                    Connect(loop, branch, "exec_completed");
                    Connect(loop, branch, IterationCatalog.ConditionExit, "condition");
                    Print(branch, 1390, 240, "满足条件，退出", "exec_true");
                    Print(branch, 1390, 426, "达到次数上限", "exec_false");
                    break;
                }
            default: throw new ArgumentOutOfRangeException(nameof(number));
        }
        _graph.UpdatePinConnectionStates();
        return _graph.ExportGraphModel("主事件图");
    }
}
