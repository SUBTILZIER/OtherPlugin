using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Interaction;

/// <summary>Structured timing controls supplement the existing path and window pickers.</summary>
internal sealed class WaitInspectorProvider : INodeInspectorProvider
{
    public bool CanHandle(NodeBaseViewModel node) => node is CommonNodeViewModel && WaitInputs.IsWait(node.NodeKind);

    public void Load(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var wait = (CommonNodeViewModel)node;
        inspector.Reset(node);
        var fields = inspector.AddSection("等待参数");
        void Add(string key, string title, int fallback, int lower, int upper, string unit, string? help = null)
        {
            bool linked = wait.FindPin(key)?.HasConnection == true;
            inspector.AddField(fields, key, title, InspectorFieldKind.Number, fallback.ToString(), isEnabled: !linked,
                number: new NumberInput(key, title, PinKind.Integer, fallback, LowerBound: lower, UpperBound: upper),
                unit: unit, helpText: linked ? "开始等待时读取一次 · 断开后恢复默认值" : help);
        }
        Add(WaitInputs.Timeout, "超时时间", wait.TimeoutMs, 0, int.MaxValue, "ms", "0 表示一直等待，直到满足条件或停止。");
        Add(WaitInputs.Interval, "检测间隔", wait.IntervalMs, WaitInputs.MinimumInterval(wait.NodeKind), int.MaxValue, "ms",
            wait.NodeKind == NodeKind.WaitWindow ? "窗口检测间隔至少 50 毫秒。" : null);
        if (wait.NodeKind != NodeKind.WaitWindow)
        {
            Add(WaitInputs.Threshold, "相似度阈值", WaitInputs.ThresholdOrDefault(wait.Number3), 1, 100, "%");
            bool linked = wait.FindPin(WaitInputs.Region)?.HasConnection == true;
            inspector.AddField(fields,WaitInputs.Region,"识别区域",InspectorFieldKind.Text,
                linked ? "来自连线" : "整张图片",isEnabled:false,
                helpText: linked ? "等待前读取一次矩形 · 断开后恢复整张图片" : "可把「创建矩形」或矩形变量连接到识别区域。");
        }
    }

    public void Apply(NodeBaseViewModel node, InspectorViewModel inspector)
    {
        var wait = (CommonNodeViewModel)node;
        void Write(string key, Action<int> set)
        {
            if (wait.FindPin(key)?.HasConnection != false ||
                inspector.Find(key) is not { IsEnabled: true, IsValid: true } field) return;
            if (int.TryParse(field.Value, out int value) && field.Number?.Check(value) == null) set(value);
        }
        Write(WaitInputs.Timeout, value => { if (value != wait.TimeoutMs) wait.Number = value; });
        Write(WaitInputs.Interval, value => { if (value != wait.IntervalMs) wait.Number2 = value; });
        Write(WaitInputs.Threshold, value => { if (value != WaitInputs.ThresholdOrDefault(wait.Number3)) wait.Number3 = value; });
    }
}
