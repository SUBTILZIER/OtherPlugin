namespace AutomationStudioWpf.Graph;

public sealed class PrintLogNodeViewModel : NodeBaseViewModel
{
    private string _message = string.Empty;

    public PrintLogNodeViewModel(string id) : base(id, "打印日志")
    {
        AddInput("exec_in", string.Empty, PinKind.Execution);
        AddInput("message", "字符串", PinKind.String);
        AddOutput("exec_out", string.Empty, PinKind.Execution);
        RefreshDescription();
    }

    public override NodeKind NodeKind => NodeKind.PrintLog;
    public override string NodeTypeKey => "print_log";

    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value))
                RefreshDescription();
        }
    }

    public override void RefreshDescription()
    {
        if (FindPin("message")?.HasConnection == true) { Description = "来自连线"; return; }
        if (string.IsNullOrWhiteSpace(_message)) { Description = "未填写消息"; return; }
        string preview = _message.ReplaceLineEndings("  ");
        Description = preview.Length > 30 ? preview[..30] + "…" : preview;
    }
}
