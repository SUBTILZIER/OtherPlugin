using System.Windows;
using System.Windows.Controls;
using AutomationStudioWpf.Services;
using Button = System.Windows.Controls.Button;

namespace AutomationStudioWpf.Interaction;

// The modal editor and both workbench inspectors use the same row and the same target ID.
internal sealed class HotkeyFeedback(ContentAssetViewModel asset, IEnumerable<ContentAssetViewModel> assets,
    Func<ContentAssetViewModel, string> path, Action<HotkeyBinding, ScriptRunEdit> navigate)
{
    internal StackPanel Start { get; } = new();
    internal StackPanel Stop { get; } = new();

    internal void Reveal(bool start)
    {
        var panel = start ? Start : Stop;
        if (panel.Children.Count == 0) return;
        panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (panel.IsVisible && panel.Children.Count > 0 && panel.Children[0] is FrameworkElement row)
                row.BringIntoView();
        });
    }

    internal void Refresh(ScriptRunEdit edit)
    {
        Update(Start, ScriptHotkeyAction.Start, edit.Start);
        Update(Stop, ScriptHotkeyAction.Stop, edit.Stop);

        void Update(StackPanel panel, ScriptHotkeyAction role, HotkeyEdit key)
        {
            panel.Children.Clear();
            foreach (var match in ScriptHotkeyPlan.Conflicts(assets, asset.Id, role, key))
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
                var jump = new Button
                {
                    Content = "定位脚本", MinWidth = 70, Padding = new Thickness(6, 3, 6, 3),
                    Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"保留当前草稿，定位到 {match.Label}"
                };
                System.Windows.Automation.AutomationProperties.SetName(jump, $"定位脚本：{match.Label}");
                jump.Click += (_, _) => navigate(match, edit);
                DockPanel.SetDock(jump, Dock.Right);
                row.Children.Add(jump);
                var target = match.Action == ScriptHotkeyAction.Start ? "启动" : "终止";
                string title = asset.IsScriptEnabled ? "热键冲突" : "开启响应后将冲突";
                string reason = role == ScriptHotkeyAction.Stop || match.Action == ScriptHotkeyAction.Stop
                    ? "终止键须独占。" : "请换键或调整连按次数。";
                var message = new TextBlock
                {
                    Text = $"{title}：{match.Address} × {match.Count}\n「{path(match.Asset)}」的{target}热键。{reason}",
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
                };
                message.SetResourceReference(TextBlock.ForegroundProperty,
                    asset.IsScriptEnabled ? "LogErrorBrush" : "CompileDirtyBorderBrush");
                row.Children.Add(message);
                panel.Children.Add(row);
            }
        }
    }
}
