using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;
using Node = AutomationStudioWpf.Graph.NodeBaseViewModel;

namespace AutomationStudioWpf.Help;

internal sealed partial class BlueprintExercises
{
    // Reuse bundled, licensed fixtures. Opening the reference diagram must not
    // materialize images; editable copies use the normal import and hash checks.
    private static NodeFileModel Fixture(bool multiple, bool preview)
    {
        var lesson = Lessons.All.Single(l => l.Number == (multiple ? 21 : 1));
        var graph = preview ? DemoLibrary.Preview(lesson) : DemoLibrary.Fresh(lesson).EventGraphs.Single().Graph;
        return graph.Nodes.Single(n => n.NodeTypeKey == "find_image");
    }

    private FindImageNodeViewModel Find(Node source, string exec, int x, int y, NodeFileModel fixture, bool live, int limit = 1)
    {
        var node = (FindImageNodeViewModel)Add(FindImage, x, y);
        node.ImagePath = fixture.ImagePath!;
        node.SourceMode = live ? ImageSearchSourceMode.RealtimeScreenshot : ImageSearchSourceMode.ManualImage;
        if (!live) node.SourceImagePath = fixture.SourceImagePath!;
        node.SimilarityThresholdPercent = 95;
        node.MaxMatches = limit;
        Connect(source, node, exec);
        return node;
    }

    private Node ClickPoint(Node source, string exec, Node point, string output, int x, int y, bool live)
    {
        if (live)
        {
            var mouse = (MouseClickNodeViewModel)Add(MouseClick, x, y);
            mouse.OperationMode = PressReleaseMode.Click;
            return Link(point, Connect(source, mouse, exec), "position", output);
        }
        var log = Print(source, x+1, y, "", exec);
        Format(log, x, y+1, "模拟点击 {p}", ("p", point, output));
        return log;
    }

