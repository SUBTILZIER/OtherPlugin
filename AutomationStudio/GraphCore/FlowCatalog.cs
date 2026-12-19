using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.GraphCore;

internal sealed record FlowField(string Name, string Label, PinKind Type, string Initial,
    bool Wired = false, NumberInput? Number = null);

/// <summary>Output keys are ordinals. Editing a case, including its spelling or
/// sign, never changes a persisted connection. Settings live in ValueInputs.</summary>
internal sealed record FlowSpec(NodeKind Kind, string TypeKey, string Title, string Keywords, string Hint,
    params FlowField[] Settings)
{
    internal const int MaxPaths = 32;
    internal const string Size = "path_count";
    internal bool IsSwitch => Kind is NodeKind.SwitchInteger or NodeKind.SwitchString;
    internal bool Dynamic => IsSwitch || Kind is NodeKind.Sequence or NodeKind.MultiGate;
    internal int Minimum => IsSwitch ? 1 : 2;
    internal static string Path(int i) => "exec_path_" + i.ToString(CultureInfo.InvariantCulture);
    internal static string Case(int i) => "case_" + i.ToString(CultureInfo.InvariantCulture);

    // Shared by runtime routing and the static continuous-input guard.
    internal (string Pin, int? Index) Match(int paths, Func<string, string> literal, int? number, string? text)
    {
        var mode = number == null && bool.Parse(literal("ignore_case"))
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (int i = 0; i < paths; i++)
        {
            string key = literal(Case(i));
            if (number.HasValue ? number.Value == int.Parse(key, CultureInfo.InvariantCulture) :
                string.Equals(text, key, mode)) return (Path(i), i);
        }
        return ("exec_default", null);
    }

    internal int Count(IReadOnlyDictionary<string, string>? values)
    {
        if (!Dynamic) return 0;
        if (values == null || !values.TryGetValue(Size, out string? raw)) return 2;
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int count) &&
            count >= Minimum && count <= MaxPaths) return count;
        throw new FormatException($"「{Title}」输出数量应在 {Minimum}～{MaxPaths} 之间。");
    }

    internal IEnumerable<FlowField> Fields(int count)
    {
        foreach (var field in Settings) yield return field;
        if (!IsSwitch) yield break;
        for (int i = 0; i < count; i++)
        {
            string label = "匹配值 " + (i + 1);
            if (Kind == NodeKind.SwitchInteger) yield return FlowCatalog.Int(Case(i), label, i, wired: false);
            else yield return new(Case(i), label, PinKind.String, $"选项{i + 1}");
        }
    }

    internal Dictionary<string, string> Defaults(IReadOnlyDictionary<string, string>? saved = null)
    {
        var count = Count(saved);
        var settings = Fields(count).ToDictionary(f => f.Name,
            f => saved?.GetValueOrDefault(f.Name) ?? f.Initial, StringComparer.Ordinal);
        if (Dynamic) settings[Size] = count.ToString(CultureInfo.InvariantCulture);
        return settings;
    }

    internal IReadOnlyList<PinDefinition> Pins(IReadOnlyDictionary<string, string>? values)
    {
        const PinKind exec = PinKind.Execution;
        const PinDirection input = PinDirection.Input, output = PinDirection.Output;
        var pins = new List<PinDefinition> { new("exec_in", Kind == NodeKind.Gate ? "进入" : "执行输入", exec, input) };
        if (Kind == NodeKind.Gate)
        {
            pins.Add(new("exec_open", "打开", exec, input));
            pins.Add(new("exec_close", "关闭", exec, input));
            pins.Add(new("exec_toggle", "切换", exec, input));
        }
        if (Kind is NodeKind.DoOnce or NodeKind.DoN or NodeKind.MultiGate or NodeKind.FlipFlop)
            pins.Add(new("exec_reset", "重置", exec, input));
        foreach (var field in Settings.Where(f => f.Wired)) pins.Add(new(field.Name, field.Label, field.Type, input));
        int count = Count(values);
        for (int i = 0; i < count; i++)
        {
            string label = Kind == NodeKind.Sequence ? $"步骤 {i + 1}" : $"出口 {i}";
            if (IsSwitch)
            {
                var value = values?.GetValueOrDefault(Case(i)) ?? (Kind == NodeKind.SwitchString ? $"选项{i + 1}" : i.ToString(CultureInfo.InvariantCulture));
                label = Kind == NodeKind.SwitchString ? $"“{value.ReplaceLineEndings("↵")}”" : value;
            }
            pins.Add(new(Path(i), label, exec, output));
        }
        switch (Kind)
        {
            case NodeKind.Sequence:
                pins.Add(new("exec_out", "全部完成", exec, output, ExecutionPinRole.Completion)); break;
            case NodeKind.MultiGate:
                pins.Add(new("index", "当前索引", PinKind.Integer, output)); break;
            case NodeKind.SwitchInteger:
            case NodeKind.SwitchString:
                pins.Add(new("exec_default", "默认", exec, output, ExecutionPinRole.Completion)); break;
            case NodeKind.FlipFlop:
                pins.Add(new("exec_a", "A", exec, output));
                pins.Add(new("exec_b", "B", exec, output));
                pins.Add(new("is_a", "是 A", PinKind.Boolean, output)); break;
            case NodeKind.WaitUntil:
                pins.Add(new("exec_out", "条件成立", exec, output));
                pins.Add(new("exec_timeout", "已超时", exec, output, ExecutionPinRole.Failure));
                pins.Add(new("result", "结果", PinKind.Boolean, output));
                pins.Add(new(WaitInputs.Elapsed, "耗时 ms", PinKind.Float, output)); break;
            default:
                pins.Add(new("exec_out", "通过", exec, output));
                if (Kind == NodeKind.DoN) pins.Add(new("count", "已执行", PinKind.Integer, output));
                break;
        }
        return pins;
    }

    internal string? Validate(GraphExecutionPlan plan, GraphRuntimeNode node)
    {
        var v = node.ValueInputs;
        int count;
        try { count = Count(v); }
        catch (FormatException ex) { return ex.Message; }
        foreach (var field in Fields(count))
        {
            if (field.Wired && plan.Index.HasInputConnection(node.Id, field.Name)) continue;
            string raw = v?.GetValueOrDefault(field.Name) ?? field.Initial;
            if (field.Number is { } number)
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                    return $"「{field.Label}」请输入 32 位整数。";
                if (number.Check(n) is { } error) return error;
                if (field.Name == "start" && n >= count) return $"起始索引应在 -1～{count - 1} 之间。";
            }
            else if (field.Type == PinKind.Boolean && !bool.TryParse(raw, out _)) return $"{field.Label}应为布尔值。";
            else if (raw.Length > TextPattern.MaxResult) return $"{field.Label}过长。";
        }
        if (IsSwitch)
        {
            bool fold = bool.TryParse(v?.GetValueOrDefault("ignore_case"), out var b) && b;
            var keys = new HashSet<string>(fold ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var f in Fields(count).Where(f => f.Name.StartsWith("case_", StringComparison.Ordinal)))
            {
                string key = v?.GetValueOrDefault(f.Name) ?? f.Initial;
                if (Kind == NodeKind.SwitchInteger) key = int.Parse(key, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                if (!keys.Add(key)) return $"{f.Label} 与前面的值重复，请设置不同的匹配值。";
            }
        }
        if (Kind == NodeKind.WaitUntil && !plan.Index.HasInputConnection(node.Id, "condition")
            && !plan.Index.HasInputConnection(node.Id, WaitInputs.Timeout)
            && !bool.Parse(v?.GetValueOrDefault("condition") ?? "False")
            && int.Parse(v?.GetValueOrDefault(WaitInputs.Timeout) ?? "5000", CultureInfo.InvariantCulture) == 0)
            return "条件固定为假，且没有超时。请连接变化的条件或设置超时。";
        return null;
    }
}

