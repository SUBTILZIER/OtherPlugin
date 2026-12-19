using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using Node = AutomationStudioWpf.Graph.NodeBaseViewModel;

namespace AutomationStudioWpf.Help;

internal static class CourseExamples
{
    // A real action is never hidden on the simulation graph, including when
    // saved, copied, resumed at a node or exported. Generate a separate asset.
    internal static ContentAssetViewModel Build(int number, bool live = false, bool preview = false)
    {
        var lesson = Course.Units.Single(l => l.Number == number);
        if (live && !lesson.HasLiveCopy) throw new ArgumentException("此课不含实操副本。");
        var asset = new ContentAssetViewModel { Name = lesson.Title, Kind = ContentAssetKind.Script,
            IsScriptEnabled = false, RunSettings = new ScriptRunSettings() };
        var main = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        asset.EventGraphs.Add(main);
        main.Graph = new BlueprintExercises().BuildCourse(lesson.Unit, asset, live, preview);
        return asset;
    }
}

internal sealed partial class BlueprintExercises
{
    private const string Body = "exec_loop_body", End = "exec_completed", Yes = "exec_true", No = "exec_false";
    private const int Data = 0, Work = 1, Init = 2, Check = 3, Error = 4;
    private readonly List<(int Column, int Tone, string Label)> _steps = [];

    // During construction X and Y are grid indices. Only after the dynamic
    // pins and types are resolved do we compute sizes and editable frames.
    private void Note(int column, int tone, string text) => _steps.Add((column, tone, text));

