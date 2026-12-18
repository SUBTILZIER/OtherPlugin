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
        NodeKind.MouseClick => "在指定位置按下、抬起或单击鼠标。连接找图中心点后，未命中时跳过操作，不使用手填位置。",
        NodeKind.Delay => "等待指定毫秒数，再执行下一步。时长可接整数或浮点；输出为本次实际采用的整数毫秒数。",
        NodeKind.MouseMove => "将鼠标移动到目标坐标，输出移动后的位置。坐标可以来自拾取或上游连线。",
        NodeKind.Keyboard => "从列表选择一个按键，或点「录入」后按键。连续输入用「点击」，需要同时按多个键时用「组合键」。",
        NodeKind.ScrollWheel => "执行鼠标中键或滚轮动作。滚动时可调整方向、速度、间隔和持续时间。",
        NodeKind.Reroute => "仅调整连线路径，不改变传递的数据或执行次序。拖动以整理交叉的连线。",
        NodeKind.If => "条件为真走 True，为假走 False。条件已接线但本次没有值时会报错停止，不使用旧手填值。",
        NodeKind.WhileLoop => "每轮先检查退出条件，为假时执行循环体，为真时退出并走「完成」。有限模式到达上限后停止并提示。",
        NodeKind.ForLoop => "按指定次数循环，索引从 0 开始。每轮开始前检查结束条件；循环结束后走「完成」。",
        NodeKind.ForRange => "从开始索引按步长递增或递减，包含能到达的结束索引。方向不符执行 0 次。结束条件为真时跳出。",
        NodeKind.ForEachLoop => "按索引逐项读取数组。每轮从「循环体」输出当前元素和索引；全部结束只走一次「完成」。空数组直接完成。",
        NodeKind.LoopBreak or NodeKind.LoopContinue => IterationCatalog.Description(kind),
        NodeKind.ToDo => "跳转到指定名称和编号的节点。可设置执行目标后是否返回原来的执行链。",
        NodeKind.StartProgram => "按程序路径启动应用，可设置失败后的处理方式。通过结果判断是否启动成功。",
        NodeKind.PrintLog => "向日志输出一条消息，保留换行。可以连接文字、数值或坐标；复杂排版可接「格式化文本」。",
        NodeKind.SelectWindow => "按手动信息、自动识别或程序路径选择目标窗口。可把匹配到的进程名传给其他窗口节点。",
        NodeKind.GetMousePosition => "读取执行时鼠标所在的屏幕坐标。将位置连接到坐标变量，可以在后面恢复位置。",
        NodeKind.KeyChord => "按组合键同时触发多个键，适用于带 Ctrl、Shift 或 Alt 的快捷键。",
        NodeKind.WaitImage => "按间隔重复找图，直到目标出现或超时。输出结果、中心点和实际耗时。",
        NodeKind.WaitImageDisappear => "持续检查目标图是否还存在，直到目标消失或超时。可用来等待加载提示结束。",
        NodeKind.Compare => "比较左右两个输入，返回布尔值。将结果接到分支或循环的结束条件。",
        NodeKind.BooleanAnd => "所有输入都为真时结果才为真。用 + 增加条件。",
        NodeKind.BooleanOr => "任一输入为真时结果就为真。用 + 增加条件。",
        NodeKind.BooleanNot => "反转条件：真变假，假变真。",
        NodeKind.StringConcat => "按引脚顺序拼接多段文字，不自动添加分隔符。需要换行或插入参数时，可右键节点转为格式化文本。",
        NodeKind.WaitWindow => "按时间间隔检查窗口，等到目标出现或达到超时。超时设为 0 表示不限时。",
        NodeKind.CloseWindow => "向匹配的窗口发送关闭请求。请确认目标窗口及其中未保存的内容。",
        NodeKind.WindowExists => "检查是否存在指定窗口，返回真或假。可接「分支」决定下一步。",
        NodeKind.GetForegroundWindow => "获取当前前台窗口的标题和进程名，可用于判断用户正在使用哪个窗口。",
        NodeKind.Comment => "给画布添加说明区域。拖动标题移动整组，拖动边缘或角点调整大小。",
        NodeKind.SaveScreenshot => "将屏幕画面保存到指定或自动生成的路径，输出图片路径供后续找图或记录。",
        NodeKind.ShowMessage => "显示一条弹窗消息。只想写入运行日志、不需要用户确认时，请用「打印日志」。",
        NodeKind.FunctionEntry => "函数的入口。在右侧添加输入参数，调用方传入的值会从这些引脚输出。",
        NodeKind.FunctionReturn => "结束当前函数，将连接到返回参数的值交给调用节点。参数按名称和类型对应。",
        NodeKind.FunctionCall => "执行指定函数，传入参数并读取返回结果。双击可打开对应的函数图表。",
        NodeKind.CustomEvent => "定义一个可从其他位置触发的事件。设置事件名称和参数，再使用「调用自定义事件」触发。",
        NodeKind.CustomEventCall => "触发指定的自定义事件，把输入值交给事件入口。事件执行结束后继续当前流程。",
        NodeKind.MultiThread => "同时运行已连线的分支，汇合后按结果继续。每条分支使用独立的变量快照。",
        NodeKind.GetVariable => "读取变量在当前步骤的值，不修改它。尚未赋值时使用初始值。局部变量仅在当前图表调用中有效。",
        NodeKind.SetVariable => "执行到这里时，把输入写入变量并输出新值。仅连接数据线不会执行写入，还要接执行线。",
        NodeKind.MathLerp => "按系数 Alpha 在 A 与 B 之间做线性插值。0 返回 A，1 返回 B，超出 0～1 将沿同一方向延伸。",
        NodeKind.MathAdd => "返回两个输入的和，结果为浮点数。需要整数输出时可用「整数相加」。",
        NodeKind.MathSubtract => "从 A 中减去 B，输出带正负号的浮点差值。",
        NodeKind.MathMultiply => "将 A 与 B 相乘，可用来按比例放大或缩小数值。",
        NodeKind.MathDivide => "返回 A 除以 B 的浮点结果。除数不能为 0；希望返回 0 时用「安全除法」。",
        NodeKind.FormatText => "在模板中输入 {名称}，节点会生成同名数据引脚。把要显示的值连上去，再将输出接到「打印日志」。",
        _ => NumericCatalog.Find(kind)?.Hint ?? ValueToolCatalog.Find(kind)?.Hint ?? ""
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
        NodeKind.ForLoop => "次数 3 → 索引 0、1、2。要指定起止值，可右键节点转为范围循环。",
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