internal static class FlowCatalog
{
    internal static FlowField Int(string name, string label, int initial, int? min = null, bool wired = true) =>
        new(name, label, PinKind.Integer, initial.ToString(CultureInfo.InvariantCulture), wired,
            new(name, label, PinKind.Integer, initial, wired, min));
    private static FlowField Flag(string name, string label, bool initial = false, bool wired = false) =>
        new(name, label, PinKind.Boolean, initial.ToString(), wired);

    internal static readonly IReadOnlyList<FlowSpec> All =
    [
        new(NodeKind.Sequence,"sequence","顺序执行","sequence then 串行 按顺序",
            "从上到下依次执行已连接的步骤。每路执行完才进入下一路，最后走「全部完成」。+ / − 调整步骤数。"),
        new(NodeKind.SwitchInteger,"switch_integer","整数分支","switch on int integer 整数选择 多路分支",
            "按整数选择一条匹配的执行线。右侧可改每路的整数，未命中走默认。+ / − 调整出口。", Int("selection","选择值",0)),
        new(NodeKind.SwitchString,"switch_string","字符串分支","switch on string text 文本分支 多路分支",
            "逐字匹配文本，不把数字文本转成数值。未命中走默认，可勾选忽略大小写。+ / − 调整出口。",
            new FlowField("selection","选择值",PinKind.String,"选项1",true), Flag("ignore_case","忽略大小写")),
        new(NodeKind.DoOnce,"do_once","只执行一次","do once doonce 限制一次",
            "首次进入时放行，此后拦截，直到另一条执行线进入「重置」。重置本身不执行后续。", Flag("closed","初始关闭")),
        new(NodeKind.DoN,"do_n","执行 N 次","do n don 限制次数 最多执行",
            "每次进入最多放行一次，累计达到 N 次后停止放行；重置清零。这不是循环。", Int("limit","次数 N",3,0)),
        new(NodeKind.FlipFlop,"flip_flop","交替执行","flipflop flip flop AB 交替",
            "每次进入依次走 A、B、A、B。可用「是 A」读取本次选择，重置后从 A 开始。"),
        new(NodeKind.Gate,"gate","门控","gate 开关 通道",
            "只有「进入」会在门打开时放行。「打开」「关闭」「切换」仅更改门的状态。每次脚本运行或函数调用独立初始化。", Flag("closed","初始关闭",true)),
        new(NodeKind.MultiGate,"multi_gate","多路门控","multi gate multigate 轮流分配 随机分支",
            "每次进入选一个未用出口，按序或随机。出口用完后按设置循环，重置从头开始。起始索引 −1 表示自动。", Flag("random","随机顺序"), Flag("loop","循环使用"), Int("start","起始索引",-1,-1,false)),
        new(NodeKind.WaitUntil,"wait_until","等待条件成立","wait until condition 等待判断 等待布尔 超时",
            "反复读取布尔条件，为真时通过，超时走「已超时」。每次重新求值纯节点，例如文件是否存在；不会重复执行上游动作。超时 0 表示不限时，可手动停止。",
            Flag("condition","判断条件",false,true), Int(WaitInputs.Timeout,"超时 (ms)",5000,0), Int(WaitInputs.Interval,"间隔 (ms)",50,10)),
    ];
    private static readonly Dictionary<NodeKind, FlowSpec> Map = All.ToDictionary(s => s.Kind);
    internal static FlowSpec? Find(NodeKind kind) => Map.GetValueOrDefault(kind);
}
