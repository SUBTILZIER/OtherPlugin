using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes.Plugins.ImageRecognition;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    internal async Task<string> TestImageAsync(EditorSessionViewModel session, FindImageNodeViewModel node, CancellationToken token,
        Action<ImageRecognitionReport>? onReport = null)
    {
        if (IsExecuting || _isClosing || !session.Nodes.Contains(node)) return "请在编辑模式下测试。";
        if (!ImageSearchSources.IsValid(node.SourceMode)) return ImageSearchSources.Error;
        if (node.InputPins.Any(p => p.IsData && p.Name is not (GraphCore.WaitInputs.Threshold or GraphCore.WaitInputs.Region) && p.HasConnection))
            return "图片由上游节点提供，请使用「试跑一次」检查整条流程。";
        if (string.IsNullOrWhiteSpace(node.ImagePath)) return "请先选择需要识别的目标图片。";
        if (node.SourceMode == ImageSearchSourceMode.ManualImage && string.IsNullOrWhiteSpace(node.SourceImagePath))
            return "请先选择查找源图片。";
        bool dynamicRegion = node.FindPin(GraphCore.WaitInputs.Region)?.HasConnection == true;
        if (!dynamicRegion && node.UseRegion && (node.RegionWidth <= 0 || node.RegionHeight <= 0))
            return "识别区域的宽度和高度必须大于零。";

        var runtime = NodeSerializer.ToRuntimeNode(node);
        bool dynamicThreshold = node.FindPin(GraphCore.WaitInputs.Threshold)?.HasConnection == true;
        if (dynamicThreshold || dynamicRegion)
        {
            // Use the same script declarations as value, numeric and loop
            // previews. A function GET can still hold an older fallback.
            if (session.Surface is not { } surface || !ReferenceEquals(surface.Session, session))
                return "编辑会话已关闭。";
            var plan = surface.PreviewPlan();
            try { runtime = await Task.Run(() => GraphRuntimeExecutor.PreviewImageInputs(plan,node.Id,token),token); }
            catch (Exception e) when (e is InvalidOperationException or PureNodeEvaluationException or FormatException)
            { return e.Message; }
        }
        string? graphPath = session.EditorService.CurrentGraphPath;
        string directory = string.IsNullOrEmpty(graphPath) ? Environment.CurrentDirectory :
            Path.GetDirectoryName(graphPath) ?? Environment.CurrentDirectory;
        if (!await _pythonEnvironmentService.EnsureReadyAsync(new Progress<string>(SetStatus), token))
            return "识别环境尚未就绪，请检查运行组件。";
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle, token);
        token.ThrowIfCancellationRequested();
        if (_isClosing || IsExecuting || !session.Nodes.Contains(node)) return "测试已取消。";

        // A one-node plan deliberately cannot execute any downstream action.
        ImageRecognitionReport? report = null;
        string summary = await Task.Run(() =>
        {
            using var context = new RuntimeContext();
            var request = new NodeExecutionRequest(new GraphExecutionPlan([runtime], []), runtime, context,
                directory, _runtimeAdapters, token);
            var watch = Stopwatch.StartNew();
            var result = new FindImageNodeExecutor().Execute(request, value => report = value);
            token.ThrowIfCancellationRequested();
            string threshold = dynamicThreshold ? $"  ·  阈值 {runtime.SimilarityThresholdPercent}%" : "";
            return $"{result.Message}{threshold}  ·  {watch.Elapsed.TotalMilliseconds:0} ms";
        }, token);
        token.ThrowIfCancellationRequested();
        if (!_isClosing && report is not null) onReport?.Invoke(report);
        if (!_isClosing) SetStatus(summary);
        return summary;
    }
}
