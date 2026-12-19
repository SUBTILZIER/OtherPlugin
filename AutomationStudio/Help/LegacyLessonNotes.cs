using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudioWpf.Help;

/// <summary>Teaching overlays for the original exercises. Apply only to a newly
/// materialized preview or editable copy, never to the 1.6 migration reference.</summary>
internal static class LegacyLessonNotes
{
    // Theme presets in GraphFrames. Every distinction is also made in the text.
    private const int Data = 0, Work = 1, Setup = 2, Check = 3, Error = 4;

    // Start a column at the leftmost occurrence of the given kind, independent
    // of node IDs, serialization order and the position of reroute points.
    private sealed record Column(int Tone, string Text, NodeKind? From = null);

    internal static void Apply(int number, GraphFileModel graph)
    {
        if (number >= Course.FirstId) return;
        if (number == 18)
        {
            // This lesson teaches nested and empty frames. Keep their exact geometry.
            graph.Frames = graph.Frames!.Select(frame => frame.Text switch
            {
                "任务流程" => frame with { Text = "1 · 外框：拖动标题，整组节点和内框一起移动", Tone = Work },
                "等待与条件检查" => frame with { Text = "2 · 内框：等待 800 毫秒后检查条件", Tone = Check },
                "后续处理" => frame with { Text = "3 · 空框：按住 Alt 拖标题，让框套住日志节点", Tone = Data },
                _ => frame
            }).ToList();
            return;
        }

        var notes = Columns(number, graph.AssetKind);
        var nodes = graph.Nodes.Select(n => NodeSerializer.FromFileModel(n)!).ToArray();
        // Replace the old auto-sized annotations (03–06) only on the teaching
        // copy. Otherwise the two generations of titles would overlap.
        foreach (var node in graph.Nodes) node.Annotation = null;
        var top = GraphFrames.Enclose(nodes, []).Top;
        var frames = new List<GraphCommentFrame>(notes.Length);
        double left = double.NegativeInfinity;
        for (int i = 0; i < notes.Length; i++)
        {
            double right = i + 1 == notes.Length ? double.PositiveInfinity :
                nodes.Where(n => n.NodeKind == notes[i + 1].From).Min(n => n.X);
            var area = GraphFrames.Enclose(nodes.Where(n => n.X >= left && n.X < right), []);
            // The closest two columns are 40 units apart. Keep a 12-unit
            // gutter instead of letting the normal 22-unit margins overlap.
            area.Inflate(-8, 0);
            // One clear reading line above every wire, with room for runtime badges.
            area.Height = area.Bottom - top;
            area.Y = top;
            frames.Add(GraphFrames.New(area, notes[i].Tone, $"{i + 1} · {notes[i].Text}"));
            left = right;
        }
        graph.Frames = frames;
    }

