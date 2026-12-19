using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using System.Windows;
using System.Windows.Media.Imaging;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;

namespace AutomationStudioWpf.Controls;

public partial class EditorSurfaceControl
{
    private NodeBaseViewModel? _displayed;
    private CancellationTokenSource? _thumbnailRequest;
    private CancellationTokenSource? _imageTest;
    private bool _syncThreshold;
    private bool _syncMatching;
    private ImageRecognitionReport? _lastReport;

    private void InitializeImageTools()
    {
        for (int i = 1; i <= 20; i++)
            MatchCountBox.Items.Add(new ComboBoxItem { Tag = i.ToString(), Content = i == 1 ? "单个目标" : $"最多 {i} 个" });
        RepeatImageTest.Click += (_, _) => UpdateImageControls();
        foreach (var box in new[] { FindImageRegionXTextBox, FindImageRegionYTextBox, FindImageRegionWidthTextBox, FindImageRegionHeightTextBox })
            box.TextChanged += (_, _) => UpdateImageControls();
        FindImageUseRegionCheckBox.Checked += (_, _) => UpdateImageControls();
        FindImageUseRegionCheckBox.Unchecked += (_, _) => UpdateImageControls();
        FindImagePathTextBox.TextChanged += (_, _) => UpdateImageControls(reload: true);
        FindImageThresholdTextBox.TextChanged += (_, _) => UpdateImageControls();
        FindImageSourcePathTextBox.TextChanged += (_, _) => UpdateImageControls();
        FindImageSourceModeComboBox.SelectionChanged += (_, _) => UpdateImageControls();
        FindImagePathTextBox.IsEnabledChanged += (_, _) => UpdateImageControls(reload: true);
        FindImageThresholdTextBox.LostKeyboardFocus += (_, _) =>
        {
            if (_displayed is FindImageNodeViewModel find && !ValidThreshold(out _))
                FindImageThresholdTextBox.Text = find.SimilarityThresholdPercent.ToString();
        };
        Unloaded += (_, _) =>
        {
            _thumbnailRequest?.Cancel();
            _imageTest?.Cancel();
            _sampleRequest?.Cancel();
        };
        Loaded += (_, _) => UpdateImageControls(reload: true);
    }