    private void BuildTasks(int unit, ContentAssetViewModel asset, Node start, bool live, bool preview)
    {
        const string result = "result";
        switch (unit)
        {
            case 19:
            {
                Note(0, Init, live ? "实操：先切到测试文档" : "模拟三次，不发按键");
                Note(2, Work, "只在相邻两次之间等待");
                var loop = Repeat(start, 3);
                var count = MathNode(IntegerConstant, 0, 2, 3);
                Link(count, loop, "loop_count");
                Node action;
                if (live)
                {
                    var key = (KeyboardNodeViewModel)Add(Keyboard, 2, 0);
                    key.Key = "E";
                    key.OperationMode = PressReleaseMode.Click;
                    action = Connect(loop, key, Body);
                }
                else action = Print(loop, 2, 0, "模拟按键 E", Body);
                var ordinal = Link(loop, MathNode(IntegerAdd, 2, 1, 0, 1), "a", "index");
                var another = Link(count, Link(ordinal, MathNode(IntegerLess, 3, 1), "a"), "b");
                Pause(Branch(action, another, 4, 0), 5, 0, 250, Yes);
                break;
            }
            case 20:
            case 21:
            {
                bool many = unit == 21;
                Note(0, Init, many ? "按顺序取出坐标" : "两轮共用一个坐标");
                Note(2, Work, live ? "实操：先核对位置" : "只输出位置，不移动鼠标");
                var loop = many ? Each(start, PinKind.PointArray, "[[120,80],[240,80],[240,160]]") : Repeat(start, 2);
                var point = many ? loop : MathNode(MakePoint, 1, 1, 320, 240);
                Pause(ClickPoint(loop, Body, point, many ? "item" : "value", 2, 0, live), 4, 0, 100);
                break;
            }
            case 22:
            {
                Note(0, Init, live ? "实操：启动记事本" : "模拟启动，不打开软件");
                Note(2, Check, "启动成功才等窗口"); Note(4, Work, "区分就绪和超时");
                Node begin, ready;
                if (live)
                {
                    var program = (StartProgramNodeViewModel)Add(StartProgram, 1, 0);
                    program.ProgramPath = System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    Connect(start, program);
                    begin = Branch(program, program, 2, 0, pin:result);
                    var wait = (CommonNodeViewModel)Connect(begin, Add(WaitWindow, 3, 0), Yes);
                    Link(program, wait, "process_name", "process_name");
                    ready = Branch(wait, wait, 4, 0, pin:result);
                }
                else
                {
                    begin = Branch(Print(start, 1, 0, "模拟启动记事本"), Tool(BooleanLiteral, 1, 1, "True"), 2, 0);
                    ready = Branch(begin, Tool(BooleanLiteral, 3, 1, "True"), 4, 0, Yes);
                }
                Print(begin, 3, 2, "启动失败", No);
                Outcomes(ready, 5, "窗口已就绪", "窗口等待超时");
                break;
            }
            case 23:
            {
                Note(0, Init, live ? "只查记事本，不发送输入" : "模拟窗口不存在"); Note(2, Check, "存在才进入任务");
                Node branch;
                if (live)
                {
                    var window = (CommonNodeViewModel)Connect(start, Add(WindowExists, 1, 0));
                    window.Text = "notepad";
                    branch = Branch(window, window, 2, 0, pin:result);
                }
                else branch = Branch(start, Tool(BooleanLiteral, 1, 1, "False"), 2, 0);
                Outcomes(branch, 3, "执行任务", "跳过：窗口不存在");
                break;
            }
            case 24:
            case 27:
            {
                bool multiple = unit == 27;
                Note(0, Init, live ? "实操：须重选屏幕模板" : "使用内置图片");
                var image = Find(start, "exec_out", 1, 0, Fixture(multiple, preview), live, multiple ? 3 : 1);
                Note(2, Check, multiple ? "按坐标集逐个处理" : "命中后才有中心点");
                Note(3, Work, live ? "实操：点击前复核位置" : "只打印，不点击");
                if (multiple)
                {
                    var loop = Each(image, PinKind.PointArray, "[]", 2);
                    Link(image, loop, "items", "matches");
                    ClickPoint(loop, Body, loop, "item", 3, 0, live);
                    Format(Print(loop, 4, 2, "", End), 3, 2, "处理 {n} 个", ("n", loop, "count"));
                }
                else
                {
                    var branch = Branch(image, image, 2, 0, pin:result);
                    ClickPoint(branch, Yes, image, "center", 3, 0, live);
                    Print(branch, 3, 2, "未命中，不点击", No);
                }
                break;
            }
            case 25 when live:
            {
                Note(0, Init, "实操：更换加载图标"); Note(2, Check, "最多等 5 秒");
                var wait = (CommonNodeViewModel)Connect(start, Add(WaitImageDisappear, 1, 0));
                wait.Text = Fixture(false, preview).ImagePath!;
                Outcomes(Branch(wait, wait, 2, 0, pin:result), 3, "加载完成", "等待超时");
                break;
            }
            case 25:
            case 26:
                BuildRetry(start, unit == 25, live, preview);
                break;
            case 28:
            {
                Note(0, Init, "采样两次"); Note(2, Data, "时间和序号组成文件名");
                Note(4, Work, live ? "实操：保存到截图目录" : "只看文件名，不截屏");
                var loop = Repeat(start, 2);
                var time = Tool(Now, 2, 1);
                var format = Tool(FormatText, 3, 1);
                format.ChangePattern("巡检_{t:yyyyMMdd_HHmmss}_{n:D2}.png");
                Link(time, format, TextPattern.Pin("t"));
                Link(loop, format, TextPattern.Pin("n"), "index");
                Node sample;
                if (live)
                {
                    var save = (CommonNodeViewModel)Add(SaveScreenshot, 4, 0);
                    save.Text2 = "Manual";
                    sample = Link(format, Connect(loop, save, Body), "path");
                }
                else sample = Echo(loop, format, 4, 0, Body);
                Pause(sample, 5, 0, 250);
                break;
            }
            case 29:
            {
                Note(0, Init, "按列表顺序调度"); Note(2, Check, "任务名决定执行出口");
                Note(4, Work, "已知任务才计数");
                var count = Variable("已完成");
                var loop = Each(start, PinKind.StringArray, """["读取","未知","汇总"]""");
                var sw = (FlowNodeViewModel)Connect(loop, Add(SwitchString, 2, 0), Body);
                string[] tasks = ["读取", "汇总"];
                Link(loop, sw, "selection", "item");
                for (int i = 0; i < tasks.Length; i++)
                {
                    sw.SetDefault(FlowSpec.Case(i), tasks[i]);
                    Connect(Print(sw, 3, i, tasks[i], FlowSpec.Path(i)), Var(count, 4, i, Increment));
                }
                Print(sw, 3, 2, "跳过未知", "exec_default");
                Format(Print(loop, 5, 3, "", End), 4, 3, "完成 {n} 项", ("n", Var(count, 3, 3), "value"));
                break;
            }
            case 30:
            {
                Note(0, Init, "最多试两轮"); Note(2, Check, "优先查左侧区域"); Note(4, Work, "主目标失败才查备用");
                Note(6, Error, "都未命中时限次重试");
                var img = Fixture(true, preview);
                var loop = Repeat(start, 2);
                var limit = MathNode(IntegerConstant, 0, 4, 2);
                Link(limit, loop, "loop_count");
                var primary = Find(loop, Body, 2, 0, img, false);
                primary.UseRegion = true;
                primary.RegionWidth = 160; primary.RegionHeight = 155;
                var first = Branch(primary, primary, 3, 0, pin:result);
                var backup = Find(first, No, 4, 2, img, false);
                backup.UseRegion = true; backup.RegionX = 170;
                backup.RegionWidth = 160; backup.RegionHeight = 220;
                var second = Branch(backup, backup, 5, 2, pin:result);
                var chosen = Print(first, 5, 0, "", Yes);
                Format(chosen, 4, 1, "主目标 {p}", ("p", primary, "center"));
                Connect(chosen, Add(LoopBreak, 6, 0));
                var alternate = Print(second, 7, 2, "", Yes);
                Format(alternate, 6, 1, "备用目标 {p}", ("p", backup, "center"));
                Connect(alternate, Add(LoopBreak, 8, 2));
                var ordinal = Link(loop, MathNode(IntegerAdd, 4, 4, 0, 1), "a", "index");
                var more = Link(limit, Link(ordinal, MathNode(IntegerLess, 5, 4), "a"), "b");
                var check = Branch(second, more, 6, 3, No);
                Pause(check, 7, 3, 200, Yes);
                Print(check, 7, 4, "查找超时", No);
                break;
            }
            case 31:
            {
                Note(0, Init, "两条线程独立检查"); Note(2, Data, "取各自 SET 的值出口"); Note(4, Check, "完成后读取两份输出");
                Note(6, Work, "两项都正常才继续");
                var a = Variable("耗时正常", "False", PinKind.Boolean);
                var b = Variable("返回有效", "False", PinKind.Boolean);
                var fork = Connect(start, Add(MultiThread, 1, 1));
                var fast = Store(a, fork, "exec_thread_1", MathNode(IntegerLessEqual, 2, 0, 650, 500), 3, 0);
                var valid = Store(b, fork, "exec_thread_2", Tool(BooleanLiteral, 2, 1, "True"), 3, 1);
                // Worker variables are private snapshots. Only action outputs cross the join.
                var both = Link(fast, Add(BooleanAnd, 4, 1), "left");
                Link(valid, both, "right");
                var decision = Branch(fork, both, 6, 2, End, result);
                Print(decision, 7, 1, "继续任务", Yes);
                Print(decision, 7, 2, "暂停后续任务", No);
                Print(fork, 5, 3, "线程执行失败", "exec_failed");
                Note(5, Error, "线程失败单独报告");
                break;
            }
            case 32:
                BuildInspection(asset, start, live);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(unit));
        }
    }

    private void BuildRetry(Node start, bool disappearing, bool live, bool preview)
    {
        Note(0, Init, live ? "实操：每轮重新找图" : "每轮取一项模拟状态");
        Note(3, Check, disappearing ? "状态为 0 才消失" : "命中才跳出");
        Note(5, Work, "命中后不再等待"); Note(8, Error, "用尽次数只报一次");
        Node loop, flag, from, count;
        string condition, exec;
        if (live)
        {
            loop = Repeat(start, 3);
            count = MathNode(IntegerConstant, 0, 2, 3);
            Link(count, loop, "loop_count");
            from = flag = Find(loop, Body, 2, 0, Fixture(false, preview), true);
            condition = "result"; exec = "exec_out";
        }
        else
        {
            var samples = Tool(ArrayLiteral, 0, 1);
            samples.ChangeArrayType(PinKind.IntegerArray);
            samples.SetDefault("items", disappearing ? "[1,1,0]" : "[0,0,1]");
            loop = from = Each(start, PinKind.IntegerArray, "[]");
            Link(samples, loop, "items");
            count = Link(samples, Tool(ArrayLength, 1, 2), "items");
            flag = Link(loop, MathNode(IntegerEqual, 2, 1, 0, disappearing ? 0 : 1), "a", "item");
            condition = "value"; exec = Body;
        }
        var decision = Branch(from, flag, 3, 0, exec, condition);
        var attempt = Link(loop, MathNode(IntegerAdd, 3, 1, 0, 1), "a", "index");
        var log = Print(decision, 6, 0, "", Yes);
        Format(log, 5, 1, disappearing ? "第 {n} 次：加载完成" : "第 {n} 次命中", ("n", attempt, "value"));
        Connect(log, Add(LoopBreak, 7, 0));
        var more = Link(count, Link(attempt, MathNode(IntegerLess, 4, 2), "a"), "b");
        var retry = Branch(decision, more, 5, 2, No);
        Pause(Print(retry, 6, 2, disappearing ? "加载中" : "重试", Yes), 7, 2, 200);
        Print(retry, 8, 3, disappearing ? "等待超时" : "未命中", No);
    }

    private void BuildInspection(ContentAssetViewModel asset, Node start, bool live)
    {
        var fn = GraphStructureNormalizer.CreateFunctionGraph(live ? "检查窗口" : "检查耗时");
        asset.Functions.Add(fn);
        var body = new BlueprintExercises();
        var entry = new FunctionEntryNodeViewModel("entry") { X = 0, Y = 0 };
        var ret = new FunctionReturnNodeViewModel("return") { X = 2, Y = 0 };
        entry.Parameters.Add(new() { Id = "sample", Name = live ? "进程名" : "耗时",
            Type = live ? GraphParameterType.String : GraphParameterType.Integer, DefaultValue = live ? "notepad" : "0" });
        entry.Parameters.Add(new() { Id = "limit", Name = "阈值", Type = GraphParameterType.Integer, DefaultValue = "500" });
        ret.Parameters.Add(new() { Id = "slow", Name = "超限", Type = GraphParameterType.Boolean, DefaultValue = "False" });
        entry.SyncPins(); ret.SyncPins();
        body._graph.AddNode(entry); body._graph.AddNode(ret);
        if (live)
        {
            var wait = body.Connect(entry, body.Add(WaitWindow, 1, 0));
            body.Link(entry, wait, "process_name", "sample");
            var bounded = body.Link(entry, body.MathNode(IntegerClamp, 0, 1, 0, 1, 10000), "input", "limit");
            body.Link(bounded, wait, WaitInputs.Timeout);
            body.Connect(wait, ret);
            var missing = body.Link(wait, body.Add(BooleanNot, 1, 1), "value", "result");
            body.Link(missing, ret, "slow", "result");
            body.Note(0, Init, "每项最多等 10 秒"); body.Note(1, Check, "窗口未出现才返回真");
        }
        else
        {
            var test = body.MathNode(IntegerGreater, 1, 1);
            body.Connect(entry, ret);
            body.Link(entry, test, "a", "sample"); body.Link(entry, test, "b", "limit");
            body.Link(test, ret, "slow");
            body.Note(0, Init, "传入耗时和阈值"); body.Note(1, Check, "仅大于才返回真");
        }
        fn.Graph = body.Layout(fn.Name, GraphAssetKind.Function);

        Note(0, Init, live ? "逐个检查进程窗口" : "遍历三个耗时样本"); Note(2, Check, "双击进入函数看判断"); Note(4, Data, "只给异常计数"); Note(5, Work, "完成后打印总数与异常数");
        var limit = Variable("阈值", "500");
        var count = Variable("超限数");
        var loop = live ? Each(start, PinKind.StringArray, """["notepad","explorer","msedge"]""") :
            Each(start, PinKind.IntegerArray, "[120,650,500]");
        var call = _factory.CreateFunctionCallNode(fn.Id, fn.Name, entry.Parameters, ret.Parameters, 2, 0);
        _graph.AddNode(call);
        Connect(loop, call, Body);
        Link(loop, call, "sample", "item");
        Link(Var(limit, 1, 1), call, "limit");
        var branch = Branch(call, call, 3, 0, pin:"slow");
        var increment = Connect(branch, Var(count, 4, 0, Increment), Yes);
        if (live)
        {
            Format(Print(increment, 6, 0), 5, 0, "未就绪：{name}", ("name", loop, "item"));
            Format(Print(branch, 6, 1, "", No), 5, 1, "已就绪：{name}", ("name", loop, "item"));
        }
        Format(Print(loop, 6, 2, "", End), 5, 2, "巡检 {all} 项，超限 {bad} 项",
            ("all", loop, "count"), ("bad", Var(count, 4, 2), "value"));
    }
}