    private static Column[] Columns(int number, GraphAssetKind kind) => number switch
    {
        0 => [new(Data, "把 0～1 映射到 50～250，单位是毫秒"),
              new(Work, "延迟后打印实际采用的毫秒数", Delay)],
        1 => [new(Setup, "在内置源图中找模板，不读取屏幕"),
              new(Check, "命中才打印中心点；未命中则提示检查模板", If)],
        2 => [new(Setup, "随机取 200～800 毫秒"),
              new(Work, "沿白线先等待，再打印这一次的时长", Delay)],
        3 => [new(Data, "改成 0 或 100 试试"),
              new(Check, "每次只走一条线：上方命中，下方未命中", If)],
        4 => [new(Data, "每轮重抽一次，可能取到相同的 50 的倍数"),
              new(Work, "日志接在循环体内，所以会打印四次", Delay)],
        5 => [new(Setup, "把随机数写入「本次时长」，只抽一次"),
              new(Work, "延迟用写入值，日志再从变量读出同一个数", Delay)],
        6 => [new(Data, "索引从 0 增到 4，等待时间从 120 递减到 40 毫秒"),
              new(Work, "每次比上一次少等 20 毫秒", Delay)],
        7 => [new(Setup, "准备文字和坐标两个值"),
              new(Data, "用 {x} 和 {y} 占位，回车换行", FormatText),
              new(Work, "一条日志分两行显示", PrintLog)],
        8 => [new(Data, "秒数乘 1000，换成毫秒"),
              new(Work, "按毫秒等待", Delay),
              new(Data, "同一时长显示两次：先看分秒，再核对毫秒数", DurationText)],
        9 => [new(Setup, "这里只用路径文本"),
              new(Data, "取文件名、后缀和当前时间", FileName),
              new(Work, "把时间插在文件名和后缀之间，不创建文件", FormatText)],
        10 => [new(Data, "抽一次，同时取得名称和索引"),
               new(Work, "看日志核对位置：青松是第 1 项，索引为 0", FormatText)],
        11 => [new(Data, "按逗号拆分，索引 2 对应第三段「76」"),
               new(Check, "转整数后看成功标志", TextToInt),
               new(Work, "D4 把整数 76 显示为 0076", FormatText)],
        12 => [new(Data, "每两位对应一个颜色通道"),
               new(Work, "D3 补足三位：红色通道 4F 转成十进制后显示为 079", FormatText)],
        13 => [new(Setup, "用内置图片取得命中结果和中心点"),
               new(Data, "结果接 {x}，坐标接 {y}，合成两行日志", FormatText)],
        14 => [new(Setup, "起点在主屏左侧"),
               new(Data, "右移 20、上移 5，再计算新旧位置的距离", OffsetPoint),
               new(Work, "F2 让距离显示两位小数", FormatText)],
        15 => [new(Setup, "读出三个坐标"),
               new(Work, "每轮取一项和它的索引", ForEachLoop),
               new(Data, "用 X 和 Y 分别显示两个分量", FormatText)],
        16 => [new(Setup, "从 6 倒数，每次减 2"),
               new(Check, "索引等于 2 吗？", Compare),
               new(Work, "等于就跳出，否则打印", LoopBreak)],
        17 => [new(Data, "五项数据，末尾索引是 4"),
               new(Work, "从 1 开始隔一项取一个数", ForRange),
               new(Data, "核对索引 1 和 3 的值", FormatText)],
        19 => [new(Setup, "总分从 0 开始"),
               new(Work, "每轮把当前分值加到旧总分，写回后再处理下一项。完成时打印总分", ForEachLoop)],
        20 => [new(Data, "追加 500 得到新数组，原变量还没变"),
               new(Work, "把新数组写回「记录」，再读取长度，应为 3", SetVariable)],
        21 => [new(Setup, "从内置图找出全部匹配点"),
               new(Data, "存入坐标数组再读出", SetVariable),
               new(Work, "每找到一个位置就打印一行，索引从 0 开始", ForEachLoop)],
        22 => [new(Data, "向零取整：−3.75 变成 −3"),
               new(Work, "转回浮点数也只剩 −3.00", IntegerToFloat)],
        23 => [new(Setup, "依次设置 5、10、15 毫秒"),
               new(Work, "每一项决定一轮延迟", ForEachLoop),
               new(Data, "把索引和本次采用的毫秒数配对打印", Delay)],
        24 => [new(Setup, "只读取光标位置，不移动鼠标"),
               new(Check, "读到了坐标吗？", If),
               new(Work, "成功才输出坐标", PrintLog)],
        25 when kind == GraphAssetKind.Function =>
              [new(Work, "从函数入口执行，先打印「来自函数」"),
               new(Work, "返回到调用节点的下一步", FunctionReturn)],
        25 => [new(Setup, "双击「问候」进入函数，查看第一条日志"),
               new(Work, "函数返回后再打印", PrintLog)],
        26 => [new(Setup, "按顺序读取五个时长，每轮处理一项"),
               new(Check, "只在大于 500 时打印本轮时长。下方日志接在「完成」，遍历结束才执行", PrintLog)],
        27 => [new(Data, "按文本比较，前导零也参与判断"),
               new(Check, "001 和 1 是不同的编号，所以走 False", If)],
        28 => [new(Data, "整数 497 转成浮点数 497.0"),
               new(Work, "同一个浮点数用 F2 显示成 497.00", FormatText)],
        29 => [new(Error, "12x 失败，换成 12 再试"),
               new(Check, "转换成功取 A，失败取 B（−1）", SelectInteger)],
        30 => [new(Setup, "循环三次，索引为 0、1、2"),
               new(Check, "0 和 1 各有出口；2 没有匹配项，走默认出口", SwitchInteger)],
        31 => [new(Setup, "每轮都按顺序尝试三条路径"),
               new(Check, "限 1 次、2 次或交替", DoOnce),
               new(Work, "对照三轮的日志顺序", PrintLog)],
        32 => [new(Data, "去掉重复的 8，再按从小到大排列"),
               new(Work, "平均值按去重后的三项计算：(2 + 5 + 8) ÷ 3 = 5.0", IntegerArrayAverage)],
        33 => [new(Setup, "种子设为 42，重复试跑可重现抽取顺序"),
               new(Check, "包含 3，不包含 7", IntegerInRange),
               new(Work, "每轮同时打印抽到的数和判断结果", FormatText)],
        34 => [new(Data, "把 #4FA3FF 转成颜色"),
               new(Check, "绿色通道相差 7，试把容差从 8 改成 6", ColorNearlyEqual),
               new(Work, "观察结果如何切换", PrintLog)],
        35 => [new(Data, "左上角分别加半宽、半高，得到中心点"),
               new(Data, "横向差 30，纵向差 40", PointDistance),
               new(Work, "打印中心点和直线距离 50.0", FormatText)],
        36 => [new(Setup, "先用 False，再改为 True"),
               new(Check, "立即检查，最多等待 100 毫秒", WaitUntil),
               new(Work, "上方成立，下方超时", PrintLog)],
        37 => [new(Setup, "执行五轮：先切换开关，再尝试通过"),
               new(Check, "第 1、3、5 轮开门", Gate),
               new(Work, "放行后才加 1，日志显示累计通过次数", Increment)],
        38 => [new(Data, "分别算缓动和最短转角"),
               new(Work, "从 350° 到 10°，跨过 0° 只需转 20°", FormatText)],
        39 => [new(Setup, "循环四次，触发四次门控"),
               new(Work, "按 0、1、2 的顺序放行，第四次回到出口 0", MultiGate)],
        40 => [new(Setup, "每轮抽取 200～800 的整数，转成浮点时长"),
               new(Check, "按延迟采用的毫秒数判断，大于 500 才输出", Delay),
               new(Work, "按浮点格式打印", PrintLog)],
        41 => [new(Setup, "从当天最后半秒开始"),
               new(Data, "加 0.5 秒跨到次日零点，再求时间差", DateAddSeconds),
               new(Work, "核对间隔和结束日期", FormatText)],
        42 => [new(Check, "每轮先抽一次，检查是否大于 5"),
               new(Work, "为真就跳过本轮并结束", ForLoop),
               new(Check, "上方打印不大于 5 的数，下方区分提前退出和次数用尽", If)],
        _ => throw new ArgumentOutOfRangeException(nameof(number))
    };
}