    private GraphFileModel Layout(string name = "主事件图", GraphAssetKind kind = GraphAssetKind.EventGraph)
    {
        _graph.UpdatePinConnectionStates();
        var cells = _graph.Nodes.Select(n => (Node:n, Col:(int)n.X, Row:(int)n.Y)).ToArray();
        double y = 100;
        foreach (var row in cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            foreach (var c in row) c.Node.Y = y;
            y += row.Max(c => c.Node.Height) + 70;
        }
        double x = 40;
        var steps = _steps.OrderBy(s => s.Column).ToArray();
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var nodes = cells.Where(c => c.Col >= step.Column && (i+1 == steps.Length || c.Col < steps[i+1].Column)).ToArray();
            foreach (var col in nodes.GroupBy(c => c.Col).OrderBy(g => g.Key))
            {
                foreach (var c in col) c.Node.X = x;
                x += col.Max(c => c.Node.Width) + 86;
            }
            var bounds = GraphFrames.Enclose(nodes.Select(c => c.Node), []);
            string text = $"{i+1} · {step.Label}";
            double width = Math.Max(bounds.Width, 68 + 15 * text.Length);
            _graph.Frames.Add(new($"course-{i+1}", text, bounds.X, bounds.Y, width, bounds.Height, step.Tone));
            x += width - bounds.Width;
        }
        return _graph.ExportGraphModel(name, kind);
    }

    private Node Link(Node a, Node b, string input, string output = "value") => Connect(a, b, output, input);
    private Node Branch(Node from, Node flag, int x, int y, string exec = "exec_out", string pin = "value")
        => Link(flag, Connect(from, Add(If, x, y), exec), "condition", pin);
    private void Outcomes(Node branch, int x, string yes, string no)
    {
        Print(branch, x, 0, yes, Yes);
        Print(branch, x, 1, no, No);
    }
    private Node Echo(Node from, Node value, int x, int y, string exec = "exec_out", string pin = "value")
        => Link(value, Print(from, x, y, "", exec), "message", pin);
    private Node Repeat(Node start, int count)
    {
        var loop = (ForLoopNodeViewModel)Add(ForLoop, 1, 0);
        loop.LoopCount = count;
        return Connect(start, loop);
    }
    private Node Range(Node start, int last)
    {
        var loop = (IterationNodeViewModel)Add(ForRange, 1, 0);
        loop.SetBound("first_index", 1);
        loop.SetBound("last_index", last);
        return Connect(start, loop);
    }
    private Node Each(Node source, PinKind type, string items, int x = 1)
    {
        var loop = (IterationNodeViewModel)Add(ForEachLoop, x, 0);
        loop.ChangeArrayType(type);
        loop.Items = items;
        return Connect(source, loop);
    }
    private VariableBinding Variable(string name, string initial = "0", PinKind type = PinKind.Integer)
    {
        var binding = new VariableBinding(name, Type: type, Literal: initial);
        VariableDefinitions.Save(_graph, null, binding);
        return binding;
    }
    private Node Var(VariableBinding binding, int x, int y, NodeKind kind = GetVariable)
    {
        var node = (VariableNodeViewModel)Add(kind, x, y);
        node.Binding = binding;
        return node;
    }
    private Node Store(VariableBinding binding, Node source, string exec, Node value, int x, int y)
        => Link(value, Connect(source, Var(binding, x, y, SetVariable), exec), "input");
    private Node Pause(Node from, int x, int y, int ms, string exec = "exec_out")
    {
        var delay = (DelayNodeViewModel)Add(Delay, x, y);
        delay.DelayMs = ms;
        return Connect(from, delay, exec);
    }

    internal GraphFileModel BuildCourse(int unit, ContentAssetViewModel asset, bool live, bool preview)
    {
        var start = Add(Start, 0, 0);
        switch (unit)
        {
            case 1:
                Note(0, Init, "从这里出发"); Note(1, Work, "沿白线先问好，再宣布开始");
                Print(Print(start, 1, 0, "你好，节点喵"), 2, 0, "练习开始");
                break;
            case 2:
            {
                Note(0, Init, "设定 3 轮"); Note(2, Data, "3 减从 0 起的索引"); Note(3, Work, "每轮等一秒，完成只走一次");
                var loop = Repeat(start, 3);
                var sub = Link(loop, MathNode(IntegerSubtract, 2, 1, 3, 0), "b", "index");
                Pause(Echo(loop, sub, 3, 0, Body), 4, 0, 1000);
                Print(loop, 3, 2, "时间到", End);
                break;
            }
            case 3:
            case 4:
            {
                bool levels = unit == 4;
                Note(0, Init, "修改这里的分数"); Note(1, Check, levels ? "先看是否达到 90" : "等于 60 也通过");
                var score = MathNode(IntegerConstant, 0, 1, levels ? 85 : 60);
                var above = Link(score, MathNode(IntegerGreaterEqual, 1, 1, 0, levels ? 90 : 60), "a");
                var grade = Branch(start, above, 2, 0);
                if (!levels)
                {
                    Note(3, Work, "只打印选中的一条");
                    Outcomes(grade, 3, "及格", "不及格");
                }
                else
                {
                    Note(3, Check, "不足 90 再判断 60"); Note(5, Work, "合格或补考");
                    Print(grade, 3, 0, "优秀", Yes);
                    var pass = Link(score, MathNode(IntegerGreaterEqual, 3, 2, 0, 60), "a");
                    Outcomes(Branch(grade, pass, 4, 1, No), 5, "合格", "需补考");
                }
                break;
            }
            case 5:
            {
                Note(0, Init, "两个数供四路共用"); Note(1, Data, "分别计算四则运算"); Note(2, Work, "用模板只打印一行");
                var a = MathNode(IntegerConstant, 0, 1, 12);
                var b = MathNode(IntegerConstant, 0, 2, 3);
                Node Op(NodeKind kind, int row) => Link(b, Link(a, MathNode(kind, 1, row), "a"), "b");
                Format(Print(start, 3, 0), 2, 1, "和 {s} · 差 {d} · 积 {p} · 商 {q}",
                    ("s", Op(IntegerAdd, 0), "value"), ("d", Op(IntegerSubtract, 1), "value"),
                    ("p", Op(IntegerMultiply, 2), "value"), ("q", Op(IntegerDivide, 3), "value"));
                break;
            }
            case 6:
            {
                Note(0, Init, "范围包含 1 和 3"); Note(2, Data, "D3 补齐三位，再打印");
                var loop = Range(start, 3);
                Format(Print(loop, 3, 0, "", Body), 2, 1, "工单-{n:D3}", ("n", loop, "index"));
                break;
            }
            case 7:
            {
                Note(0, Init, "循环 3 次"); Note(2, Data, "上路加一，下路读合计"); Note(3, Work, "区分每轮和完成");
                var count = Variable("次数");
                var loop = Repeat(start, 3);
                var add = Connect(loop, Var(count, 2, 0, Increment), Body);
                Echo(add, add, 4, 0);
                Format(Print(loop, 4, 1, "", End), 3, 2, "合计 {n}", ("n", Var(count, 2, 2), "value"));
                break;
            }
            case 8:
            {
                Note(0, Init, "循环 4 次"); Note(2, Data, "读取旧值并取反"); Note(4, Work, "保存新状态后再显示");
                var state = Variable("开关", "False", PinKind.Boolean);
                var not = Link(Var(state, 2, 1), Add(BooleanNot, 3, 1), "value");
                var write = Connect(Repeat(start, 4), Var(state, 4, 0, SetVariable), Body);
                Link(not, write, "input", "result");
                Echo(write, Link(write, Tool(SelectText, 5, 1, "True", "开", "关"), "condition"), 6, 0);
                break;
            }
            case 9:
            {
                Note(0, Init, "逐个检查正负数和零"); Note(2, Check, "余数为零才是偶数"); Note(4, Work, "把原数和标签一起输出");
                var loop = Each(start, PinKind.IntegerArray, "[-3,0,4]");
                var mod = Link(loop, MathNode(MathModulo, 2, 1, 0, 2), "a", "item");
                var even = Link(mod, MathNode(IntegerEqual, 3, 1, 0, 0), "a");
                var text = Link(even, Tool(SelectText, 4, 2, "True", "偶数", "奇数"), "condition");
                Format(Print(loop, 6, 0, "", Body), 5, 1, "{n} 是{t}", ("n", loop, "item"), ("t", text, "value"));
                break;
            }
            case 10:
            {
                Note(0, Init, "比较 8、12 和 9"); Note(1, Check, "先选前两项的胜者"); Note(3, Check, "胜者再与第三项比较");
                Node Larger(Node a, Node b, int x) {
                    var check = Link(b, Link(a, MathNode(IntegerGreater, x, 1), "a"), "b");
                    var pick = Link(check, MathNode(SelectInteger, x+1, 2), "condition");
                    return Link(b, Link(a, pick, "a"), "b");
                }
                var first = Larger(MathNode(IntegerConstant, 0, 1, 8), MathNode(IntegerConstant, 0, 2, 12), 1);
                Echo(start, Larger(first, MathNode(IntegerConstant, 2, 3, 9), 3), 5, 0);
                break;
            }
            case 11:
            case 12:
            {
                bool max = unit == 12;
                Note(0, Init, max ? "遍历负数列表" : "依次取 1 到 100"); Note(2, Data, max ? "保留较大者" : "旧和加当前索引");
                Note(4, Work, "上路写回，下路完成后读取");
                var state = Variable(max ? "最大值" : "总和", max ? "-2147483648" : "0");
                var loop = max ? Each(start, PinKind.IntegerArray, "[-8,-2,-5]") : Range(start, 100);
                var result = Link(Var(state, 2, 1), MathNode(max ? IntegerMax : IntegerAdd, 3, 1), "a");
                Link(loop, result, "b", max ? "item" : "index");
                Store(state, loop, Body, result, 4, 0);
                if (max)
                {
                    Note(5, Check, "空数组没有最大值");
                    var any = Link(loop, MathNode(IntegerGreater, 4, 3, 0, 0), "a", "count");
                    var branch = Branch(loop, any, 5, 2, End);
                    Echo(branch, Var(state, 5, 1), 6, 1, Yes);
                    Print(branch, 6, 3, "没有数据", No);
                }
                else Echo(loop, Var(state, 4, 2), 5, 2, End);
                break;
            }
            case 13:
            {
                Note(0, Init, "逐一读取分数"); Note(2, Check, "低于 60 才计数"); Note(4, Work, "完成后只汇总一次");
                var count = Variable("不及格人数");
                var loop = Each(start, PinKind.IntegerArray, "[59,60,75,42]");
                var fail = Link(loop, MathNode(IntegerLess, 2, 1, 0, 60), "a", "item");
                Connect(Branch(loop, fail, 3, 0, Body), Var(count, 4, 0, Increment), Yes);
                Format(Print(loop, 6, 2, "", End), 5, 2, "不及格 {n} 人", ("n", Var(count, 4, 2), "value"));
                break;
            }
            case 14:
            {
                Note(0, Init, "1 命中，0 失败"); Note(2, Data, "命中加一，失败归零"); Note(5, Check, "保存后再判断连续数"); Note(8, Work, "首次连续三次就停止");
                var streak = Variable("连续数");
                var loop = Each(start, PinKind.IntegerArray, "[1,1,0,1,1,1,0]");
                var hit = Link(loop, MathNode(IntegerEqual, 2, 1, 0, 1), "a", "item");
                var inc = Link(Var(streak, 2, 2), MathNode(IntegerAdd, 3, 2, 0, 1), "a");
                var next = Link(inc, Link(hit, MathNode(SelectInteger, 4, 1, 1, 0, 0), "condition"), "a");
                var written = Store(streak, loop, Body, next, 5, 0);
                var ok = Link(written, MathNode(IntegerGreaterEqual, 6, 1, 0, 3), "a");
                var index = Link(loop, MathNode(IntegerAdd, 6, 2, 0, 1), "a", "index");
                var log = Print(Branch(written, ok, 7, 0), 9, 0, "", Yes);
                Format(log, 8, 2, "第 {i} 项连续命中三次", ("i", index, "value"));
                Connect(log, Add(LoopBreak, 10, 0));
                break;
            }
            case 15:
            {
                Note(0, Init, "两个 7 只找第一个"); Note(2, Check, "匹配后输出索引"); Note(4, Work, "跳出后仍执行完成口");
                var loop = Each(start, PinKind.IntegerArray, "[2,7,7,9]");
                var hit = Link(loop, MathNode(IntegerEqual, 2, 1, 0, 7), "a", "item");
                var print = Print(Branch(loop, hit, 3, 0, Body), 5, 0, "", Yes);
                Format(print, 4, 1, "命中索引 {i}", ("i", loop, "index"));
                Connect(print, Add(LoopBreak, 6, 0));
                Format(Print(loop, 5, 2, "", End), 4, 2, "共检查 {n} 项", ("n", loop, "count"));
                break;
            }
            case 16:
            {
                Note(0, Init, "逐项读取文本"); Note(2, Check, "检查转换是否成功"); Note(4, Work, "保留零，跳过坏值");
                var loop = Each(start, PinKind.StringArray, """["12","坏值","0","7"]""");
                var parse = Link(loop, Tool(TextToInt, 2, 1), "text", "item");
                var branch = Branch(loop, parse, 3, 0, Body, "valid");
                Echo(branch, parse, 4, 0, Yes);
                Connect(branch, Add(LoopContinue, 4, 1), No);
                Print(loop, 4, 2, "处理完成", End);
                break;
            }
            case 17:
            {
                Note(0, Init, "先判断候选池是否为空"); Note(2, Data, "姓名和索引同一次抽取"); Note(4, Work, "删除后把新名单写回");
                var pool = Variable("候选池", """["小林","小雨","阿泽","小乔"]""", PinKind.StringArray);
                var names = Var(pool, 0, 2);
                var loop = Repeat(start, 3);
                Link(Link(names, Tool(ArrayIsEmpty, 0, 1), "items"), loop, "end_condition");
                var choice = Link(names, Tool(ArrayRandom, 2, 1), "items");
                var log = Echo(loop, choice, 3, 0, Body);
                var remove = Link(choice, Link(names, Tool(ArrayRemoveAt, 4, 1), "items"), "index", "index");
                Store(pool, log, "exec_out", remove, 5, 0);
                break;
            }
            case 18:
            {
                Note(0, Init, "循环六次"); Note(2, Data, "索引对 3 取余"); Note(3, Check, "0 红，1 绿，2 黄");
                var loop = Repeat(start, 6);
                var mod = Link(loop, MathNode(MathModulo, 2, 1, 0, 3), "a", "index");
                var sw = (FlowNodeViewModel)Connect(loop, Add(SwitchInteger, 3, 0), Body);
                sw.AddDynamicPin();
                Link(mod, sw, "selection");
                string[] lights = ["红", "绿", "黄"];
                for (int i = 0; i < lights.Length; i++) Print(sw, 4, i, lights[i], FlowSpec.Path(i));
                break;
            }
            default:
                BuildTasks(unit, asset, start, live, preview);
                break;
        }
        return Layout();
    }
}