    internal void DisplayNode(NodeBaseViewModel? node)
    {
        if (node is not null || HasFrameSelection) ClearVariableSelection();
        int count = Session?.Nodes.Count(n => n.IsSelected) ?? 0;
        MultiSelectionTools.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectionLabel.Text = count > 1 ? $"已选 {count} 个节点 · 下方属性仅编辑首个节点" : "";
        if (!ReferenceEquals(node, _displayed))
        {
            _thumbnailRequest?.Cancel();
            _imageTest?.Cancel();
            InspectorScrollViewer.ScrollToTop();
            _displayed = node;
        }

        DisplayMetadata(node);
        RefreshGraphDetails(node);
        ShowNumberTools(node);
        ShowValueTools(node);
        DisplayVariable(node);
        ShowCollections(node);
        bool hasCoordinates = node is MouseMoveNodeViewModel or MouseClickNodeViewModel;
        ManualPositionNotice.DataContext = hasCoordinates ? node : null;
        ManualPositionNotice.Visibility = hasCoordinates && node?.InputPins.Any(p => p.Name == "position" && p.HasConnection) != true
            ? Visibility.Visible : Visibility.Collapsed;
        var binding = node is VariableNodeViewModel { IsWrite: false } read && DefinitionFor(read.Binding) is not null
            ? null : NodePickBinding.Describe(node);
        ParameterPickButton.Visibility = node is not FindImageNodeViewModel && binding.HasValue && binding.Value.Purpose != PickPurpose.Color
            ? Visibility.Visible : Visibility.Collapsed;
        if (node is not null && binding is { } option)
        {
            ParameterPickButton.Content = option.Caption;
            ParameterPickButton.IsEnabled = NodePickBinding.CanPick(node, option.Purpose);
            ParameterPickButton.ToolTip = ParameterPickButton.IsEnabled ? "冻结画面，直接填入参数" : "此参数由前置节点提供";
        }
        if (node is FindImageNodeViewModel find)
        {
            _syncMatching = true;
            try
            {
                MatchAlgorithmBox.SelectedIndex = (int)find.Algorithm;
                MatchMultiScale.IsChecked = find.MultiScale;
                MatchCountBox.SelectedItem = MatchCountBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                    i.Tag as string == find.MaxMatches.ToString()) ?? MatchCountBox.Items[0];
            }
            finally { _syncMatching = false; }
            UpdateImageControls(reload: true);
        }
        else ClearRecognitionPreview();
    }

    private void UseManualPosition_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _displayed is not { IsSelected: true } node ||
            !node.InputPins.Any(p => p.Name == "position" && !p.HasConnection)) return;
        SurfaceContext?.InspectorController.ApplyExternal(node, () =>
        {
            if (node is MouseClickNodeViewModel click) click.HasManualPosition = !click.HasManualPosition;
            if (node is MouseMoveNodeViewModel move) move.HasManualPosition = !move.HasManualPosition;
        });
    }

    private void ParameterPick_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _displayed is null || NodePickBinding.Describe(_displayed) is not { } option) return;
        _imageTest?.Cancel();
        SurfaceContext?.Pick(_displayed, sender == CaptureRegionButton ? PickPurpose.Region : option.Purpose);
    }

    private void MatchSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || IsExecutionFrozen || _syncMatching || _displayed is not FindImageNodeViewModel find ||
            MatchCountBox.SelectedItem is not ComboBoxItem { Tag: string limit } || !int.TryParse(limit, out var max)) return;
        SurfaceContext?.InspectorController.ApplyExternal(find, () =>
        {
            if (sender == MatchAlgorithmBox) find.Algorithm = (ImageMatchAlgorithm)MatchAlgorithmBox.SelectedIndex;
            if (sender == MatchMultiScale) find.MultiScale = MatchMultiScale.IsChecked == true;
            if (sender == MatchCountBox) find.MaxMatches = max;
        }, reload: false);
        UpdateImageControls();
    }

    private void ClearRecognitionPreview()
    {
        _lastReport = null;
        LocateImageButton.Visibility = Visibility.Collapsed;
        MatchPreview.Show(null);
    }

    private bool ValidThreshold(out int value) =>
        int.TryParse(FindImageThresholdTextBox.Text, out value) && value is >= 1 and <= 100;

    private bool ValidImageRegion() => _displayed?.FindPin(GraphCore.WaitInputs.Region)?.HasConnection == true ||
        FindImageUseRegionCheckBox.IsChecked != true ||
        int.TryParse(FindImageRegionXTextBox.Text, out _) && int.TryParse(FindImageRegionYTextBox.Text, out _) &&
        int.TryParse(FindImageRegionWidthTextBox.Text, out int w) && w > 0 &&
        int.TryParse(FindImageRegionHeightTextBox.Text, out int h) && h > 0;

    private void UpdateImageControls(bool reload = false)
    {
        if (_displayed is not FindImageNodeViewModel find || !IsLoaded) return;
        ClearRecognitionPreview();
        _imageTest?.Cancel();
        bool valid = ValidThreshold(out int threshold);
        if (valid && !_syncThreshold)
        {
            _syncThreshold = true;
            try { ThresholdSlider.Value = threshold; }
            finally { _syncThreshold = false; }
        }

        bool connected = find.InputPins.Any(p => p.Name == "image_path" && p.HasConnection);
        bool provided = find.InputPins.Any(p => p.IsData && p.HasConnection && p.Name is not (GraphCore.WaitInputs.Threshold or GraphCore.WaitInputs.Region));
        bool region = find.FindPin(GraphCore.WaitInputs.Region)?.HasConnection == true;
        RegionOptions.Visibility = region ? Visibility.Collapsed : Visibility.Visible;
        RegionLink.Visibility = region ? Visibility.Visible : Visibility.Collapsed;
        if (region && Session != null)
        {
            var source = NumericSourceBuilder.Source(Session.EditorService,find,GraphCore.WaitInputs.Region);
            RegionSourceText.Text = $"识别区域   /   {source?.Title ?? "上游矩形"}   ↗";
        }
        bool linked = find.FindPin(GraphCore.WaitInputs.Threshold)?.HasConnection == true;
        ThresholdEditor.Visibility = linked ? Visibility.Collapsed : Visibility.Visible;
        ThresholdLink.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        if (linked && Session is not null)
        {
            var producer = NumericSourceBuilder.Source(Session.EditorService, find, GraphCore.WaitInputs.Threshold);
            ThresholdSourceText.Text = $"{producer?.Title ?? "上游输入"}   /   百分比";
            valid = true;
        }
        bool manual = FindImageSourceModeComboBox.SelectedIndex == 0;
        bool validSource = FindImageSourceModeComboBox.SelectedIndex is 0 or 1;
        string target = FindImagePathTextBox.Text.Trim();
        CaptureTemplateButton.Content = string.IsNullOrWhiteSpace(target) ? "屏幕框选" : "重新框选";
        CaptureRegionButton.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        bool ready = validSource && !provided && valid && ValidImageRegion() && target.Length > 0 &&
            (!manual || !string.IsNullOrWhiteSpace(FindImageSourcePathTextBox.Text));
        CaptureTemplateButton.SetResourceReference(BackgroundProperty, target.Length == 0 && !connected ?
            "EditorSectionHeaderAccentBrush" : "PanelAltBackgroundBrush");
        CaptureTemplateButton.SetResourceReference(ForegroundProperty, target.Length == 0 && !connected ?
            "EditorSelectedAccentBrush" : "ForegroundPrimaryBrush");
        TestImageButton.IsEnabled = _imageTest is not null || ready;
        TestImageButton.SetResourceReference(StyleProperty, ready || _imageTest is not null ? "PrimaryAction" : typeof(System.Windows.Controls.Button));
        if (ready)
        {
            TestImageButton.ClearValue(BackgroundProperty);
            TestImageButton.ClearValue(ForegroundProperty);
        }
        TestImageButton.ToolTip = provided ? "图片取自上游，请试跑整条流程。" : "只测试当前找图，不触发点击动作。";
        ImageHint.Text = !validSource ? ImageSearchSources.Error :
            !valid ? "相似度应为 1 到 100 的整数。" :
            !ValidImageRegion() ? "范围使用整数坐标，宽度和高度必须为正整数。" :
            provided ? "图片由上游节点提供，需在流程中测试。" :
            manual && string.IsNullOrWhiteSpace(FindImageSourcePathTextBox.Text) ? "请选择源图片。" : "";
        ImageHint.Visibility = ImageHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_imageTest is null)
        {
            TestImageButton.Content = ImageTestLabel();
            ImageTestResult.Text = RepeatImageTest.IsChecked == true
                ? "连续测试最多 60 秒，再次点击停止。不执行后续节点。"
                : manual ? "仅比较指定的两张图片，不执行后续节点。" : "点击后读取一次当前屏幕，不执行后续节点。";
        }
        if (reload) LoadThumbnail(connected ? "" : target, connected);
    }

    private string ImageTestLabel() => FindImageSourceModeComboBox.SelectedIndex switch
    {
        0 => "用源图片测试",
        1 => "截屏并测试识别",
        _ => "请选择查找源"
    };

    private void RegionLocate_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecutionFrozen && Session != null && _displayed is FindImageNodeViewModel find &&
            NumericSourceBuilder.Source(Session.EditorService,find,GraphCore.WaitInputs.Region) is { } source)
            RevealNode(source);
    }

    private void RegionUnlink_Click(object sender, RoutedEventArgs e)
    {
        if (!IsExecutionFrozen && _displayed is FindImageNodeViewModel find &&
            find.FindPin(GraphCore.WaitInputs.Region) is { HasConnection:true } input)
            SurfaceContext?.PinConnectionController.DisconnectPin(input);
    }

    private void ThresholdLocate_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || Session is null || _displayed is not FindImageNodeViewModel node) return;
        if (NumericSourceBuilder.Source(Session.EditorService, node, GraphCore.WaitInputs.Threshold) is { } source)
            RevealNode(source);
    }

    private void ThresholdUnlink_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _displayed is not FindImageNodeViewModel node) return;
        if (node.FindPin(GraphCore.WaitInputs.Threshold) is { HasConnection: true } input)
            SurfaceContext?.PinConnectionController.DisconnectPin(input);
    }

    private void ThresholdSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncThreshold || !IsLoaded || IsExecutionFrozen ||
            _displayed is not FindImageNodeViewModel || SurfaceContext is null) return;
        _syncThreshold = true;
        try
        {
            FindImageThresholdTextBox.Text = ((int)e.NewValue).ToString();
            SurfaceContext.ApplyInspectorChanges();
        }
        finally { _syncThreshold = false; }
    }

    private async void LoadThumbnail(string path, bool connected)
    {
        _thumbnailRequest?.Cancel();
        FindImageThumbnail.Source = null;
        TemplateSize.Text = "";
        ImagePlaceholder.Visibility = Visibility.Visible;
        ImagePlaceholderText.Text = connected ? "由上游提供图片" : "单击此处，框选屏幕上的按钮或图标";
        if (string.IsNullOrEmpty(path)) return;

        using var request = new CancellationTokenSource();
        _thumbnailRequest = request;
        try
        {
            await Task.Delay(160, request.Token);
            string size = "";
            var image = await Task.Run(() => ReadLocalThumbnail(path, (w, h) => size = $"{w} × {h} px"), request.Token);
            if (request.IsCancellationRequested) return;
            FindImageThumbnail.Source = image;
            TemplateSize.Text = size;
            ImagePlaceholder.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
            ImagePlaceholderText.Text = "仅预览本地图片";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException or FormatException or System.Runtime.InteropServices.COMException)
        {
            if (!request.IsCancellationRequested) ImagePlaceholderText.Text = "图片不可用，请检查路径和格式";
        }
        finally
        {
            if (ReferenceEquals(_thumbnailRequest, request)) _thumbnailRequest = null;
        }
    }

    internal static BitmapSource? ReadLocalThumbnail(string path, Action<int, int>? size = null,
        string? expectedHash = null)
    {
        bool managed = ImageAssetStore.TryGetName(path, out _);
        if (managed) path = ImageAssetStore.Resolve(path, Environment.CurrentDirectory);
        // Imported graphs can carry external paths. Never resolve remote paths for a passive preview.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || !Path.IsPathFullyQualified(path))
            return null;
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp")) return null;
        var drive = new DriveInfo(path[..3]);
        if (drive.DriveType != DriveType.Fixed) return null;
        var file = new FileInfo(path);
        int limit = managed ? ImageAssetStore.MaxAssetBytes : 16 * 1024 * 1024;
        if (file.Length > limit || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (expectedHash == null) return DecodeThumbnail(stream, size);

        // External files can change between matching and UI decode. Verify
        // the same snapshot we pass to WPF; never draw hits on a newer file.
        long length = stream.Length;
        if (length <= 0 || length > limit) return null;
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            return null;
        using var snapshot = new MemoryStream(bytes, writable: false);
        return DecodeThumbnail(snapshot, size);
    }

    private static BitmapSource? DecodeThumbnail(Stream stream, Action<int, int>? size)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var first = decoder.Frames[0];
        if ((long)first.PixelWidth * first.PixelHeight > 40_000_000) return null;
        size?.Invoke(first.PixelWidth, first.PixelHeight);
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (first.PixelWidth >= first.PixelHeight) bitmap.DecodePixelWidth = Math.Min(first.PixelWidth, 440);
        else bitmap.DecodePixelHeight = Math.Min(first.PixelHeight, 240);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private async void TestImage_Click(object sender, RoutedEventArgs e)
    {
        if (_imageTest is not null) { _imageTest.Cancel(); return; }
        if (_displayed is not FindImageNodeViewModel node || SurfaceContext is null || IsExecutionFrozen) return;
        if (!ImageSearchSources.IsValid(node.SourceMode)) { UpdateImageControls(); return; }
        if (node.FindPin(GraphCore.WaitInputs.Threshold)?.HasConnection != true && !ValidThreshold(out _))
        {
            FindImageThresholdTextBox.Focus();
            return;
        }
        if (!ValidImageRegion()) { UpdateImageControls(); ImageHint.BringIntoView(); return; }

        SurfaceContext.ApplyInspectorChanges();
        if (Window.GetWindow(this) is { } owner) ImageHitMarker.Clear(owner);
        ClearRecognitionPreview();
        var context = SurfaceContext;
        bool realtime = node.SourceMode == ImageSearchSourceMode.RealtimeScreenshot;
        bool repeat = RepeatImageTest.IsChecked == true;
        const int limitMs = 60_000;
        var deadline = new WaitDeadline(repeat ? limitMs : 0);
        using var timeout = repeat ? new CancellationTokenSource(limitMs) : null;
        using var request = timeout == null ? new CancellationTokenSource() :
            CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        _imageTest = request;
        RepeatImageTest.IsEnabled = false;
        int count = 0;
        void CheckActive()
        {
            if (deadline.Expired) timeout?.Cancel();
            request.Token.ThrowIfCancellationRequested();
        }
        // Do not find our own template on screen.
        if (node.SourceMode == ImageSearchSourceMode.RealtimeScreenshot)
            FindImageThumbnail.Visibility = Visibility.Hidden;
        TestImageButton.Content = "取消测试";
        ImageTestResult.Text = "正在检查识别环境…";
        try
        {
            BitmapSource? source = null;
            string? sourceHash = null;
            do
            {
                CheckActive();
                ImageRecognitionReport? report = null;
                string result = await context.TestImageAsync(node, request.Token, r => report = r);
                CheckActive();
                if (!realtime && report is { Found: true } && (source == null || sourceHash != report.SourceHash))
                {
                    string path = node.SourceImagePath;
                    sourceHash = report.SourceHash;
                    source = null;
                    try
                    {
                        if (sourceHash.Length > 0)
                            source = await Task.Run(() => ReadLocalThumbnail(path, expectedHash: sourceHash), request.Token);
                    }
                    catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or
                        UnauthorizedAccessException or FormatException or System.Runtime.InteropServices.COMException)
                    { /* Show coordinates only when the verified preview cannot be decoded. */ }
                    CheckActive();
                }
                if (!ReferenceEquals(node, _displayed) || IsExecutionFrozen || !IsLoaded) return;
                count++;
                _lastReport = report;
                MatchPreview.Show(report, realtime, source);
                ImageTestResult.Text = (repeat ? $"第 {count} 次 · " : "") + result +
                    (report?.Flat == true ? "\n模板纹理较少，建议缩小范围或包含图标和文字。" : "") +
                    (!realtime && report?.Found == true ? "\n坐标相对源图，非屏幕位置。" : "");
                if (!repeat || report is null || report.TooLarge)
                {
                    if (MatchPreview.IsVisible) MatchPreview.BringIntoView();
                    else ImageTestResult.BringIntoView();
                    break;
                }
                await Task.Delay(300, request.Token);
            } while (IsLoaded && !IsExecutionFrozen && ReferenceEquals(node, _displayed));
        }
        catch (OperationCanceledException) { request.Cancel(); }
        catch (Exception ex)
        {
            if (ReferenceEquals(node, _displayed)) ImageTestResult.Text = $"测试失败：{ex.Message}";
        }
        finally
        {
            _imageTest = null;
            RepeatImageTest.IsEnabled = true;
            if (request.IsCancellationRequested && _displayed is FindImageNodeViewModel)
            {
                UpdateImageControls();
                if (ReferenceEquals(node, _displayed))
                    ImageTestResult.Text = timeout?.IsCancellationRequested == true ? "连续测试已到 60 秒。" : "测试已取消。";
            }
            if (ReferenceEquals(node, _displayed) && !request.IsCancellationRequested &&
                realtime && _lastReport is { Found: true }) LocateImageButton.Visibility = Visibility.Visible;
            UpdateExecutionPreview();
            TestImageButton.Content = ImageTestLabel();
        }
    }

    private void LocateImage_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecutionFrozen || _imageTest is not null || _lastReport is not { Found: true } report ||
            Window.GetWindow(this) is not { } owner) return;
        ImageHitMarker.Clear(owner);
        foreach (var h in report.Hits)
            if (h.Width > 0 && h.Height > 0) _ = new ImageHitMarker(owner, h, h == report.Hits[0]);
    }

    private void UpdateExecutionPreview()
    {
        if (IsExecutionFrozen)
        {
            _sampleRequest?.Cancel();
            _imageTest?.Cancel();
            ClearRecognitionPreview();
            if (Window.GetWindow(this) is { } owner) ImageHitMarker.Clear(owner);
        }
        FindImageThumbnail.Visibility = IsExecutionFrozen ? Visibility.Hidden : Visibility.Visible;
    }
}
