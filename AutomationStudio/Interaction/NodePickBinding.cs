using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Interaction;

/// <summary>Single mapping for both the inspector affordance and the write.
/// Connections always win, including if they changed after the tool opened.</summary>
internal static class NodePickBinding
{
    internal static (PickPurpose Purpose, string Caption, string Pin)? Describe(NodeBaseViewModel? node) => node switch
    {
        MouseClickNodeViewModel or MouseMoveNodeViewModel => (PickPurpose.Position, "从屏幕拾取坐标", "position"),
        SelectWindowNodeViewModel or CommonNodeViewModel { NodeKind: NodeKind.WindowExists or NodeKind.CloseWindow or NodeKind.WaitWindow }
            => (PickPurpose.Window, "拾取窗口进程", "process_name"),
        CommonNodeViewModel { NodeKind: NodeKind.WaitImage or NodeKind.WaitImageDisappear }
            => (PickPurpose.Template, "从屏幕框选目标", "image_path"),
        VariableNodeViewModel { Binding.Type: PinKind.Vector2D } => (PickPurpose.Position, "拾取坐标", "input"),
        VariableNodeViewModel { Binding.Type: PinKind.Color } => (PickPurpose.Color, "拾取颜色", "input"),
        VariableNodeViewModel { Binding.Type: PinKind.Rect } => (PickPurpose.Region, "框选矩形", "input"),
        VariableNodeViewModel { Binding.Type: PinKind.Window } => (PickPurpose.Window, "拾取窗口进程", "input"),
        VariableNodeViewModel { Binding.Type: PinKind.Image } => (PickPurpose.Template, "框选图片", "input"),
        FindImageNodeViewModel => (PickPurpose.Template, "从屏幕框选目标", "image_path"),
        ValueToolNodeViewModel { NodeKind:NodeKind.MakeRect } => (PickPurpose.Region, "从屏幕框选矩形", "region"),
        _ => null,
    };

    internal static bool CanPick(NodeBaseViewModel node, PickPurpose purpose)
    {
        if (purpose == PickPurpose.Region && node is FindImageNodeViewModel)
            return node is FindImageNodeViewModel { SourceMode: ImageSearchSourceMode.RealtimeScreenshot } &&
                node.FindPin(GraphCore.WaitInputs.Region)?.HasConnection != true;
        if (purpose == PickPurpose.Region && node.NodeKind == NodeKind.MakeRect) return !node.InputPins.Any(p=>p.HasConnection);
        return Describe(node) is { } option && option.Purpose == purpose &&
            !node.InputPins.Any(p => p.Name == option.Pin && p.HasConnection);
    }

    internal static void Apply(NodeBaseViewModel node, PickPurpose purpose, ScreenSelection selection)
    {
        if (!CanPick(node, purpose)) throw new InvalidOperationException("目标参数已由上游连接，或节点已变更。");
        switch (node)
        {
            case ValueToolNodeViewModel { NodeKind:NodeKind.MakeRect } rectangle:
                rectangle.SetDefault("x", selection.Region.X.ToString(System.Globalization.CultureInfo.InvariantCulture));
                rectangle.SetDefault("y", selection.Region.Y.ToString(System.Globalization.CultureInfo.InvariantCulture));
                rectangle.SetDefault("width", selection.Region.Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
                rectangle.SetDefault("height", selection.Region.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case VariableNodeViewModel variable:
                string literal = purpose switch
                {
                    PickPurpose.Region => $"{selection.Region.X},{selection.Region.Y},{selection.Region.Width},{selection.Region.Height}",
                    PickPurpose.Color => selection.Sample.HexText,
                    PickPurpose.Window => selection.ProcessName!,
                    PickPurpose.Template => ImageAssetStore.Store(selection.Png!),
                    _ => selection.Sample.CoordinateText,
                };
                variable.Binding = variable.Binding with { Literal = literal };
                break;
            case MouseClickNodeViewModel click:
                click.PositionX = selection.Sample.X;
                click.PositionY = selection.Sample.Y;
                click.HasManualPosition = true;
                break;
            case MouseMoveNodeViewModel move:
                move.PositionX = selection.Sample.X;
                move.PositionY = selection.Sample.Y;
                move.HasManualPosition = true;
                break;
            case SelectWindowNodeViewModel window:
                window.ProcessName = selection.ProcessName!;
                window.InputMode = WindowInputMode.Manual;
                break;
            case FindImageNodeViewModel find when purpose == PickPurpose.Region:
                find.RegionX = selection.Region.X;
                find.RegionY = selection.Region.Y;
                find.RegionWidth = selection.Region.Width;
                find.RegionHeight = selection.Region.Height;
                find.UseRegion = true;
                break;
            case FindImageNodeViewModel find:
                find.ImagePath = ImageAssetStore.Store(selection.Png!);
                break;
            case CommonNodeViewModel common:
                common.Text = purpose == PickPurpose.Template ? ImageAssetStore.Store(selection.Png!) : selection.ProcessName!;
                break;
        }
    }
}
