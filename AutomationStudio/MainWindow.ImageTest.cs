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
        if (node.InputPins.Any(p => p.IsData && p.Name != GraphCore.WaitInputs.Threshold && p.HasConnection))
            return "图片由上游节点提供，请使用「试跑一次」检查整条流程。";
        if (string.IsNullOrWhiteSpace(node.ImagePath)) return "请先选择需要识别的目标图片。";
        if (node.SourceMode == ImageSearchSourceMode.ManualImage && string.IsNullOrWhiteSpace(node.SourceImagePath))
            return "请先选择查找源图片。";
        if (node.UseRegion && (node.RegionWidth <= 0 || node.RegionHeight <= 0))
            return "识别区域的宽度和高度必须大于零。";

        var runtime = NodeSerializer.ToRuntimeNode(node);
        bool dynamicThreshold = node.FindPin(GraphCore.WaitInputs.Threshold)?.HasConnection == true;
        if (dynamicThreshold)
        {
            // Only the pure-number preview evaluator is permitted here. Do not
            // execute a producer script, another capture or any downstream action.
            if (NumericSourceBuilder.Source(session.EditorService, node, GraphCore.WaitInputs.Threshold)
                is not NumberNodeViewModel source)
                return "相似度阈值来自运行时数据，请试跑流程。";
            var plan = session.EditorService.BuildExecutionPlan();
            var sample = GraphRuntimeExecutor.PreviewNumbers(plan, source.Id, 1, token).Single();
            if (sample is not (int or double)) return "请连接数值类型的相似度阈值。";
            double value = Convert.ToDouble(sample, System.Globalization.CultureInfo.InvariantCulture);
            if (value is < 1 or > 100) return "相似度阈值需为 1～100 的百分比。";
            runtime = runtime with { SimilarityThresholdPercent = (int)Math.Round(value, MidpointRounding.AwayFromZero) };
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
