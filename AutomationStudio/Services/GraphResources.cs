using System.IO;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

internal sealed record ImageReference(NodeFileModel Node, string Label, string Path, Action<string> Replace,
    bool WiredDefault = false);

internal static class GraphResources
{
    private static bool IsManual(string? mode) =>
        ImageSearchSources.Parse(mode) == ImageSearchSourceMode.ManualImage;

    // Only call on a detached project DTO. An inactive mode has no source
    // input. A connected manual input, however, still owns its editable default.
    internal static void ClearInactiveProjectSources(GraphFileModel graph)
    {
        foreach (var node in graph.Nodes)
        {
            switch (NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey))
            {
                case NodeKind.FindImage when !IsManual(node.ImageSearchSourceMode):
                    node.SourceImagePath = null;
                    break;
                case NodeKind.WaitImage or NodeKind.WaitImageDisappear when !IsManual(node.Text2):
                    node.Text3 = null;
                    break;
            }
        }
    }

    // Enumerate only fields whose semantics are images, never arbitrary text,
    // program paths, or files created by a running script.
    internal static IEnumerable<ImageReference> Images(GraphFileModel graph, bool includeWiredDefaults = false)
    {
        if (graph.Variables is { } declarations)
        {
            for (int i = 0; i < declarations.Count; i++)
            {
                if (declarations[i] is not { Type: PinKind.Image or PinKind.ImageArray, Literal.Length: > 0 } declaration) continue;
                var owner = graph.Nodes.FirstOrDefault(n => n.Variable is { } b && VariableDefinitions.Same(b, declaration))
                    ?? new NodeFileModel { Title = declaration.Name };
                int index = i;
                foreach (var image in ImageValues(owner, $"变量 {declaration.Name} 初始图片", declaration.Type,
                    declaration.Literal, path => declarations[index] = declaration with { Literal = path }))
                    yield return image;
            }
        }
        var connected = graph.Connections.Select(w => (w.TargetNodeId, w.TargetPinName)).ToHashSet();
        foreach (var n in graph.Nodes)
        {
            var kind = NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey);
            if (kind is NodeKind.FindImage or NodeKind.WaitImage or NodeKind.WaitImageDisappear)
            {
                bool find = kind == NodeKind.FindImage;
                bool targetWired = connected.Contains((n.Id, "image_path"));
                string target = (find ? n.ImagePath : n.Text) ?? "";
                if (!targetWired || includeWiredDefaults && !string.IsNullOrWhiteSpace(target))
                    yield return new(n, "目标图片", target,
                        path => { if (find) n.ImagePath = path; else n.Text = path; }, targetWired);
                bool sourceWired = connected.Contains((n.Id, "source_image_path"));
                string source = (find ? n.SourceImagePath : n.Text3) ?? "";
                if (IsManual(find ? n.ImageSearchSourceMode : n.Text2) &&
                    (!sourceWired || includeWiredDefaults && !string.IsNullOrWhiteSpace(source)))
                    yield return new(n, "源图片", source,
                        path => { if (find) n.SourceImagePath = path; else n.Text3 = path; }, sourceWired);
            }
            if (n.Variable is { Type: PinKind.Image or PinKind.ImageArray, Literal.Length: > 0 } v)
                foreach (var image in ImageValues(n, "图片变量", v.Type, v.Literal, path => n.Variable = v with { Literal = path }))
                    yield return image;

            foreach (var parameter in n.Parameters.Concat(n.InputParameters).Concat(n.OutputParameters)
                .Where(p => p.Type is GraphParameterType.ImageAsset or GraphParameterType.Image or GraphParameterType.ImageArray))
                foreach (var image in ImageValues(n, $"参数 {parameter.Name}", GraphParameterDefinition.PinFor(parameter.Type),
                             parameter.DefaultValue, path => parameter.DefaultValue = path))
                    yield return image;

            if (n.ValueInputs is not { } fields || kind is null ||
                n.ArrayKind != PinKind.ImageArray && kind != NodeKind.SelectImage) continue;
            var tool = ValueToolCatalog.Find(kind.Value, n.ArrayKind, fields.Count);
            foreach (var key in fields.Keys.ToArray())
            {
                PinKind? type = kind == NodeKind.ForEachLoop && key == "items" ? PinKind.ImageArray :
                    tool?.Arguments.FirstOrDefault(p => p.Name == key)?.Kind;
                if (type is not (PinKind.Image or PinKind.ImageArray)) continue;
                string prefix = kind == NodeKind.SelectImage ? "选择图片 " : "数组 ";
                foreach (var image in ImageValues(n, prefix + key, type.Value, fields[key], path => fields[key] = path))
                    yield return image;
            }
        }
    }

    private static IEnumerable<ImageReference> ImageValues(NodeFileModel node, string label,
        PinKind kind, string? value, Action<string> replace)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        if (kind != PinKind.ImageArray)
        {
            yield return new(node, label, value, replace);
            yield break;
        }

        var parsed = ArrayValue.Parse(kind, value);
        string[] paths = Enumerable.Range(0, parsed.Count).Select(i => (string)parsed[i]).ToArray();
        for (int i = 0; i < paths.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(paths[i])) continue;
            int index = i;
            yield return new(node, $"{label}[{i}]", paths[i], path =>
            {
                paths[index] = path;
                replace(ArrayValue.Create(kind, paths).ToString());
            });
        }
    }

    internal static void ResolveImportedPaths(GraphFileModel graph, string source)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(source))!;
        foreach (var item in Images(graph))
            if (!string.IsNullOrWhiteSpace(item.Path) && !Path.IsPathRooted(item.Path) &&
                !item.Path.StartsWith(ImageAssetStore.Prefix, StringComparison.OrdinalIgnoreCase))
                item.Replace(Path.GetFullPath(item.Path, folder));
    }

    internal static string LocalFile(string value, string directory)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("尚未设置。");
        var path = ImageAssetStore.Resolve(value, directory);
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            !Path.IsPathFullyQualified(path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException("仅检查本机固定磁盘上的文件。");
        var file = new FileInfo(path);
        for (var parent = file.Directory; parent is not null; parent = parent.Parent)
            if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("目录存在重定向。");
        if (!file.Exists) throw new FileNotFoundException($"找不到 {file.Name}");
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("不读取重定向文件。");
        return file.FullName;
    }

    internal static List<GraphValidationIssue> Inspect(IEnumerable<ContentAssetViewModel> assets, string directory)
    {
        var issues = new List<GraphValidationIssue>();
        foreach (var asset in assets)
        foreach (var item in asset.EventGraphs.Concat(asset.Functions))
        {
            foreach (var reference in Images(item.Graph))
                Check(reference.Node, reference.Label, reference.Path, true);
            foreach (var program in item.Graph.Nodes.Where(n => n.NodeTypeKey == "start_program" &&
                !string.IsNullOrWhiteSpace(n.ProgramPath)))
                Check(program, "外部程序", program.ProgramPath!, false);

            void Check(NodeFileModel node, string label, string value, bool image)
            {
                try
                {
                    var path = LocalFile(value, directory);
                    if (image)
                    {
                        if (new FileInfo(path).Length is 0 or > ImageAssetStore.MaxAssetBytes)
                            throw new InvalidDataException("图片为空或超过项目包 32 MB 单图限制。");
                        if (ImageAssetStore.TryGetName(value, out _) && ImageAssetStore.Identify(
                             File.ReadAllBytes(path), Path.GetExtension(path)) != value)
                            throw new InvalidDataException("资源内容与标识不一致。");
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                    NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    issues.Add(new(node.Disabled ? GraphValidationSeverity.Warning : GraphValidationSeverity.Error,
                        $"{node.Title} · {label}：{ex.Message}")
                        { AssetId = asset.Id, GraphId = item.Id, NodeId = node.Id });
                }
            }
        }
        return issues;
    }
}
