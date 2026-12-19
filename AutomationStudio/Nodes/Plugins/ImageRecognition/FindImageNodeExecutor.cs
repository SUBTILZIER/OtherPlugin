using System.Drawing;
using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes.Plugins.ImageRecognition;

public sealed class FindImageNodeExecutor : INodeExecutor
{
    public NodeKind NodeKind => NodeKind.FindImage;

    public NodeExecutionResult Execute(NodeExecutionRequest request) => Execute(request, null);

    internal NodeExecutionResult Execute(NodeExecutionRequest request, Action<ImageRecognitionReport>? report)
    {
        GraphRuntimeNode node = request.Node;
        if (!ImageSearchSources.IsValid(node.ImageSearchSourceMode)) return NodeExecutionResult.Fatal(ImageSearchSources.Error);
        // A miss in a later loop iteration must not reuse the last hit.
        request.Context.Remove(node.Id, "center");
        request.Context.Remove(node.Id, "score");
        request.Context.Remove(node.Id, "matches");
        string rawImagePath;
        if (request.Context.TryResolveStringInput(request.Plan, node, "image_path", out string resolvedImagePath, out bool hasImageConnection))
        {
            rawImagePath = resolvedImagePath;
        }
        else if (hasImageConnection)
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn("找图警告：查找目标输入已连接，但上游没有输出。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：{node.Title} 上游查找目标为空");
        }
        else
        {
            rawImagePath = node.ImagePath ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(rawImagePath))
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn("找图警告：查找目标为空。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：{node.Title} 未设置查找目标");
        }

        string imagePath = ImageAssetStore.Resolve(rawImagePath, request.BaseDirectory);
        request.Context.Set(node.Id, "image_path", imagePath);
        if (!File.Exists(imagePath))
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn($"找图警告：图片不存在：{imagePath}。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：{Path.GetFileName(imagePath)} 不存在");
        }

        string rawSourcePath;
        if (request.Context.TryResolveStringInput(request.Plan, node, "source_image_path", out string resolvedSourcePath, out bool hasSourceConnection))
        {
            rawSourcePath = resolvedSourcePath;
        }
        else if (node.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage && hasSourceConnection)
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn("找图警告：查找源输入已连接，但上游没有输出。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：{node.Title} 上游查找源为空");
        }
        else
        {
            rawSourcePath = node.SourceImagePath ?? string.Empty;
        }

        string sourcePath = node.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage
            ? ImageAssetStore.Resolve(rawSourcePath, request.BaseDirectory)
            : string.Empty;
        if (node.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage &&
            (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)))
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn($"找图警告：查找源不存在：{sourcePath}。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：查找源不存在");
        }

        string scriptPath = Path.Combine(AppContext.BaseDirectory, "Python", "find_image.py");
        node = ImageInputs.Resolve(request.Plan, node, request.Context);
        int threshold = node.SimilarityThresholdPercent;
        if (node.UseFindImageRegion && (node.FindImageRegionWidth <= 0 || node.FindImageRegionHeight <= 0))
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Warn("找图警告：已启用区域，但区域宽高无效。继续执行。");
            return NodeExecutionResult.Warn($"找图未执行：{node.Title} 区域宽高无效");
        }

        string regionLabel = node.UseFindImageRegion
            ? $"区域：({node.FindImageRegionX:0},{node.FindImageRegionY:0},{node.FindImageRegionWidth:0},{node.FindImageRegionHeight:0})"
            : "区域：全屏";
        string sourceLabel = node.ImageSearchSourceMode == ImageSearchSourceMode.RealtimeScreenshot ? "实时截屏" : sourcePath;
        if (report is null) Logger.Info($"找图开始：源={sourceLabel}，目标={imagePath}，相似度阈值：{threshold}%，{regionLabel}");
        var result = request.Adapters.Python.RunJsonScript(
            scriptPath,
            new
            {
                template_path = imagePath,
                preview = report != null && node.ImageSearchSourceMode == ImageSearchSourceMode.ManualImage,
                source_mode = node.ImageSearchSourceMode.ToString(),
                source_image_path = sourcePath,
                threshold_percent = threshold,
                use_region = node.UseFindImageRegion,
                region_x = node.FindImageRegionX,
                region_y = node.FindImageRegionY,
                region_width = node.FindImageRegionWidth,
                region_height = node.FindImageRegionHeight,
                algorithm = node.FindImageAlgorithm.ToString().ToLowerInvariant(),
                multi_scale = node.FindImageMultiScale,
                max_matches = node.FindImageMaxMatches,
            },
            TimeSpan.FromSeconds(30),
            request.CancellationToken);

        if (!result.Success)
        {
            request.Context.Set(node.Id, "result", false);
            string detail = ExtractPythonError(result.Stdout);
            string message = string.IsNullOrWhiteSpace(detail)
                ? result.Message
                : detail;
            Logger.Error($"找图失败：{message}");
            return NodeExecutionResult.Fatal($"执行失败：{message}");
        }

        try
        {
            var data = ImageRecognitionReport.Parse(result.Stdout);
            report?.Invoke(data);
            request.Context.Set(node.Id, "result", data.Found);
            request.Context.Set(node.Id, "score", data.Score * 100);
            request.Context.Set(node.Id, "matches", data.Hits.Select(h => new Point(h.CenterX, h.CenterY)).ToArray());
            if (data.TooLarge) return NodeExecutionResult.Warn(data.Summary);
            if (data.Found)
                request.Context.Set(node.Id, "center", new Point(data.Hits[0].CenterX, data.Hits[0].CenterY));
            if (report is null) Logger.Info($"找图：{data.Summary}");
            return NodeExecutionResult.Ok(data.Summary);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            request.Context.Set(node.Id, "result", false);
            Logger.Error($"找图失败：Python 输出 JSON 无效：{ex.Message}");
            return NodeExecutionResult.Fatal($"执行失败：找图输出 JSON 无效：{ex.Message}");
        }
    }

    private static string ExtractPythonError(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
            return string.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(stdout);
            return doc.RootElement.TryGetProperty("error", out JsonElement error)
                ? error.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }
}
