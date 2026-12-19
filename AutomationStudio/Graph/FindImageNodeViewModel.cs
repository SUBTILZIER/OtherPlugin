using System.IO;

namespace AutomationStudioWpf.Graph;

public sealed class FindImageNodeViewModel : NodeBaseViewModel
{
    private string _imagePath = string.Empty;
    private string _sourceImagePath = string.Empty;
    private ImageSearchSourceMode _sourceMode = ImageSearchSourceMode.RealtimeScreenshot;
    private int _similarityThresholdPercent = 80;
    private bool _useRegion;
    private ImageMatchAlgorithm _algorithm;
    private bool _multiScale;
    private int _maxMatches = 1;
    private double _regionX;
    private double _regionY;
    private double _regionWidth;
    private double _regionHeight;

    public FindImageNodeViewModel(string id) : base(id, "找图")
    {
        AddInput("exec_in", "执行输入", PinKind.Execution);
        AddInput("image_path", "查找目标", PinKind.String);
        AddInput(GraphCore.WaitInputs.Threshold, "阈值 %", PinKind.Float);
        AddInput(GraphCore.WaitInputs.Region,"识别区域",PinKind.Rect);
        AddOutput("exec_out", "执行输出", PinKind.Execution);
        AddOutput("result", "结果", PinKind.Boolean);
        AddOutput("center", "中心点", PinKind.Vector2D);
        AddOutput("score", "相似度", PinKind.Float);
        AddOutput("matches", "坐标集", PinKind.Array);
        SyncSourceInputPin();
        RefreshDescription();
    }

    public override NodeKind NodeKind => NodeKind.FindImage;
    public override string NodeTypeKey => "find_image";

    public string ImagePath
    {
        get => _imagePath;
        set
        {
            if (SetProperty(ref _imagePath, value))
                RefreshDescription();
        }
    }

    public int SimilarityThresholdPercent
    {
        get => _similarityThresholdPercent;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _similarityThresholdPercent, clamped))
                RefreshDescription();
        }
    }

    public string SourceImagePath
    {
        get => _sourceImagePath;
        set
        {
            if (SetProperty(ref _sourceImagePath, value))
                RefreshDescription();
        }
    }

    public ImageSearchSourceMode SourceMode
    {
        get => _sourceMode;
        set
        {
            if (SetProperty(ref _sourceMode, value))
            {
                SyncSourceInputPin();
                RefreshDescription();
            }
        }
    }

    public ImageMatchAlgorithm Algorithm
    {
        get => _algorithm;
        set => SetProperty(ref _algorithm, Enum.IsDefined(value) ? value : ImageMatchAlgorithm.Auto);
    }

    public bool MultiScale
    {
        get => _multiScale;
        set { if (SetProperty(ref _multiScale, value)) RefreshDescription(); }
    }

    public int MaxMatches
    {
        get => _maxMatches;
        set
        {
            if (!SetProperty(ref _maxMatches, Math.Clamp(value, 1, 20))) return;
            UpdateMatchPinVisibility();
            RefreshDescription();
        }
    }

    // "matches" is the final row. Keep the other pins' anchors and the
    // serialized pin/connection identities stable when the count changes.
    public override double Height => base.Height -
        (FindPin("matches") is { IsShownOnCard: false } && OutputPins.Count > InputPins.Count
            ? PinViewModel.PinRowHeight : 0);

    internal void UpdateMatchPinVisibility()
    {
        FindPin("matches")?.NotifyCardVisibility();
        OnPropertyChanged(nameof(Height));
    }

    public bool UseRegion
    {
        get => _useRegion;
        set
        {
            if (SetProperty(ref _useRegion, value))
                RefreshDescription();
        }
    }

    public double RegionX
    {
        get => _regionX;
        set
        {
            if (SetProperty(ref _regionX, value))
                RefreshDescription();
        }
    }

    public double RegionY
    {
        get => _regionY;
        set
        {
            if (SetProperty(ref _regionY, value))
                RefreshDescription();
        }
    }

    public double RegionWidth
    {
        get => _regionWidth;
        set
        {
            if (SetProperty(ref _regionWidth, value))
                RefreshDescription();
        }
    }

    public double RegionHeight
    {
        get => _regionHeight;
        set
        {
            if (SetProperty(ref _regionHeight, value))
                RefreshDescription();
        }
    }

    public override void RefreshDescription()
    {
        string target = InputPins.FirstOrDefault(p => p.Name == "image_path")?.HasConnection == true
            ? "前置输入"
            : (string.IsNullOrWhiteSpace(ImagePath) ? "未设置目标" : Path.GetFileName(ImagePath));
        if (ImagePath?.StartsWith("asset://", StringComparison.OrdinalIgnoreCase) == true && target != "前置输入")
            target = "图库模板";
        string scope = !ImageSearchSources.IsValid(SourceMode) ? "查找源无效" :
            FindPin(GraphCore.WaitInputs.Region)?.HasConnection == true ? "动态区域" :
            UseRegion ? "选区" : SourceMode == ImageSearchSourceMode.ManualImage ? "源图" : "全屏";
        string threshold = FindPin(GraphCore.WaitInputs.Threshold)?.HasConnection == true ? "动态阈值" : $"{SimilarityThresholdPercent}%";
        Description = $"{target}\n{scope}  ·  {threshold}{(MultiScale ? "  ·  多尺度" : "")}{(MaxMatches > 1 ? $"  ·  ×{MaxMatches}" : "")}";
    }

    public void SyncSourceInputPin()
    {
        bool shouldShow = SourceMode != ImageSearchSourceMode.RealtimeScreenshot;
        bool exists = InputPins.Any(pin => pin.Name == "source_image_path");
        if (shouldShow && !exists)
        {
            InsertInput(1, "source_image_path", "查找源", PinKind.String);
            OnPropertyChanged(nameof(Height));
        }
        else if (!shouldShow && exists)
        {
            RemoveInput("source_image_path");
            OnPropertyChanged(nameof(Height));
        }
    }
}
