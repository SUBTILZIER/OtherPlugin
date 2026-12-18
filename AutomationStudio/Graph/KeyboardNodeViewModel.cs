namespace AutomationStudioWpf.Graph;

public sealed class KeyboardNodeViewModel : InputNodeBase
{
    private string _key = string.Empty;

    public KeyboardNodeViewModel(string id) : base(id, "键盘输入")
    {
        OperationMode = PressReleaseMode.Click;
    }

    public override NodeKind NodeKind => NodeKind.Keyboard;
    public override string NodeTypeKey => "keyboard";

    public string Key
    {
        get => _key;
        set
        {
            if (SetProperty(ref _key, value))
                RefreshDescription();
        }
    }

    public override void RefreshDescription()
    {
        string modeLabel = OperationMode switch
        {
            PressReleaseMode.Press => "按下",
            PressReleaseMode.Release => "抬起",
            PressReleaseMode.Click => "点击",
            _ => "按下",
        };
        string key = string.IsNullOrWhiteSpace(Key) ? "未设置按键" : Key;
        Description = $"{key} · {modeLabel}\n{TriggerDescription()}";
    }
}
