using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Interaction;

/// <summary>One source of help for the canvas, property pane and node menu.
/// Read metadata only. Hovering must never evaluate a pin or record a step.</summary>
internal sealed record NodeGuide(string Title, string Category, string Purpose, string Example,
    string Inputs, string Outputs, string Note, string Recent)
{
    public static string Explain(NodeKind kind) => kind switch
    {
        NodeKind.Start => "主事件图的运行入口。将右侧三角引脚连到第一个动作，每次试跑从这里开始。",
        NodeKind.FindImage => "在屏幕或指定图片中查找目标图。结果表示是否命中；中心点为首个命中位置。将「目标数量」设为多个时可输出坐标集。",
        NodeKind.MouseClick => "连点每次都会重新定位。找图未命中不使用手填坐标；若已按住鼠标而抬起位置缺失，会在当前位置抬起并停止拖动。",
        NodeKind.Delay => "等待指定毫秒数，再执行下一步。时长可接整数或浮点；输出为本次实际采用的整数毫秒数。",
        NodeKind.MouseMove => "将鼠标移动到目标坐标，输出移动后的位置。坐标可以来自拾取或上游连线。",
        NodeKind.Keyboard => "从列表选择或录入按键。连续输入用「点击」，同时按多个键用「组合键」。次数为 0 会一直触发，绑定启动键时请设置终止键或时限。",
        NodeKind.ScrollWheel => "执行鼠标中键或滚轮动作。滚动时可调整方向、速度、间隔和持续时间。",
        NodeKind.Reroute => "仅调整连线路径，不改变传递的数据或执行次序。拖动以整理交叉的连线。",
        NodeKind.If => "条件为真走 True，为假走 False。条件已接线但本次没有值时会报错停止，不使用旧手填值。",
        NodeKind.WhileLoop => "每轮先检查退出条件，为假时执行循环体，为真时退出并走「完成」。有限模式到达上限后停止并提示。",
        NodeKind.ForLoop => "每轮先检查结束条件。为真时跳过该轮并结束整个循环。完成后读「条件退出」：满足条件为 True，次数用尽或主动跳出为 False。",
        NodeKind.ForRange => "从开始索引按步长递增或递减，包含能到达的结束索引。方向不符执行 0 次。结束条件为真时跳出。",
        NodeKind.ForEachLoop => "按索引逐项读取数组。每轮从「循环体」输出当前元素和索引；全部结束只走一次「完成」。空数组直接完成。",
        NodeKind.LoopBreak or NodeKind.LoopContinue => IterationCatalog.Description(kind),
        NodeKind.ToDo => "按名称和编号跳转，可设置执行后返回。文本常量及转接点可在编译时核对，动态目标在运行时确认。跨次保留的值请存入变量。",
        NodeKind.StartProgram => "按程序路径启动应用，可设置失败后的处理方式。通过结果判断是否启动成功。",
        NodeKind.PrintLog => "向日志输出一条消息，保留换行。可以连接文字、数值或坐标；复杂排版可接「格式化文本」。",
        NodeKind.SelectWindow => "按手动信息、自动识别或程序路径选择目标窗口。可把匹配到的进程名传给其他窗口节点。",
        NodeKind.GetMousePosition => "读取执行时鼠标所在的屏幕坐标。将位置连接到坐标变量，可以在后面恢复位置。",
        NodeKind.KeyChord => "组合键逐键按下、反向释放。点击会借用已按住的修饰键，普通键仍触发一次。只抬起本次新按下的键。",
        NodeKind.WaitImage => "按间隔重复找图，直到目标出现或超时。输出结果、中心点和实际耗时。",
        NodeKind.WaitImageDisappear => "持续检查目标图是否还存在，直到目标消失或超时。可用来等待加载提示结束。",
        NodeKind.Compare => "兼容旧图的通用比较。数字文本按数值比较，其他文本忽略大小写。新图可直接搜索 >、<=、== 或「字符串相等」，明确指定类型。",
        NodeKind.BooleanAnd => "所有输入都为真时结果才为真。用 + 增加条件。",
        NodeKind.BooleanOr => "任一输入为真时结果就为真。用 + 增加条件。",
        NodeKind.BooleanNot => "反转条件：真变假，假变真。",
        NodeKind.StringConcat => "按引脚顺序拼接多段文字，不自动添加分隔符。需要换行或插入参数时，可右键节点转为格式化文本。",
        NodeKind.WaitWindow => "按间隔检查窗口，超时设为 0 表示不限时。等待期间其他分支仍可启动程序或操作鼠标、键盘。",
        NodeKind.CloseWindow => "向匹配的窗口发送关闭请求。请确认目标窗口及其中未保存的内容。",
        NodeKind.WindowExists => "检查是否存在指定窗口，返回真或假。可接「分支」决定下一步。",
        NodeKind.GetForegroundWindow => "获取当前前台窗口的标题和进程名，可用于判断用户正在使用哪个窗口。",
        NodeKind.Comment => "给画布添加说明区域。拖动标题移动整组，拖动边缘或角点调整大小。",
        NodeKind.SaveScreenshot => "将屏幕画面保存到指定或自动生成的路径，输出图片路径供后续找图或记录。",
        NodeKind.ShowMessage => "显示一条弹窗消息。只想写入运行日志、不需要用户确认时，请用「打印日志」。",
        NodeKind.FunctionEntry => "函数的入口。在右侧添加输入参数，调用方传入的值会从这些引脚输出。",
        NodeKind.FunctionReturn => "结束当前函数并交回结果。有返回值时请让各路径都走到返回节点。多线程必须先汇合，从「全部完成」或「执行失败」后返回。",
        NodeKind.FunctionCall => "执行指定函数，传入参数并读取返回结果。双击可打开对应的函数图表。",
        NodeKind.CustomEvent => "定义一个可从其他位置触发的事件。设置事件名称和参数，再使用「调用自定义事件」触发。",
        NodeKind.CustomEventCall => "触发指定的自定义事件，把输入值交给事件入口。事件执行结束后继续当前流程。",
        NodeKind.MultiThread => "各路使用独立变量快照。分支结束时检查输出冲突，冲突会取消其余分支，但已发生的动作不会撤销。依赖成功的点击请接在「全部完成」之后。",
        NodeKind.GetVariable => "读取变量在当前步骤的值，不修改它。尚未赋值时使用初始值。局部变量仅在当前图表调用中有效。",
        NodeKind.SetVariable => "执行到这里时，把输入写入变量并输出新值。仅连接数据线不会执行写入，还要接执行线。",
        NodeKind.MathLerp => "按系数 Alpha 在 A 与 B 之间做线性插值。0 返回 A，1 返回 B，超出 0～1 将沿同一方向延伸。",
        NodeKind.MathAdd => "返回两个输入的和，结果为浮点数。需要整数输出时可用「整数相加」。",
        NodeKind.MathSubtract => "从 A 中减去 B，输出带正负号的浮点差值。",
        NodeKind.MathMultiply => "将 A 与 B 相乘，可用来按比例放大或缩小数值。",
        NodeKind.MathDivide => "返回 A 除以 B 的浮点结果。除数不能为 0；希望返回 0 时用「安全除法」。",
        NodeKind.FormatText => "在模板中输入 {名称}，节点会生成同名数据引脚。把要显示的值连上去，再将输出接到「打印日志」。",
        NodeKind.Increment => "读取整数或浮点变量，加 1 后写回并输出新值。也可从左侧变量菜单直接创建。",
        NodeKind.Decrement => "读取整数或浮点变量，减 1 后写回并输出新值。也可从左侧变量菜单直接创建。",
        _ => NumericCatalog.Find(kind)?.Hint ?? ValueToolCatalog.Find(kind)?.Hint ?? FlowCatalog.Find(kind)?.Hint ?? ""
    };

    internal static string Sample(NodeKind kind) => kind switch
    {
        NodeKind.MathLerp => "A = 100，B = 300，Alpha = 0.25 → 150",
        NodeKind.FormatText => "坐标 {点:X}, {点:Y} → 坐标 76, 87",
        NodeKind.FindImage => "结果 → 分支；中心点 → 位置；坐标集 → 遍历数组。",
        NodeKind.WaitImage or NodeKind.WaitImageDisappear => "超时 5000、间隔 200：最多等 5 秒，每 0.2 秒检查一次。",
        NodeKind.Delay => "1000 ms = 1 秒；接随机整数可每次改变等待时长。",
        NodeKind.ForRange => "1 到 5，步长 2 → 1、3、5；5 到 1，步长 −2 → 5、3、1。",
        NodeKind.ForEachLoop => "[10, 20] → 索引 0 取 10，索引 1 取 20。",
        NodeKind.ForLoop => "同一个随机数接比较和打印，第二次检查为真时，循环体只执行一次。详见「随机数大于 5 就退出」。",
        NodeKind.WhileLoop => "用「比较」读取变量作为结束条件。循环体内产生的临时结果不跨轮保留。",
        NodeKind.LoopBreak => "找到目标后走「跳出循环」，无需继续检查剩余元素。",
        NodeKind.LoopContinue => "某项为空时跳过它，下一项仍会执行。",
        NodeKind.ArrayLastIndex => "[3, 8, 9] → 2。空数组 → −1。",
        NodeKind.ArrayGet or NodeKind.ArrayGetText => "[10, 20, 30]，索引 1 → 20。",
        NodeKind.ArrayAdd => "[10, 20] 加入 30 → [10, 20, 30]，索引 2。",
        NodeKind.ArraySet => "[10, 20]，索引 1 改成 30 → [10, 30]。",
        NodeKind.ArrayInsert => "[10, 30]，在索引 1 插入 20 → [10, 20, 30]。",
        NodeKind.ArrayRemoveAt => "[10, 20, 30]，移除索引 1 → [10, 30]。",
        NodeKind.ArraySlice => "[1, 2, 3, 4]，从索引 1 取 2 项 → [2, 3]。",
        NodeKind.ArrayRandom or NodeKind.ArrayRandomText => "同时把元素和索引接到同一次打印，二者对应同一次抽取。",
        NodeKind.RandomFloat => "0.1 到 0.5 秒 → 秒转毫秒 → 延迟。",
        NodeKind.RandomInteger => "200 到 800 → 延迟。两端的整数都可能取到。",
        NodeKind.SecondsToMs => "0.25 秒 → 250 毫秒。",
        NodeKind.MathRound => "2.5 → 3，−2.5 → −3。",
        NodeKind.MathTruncate => "3.75 → 3，−3.75 → −3。",
        NodeKind.TextSplit => "文本 A,B,C 按逗号拆分后，可直接逐项遍历。",
        NodeKind.TextBetween => "从“编号[18]”中提取 [ 与 ] 之间的文本 → 18。",
        NodeKind.BooleanAnd => "已找到图片 且 窗口存在 → 执行下一步。",
        NodeKind.If => "找图结果为 True 时处理坐标，False 时记录未找到。",
        NodeKind.PrintLog => "输入「成功」时，日志只显示一次「成功」。",
        NodeKind.KeyChord => "Ctrl + S：保存。",
        NodeKind.SetVariable => "读取总分 → 整数相加 → 设置总分，可在遍历时逐项累加。",
        NodeKind.IntegerGreater => "延迟 · 毫秒接 A，B 填 500。结果接分支，只有 501 及以上的整数走 True。",
        NodeKind.TextEqual => "“001” 不等于 “1”；“ABC” 不等于 “abc”。",
        NodeKind.TextEqualIgnoreCase => "“ABC” 和 “abc” 返回 True；“001” 和 “1” 返回 False。",
        NodeKind.IntegerToFloat => "497 → 497.0。浮点返回值与整数有不同的引脚颜色。",
        NodeKind.FloatToText => "497，小数位为 −1 时显示 497.0；为 2 时输出 497.00。",
        NodeKind.TextToInt or NodeKind.TextToFloat or NodeKind.TextToColor or NodeKind.TextToPoint or NodeKind.TextToBoolean or NodeKind.TextToDate =>
            "将「成功」接分支判断，True 时取转换结果。也可连接「选择」的条件，失败时取备用值。",
        NodeKind.WaitUntil => "「文件是否存在」→ 判断条件。超时 5000 ms，间隔 50 ms。",
        NodeKind.Sequence => "步骤 1 写入变量 → 步骤 2 读取变量 → 全部完成。",
        NodeKind.SwitchInteger => "输入索引 0、1 和 2，设置匹配值 0、1，则 2 走默认。",
        NodeKind.SwitchString => "输入“完成”走相应分支。没有匹配的文本时走默认。",
        NodeKind.Increment or NodeKind.Decrement => "循环体 → 变量自增 / 自减 → 打印新值。",
        NodeKind.Gate => "步骤 1 接「打开」，步骤 2 接「进入」，从「通过」执行下一步。",
        NodeKind.FlipFlop => "四次触发：A、B、A、B。",
        NodeKind.MultiGate => "3 个出口、循环开启：0、1、2、0。关闭循环时第四次不再放行。",
        NodeKind.DoN => "N 为 2，连续触发 3 次只通过头两次；重置后又可通过 2 次。",
        NodeKind.DoOnce => "循环 5 次，只在第一轮打印。下次运行重新开始。",
        _ => ""
    };

    internal static NodeGuide Describe(NodeBaseViewModel node)
    {
        var meta = NodePresentationCatalog.Get(node.NodeKind);
        string title = node.Title == meta.DisplayName ? node.Title : $"{node.Title} · {meta.DisplayName}";
        if (node is VariableNodeViewModel variable)
            title = $"{title} · {variable.VariableLabel}（{variable.Binding.ScopeLabel} · {VariableBinding.TypeLabel(variable.Binding.Type)}）";
        string Include(IEnumerable<PinViewModel> pins)
        {
            var labels = pins.Where(p => p.IsShownOnCard && (!p.IsExecution || !string.IsNullOrWhiteSpace(p.Label)))
                .Select(p =>
                {
                    string type = VariableBinding.TypeLabel(ArrayKinds.Hint(p));
                    return p.IsExecution || type == p.Label || type == "浮点数" && p.Label == "浮点"
                        ? p.Label : $"{p.Label} ({type})";
                })
                .ToArray();
            return string.Join("，", labels.Take(5)) + (labels.Length > 5 ? $" 等 {labels.Length} 项" : "");
        }
        string recent = node.ExecutionHint ?? "";
        string action = node.Disabled ? "已禁用 · 运行时跳过，断点不会触发。" :
            node.Breakpoint ? "已设置断点 · 手动试跑到这里时暂停。" :
            NodeTraits.IsPure(node.NodeKind) ? "纯数据节点 · 下游读取时求值，无需执行线。" : "动作节点 · 通过三角引脚连接执行顺序。";
        return new(title, meta.Category.Replace("/", " / "), Explain(node.NodeKind), Sample(node.NodeKind),
            Include(node.InputPins), Include(node.OutputPins), action,
            recent.Length > 200 ? recent[..200] + "…" : recent);
    }
}
