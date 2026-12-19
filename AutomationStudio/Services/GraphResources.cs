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

    // Both the resource checker and the packager include dormant/disabled
    // calls, as their stored dependencies can become active during editing.
    internal static HashSet<string> ReferencedGraphs(ContentAssetViewModel script,
        ILookup<string, GraphCallEdge> edges, bool requireResolved)
    {
        var pending = new Queue<string>(script.EventGraphs.Concat(script.Functions).Select(g => g.Id));
        var graphs = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out string? graph))
        {
            if (!graphs.Add(graph)) continue;
            foreach (var edge in edges[graph])
            {
                if (!string.IsNullOrEmpty(edge.TargetGraphId)) pending.Enqueue(edge.TargetGraphId);
                else if (requireResolved)
                    throw new InvalidDataException($"存在未解析的调用：{edge.TargetId}，请先编译。");
            }
        }
        return graphs;
    }

    private static VariableBinding? ImageDeclaration(GraphFileModel graph, GraphFileModel? main, VariableBinding read)
    {
        var declaration = read.Scope == VariableScope.Script && main?.Variables is { } script
            ? VariableDefinitions.Find(script, read) : null;
        if (declaration == null && graph.Variables is { } own)
            declaration = VariableDefinitions.Find(own, read);
        return declaration?.Type == read.Type ? declaration : null;
    }

    // GET retains its original default so a copied subgraph with no declaration
    // still works. Inside a script the live slot wins, even if its image is empty.
    // Only rewrite detached project DTOs, never the editor or a SET input.
    internal static bool BindImageReads(ContentAssetModel root, IEnumerable<GraphLibraryItem> graphs)
    {
        var main = root.EventGraphs.FirstOrDefault(g => (g.EntryRole ?? g.Graph.EntryRole) == GraphEntryRole.MainEvent)
            ?? root.EventGraphs.FirstOrDefault();
        bool changed = false;
        foreach (var item in graphs)
        foreach (var node in item.Graph.Nodes)
        {
            if (node.Variable is not { Type: PinKind.Image or PinKind.ImageArray } read ||
                NodeDescriptorCatalog.FromTypeKey(node.NodeTypeKey) != NodeKind.GetVariable) continue;
            var definition = ImageDeclaration(item.Graph, main?.Graph, read);
            if (definition == null || definition.Literal == read.Literal) continue;
            node.Variable = read with { Literal = definition.Literal };
            changed = true;
        }
        return changed;
    }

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
        => EnumerateImages(graph, includeWiredDefaults, includeInactiveSources: false);

    private static IEnumerable<ImageReference> EnumerateImages(GraphFileModel graph, bool includeWiredDefaults,
        bool includeInactiveSources, Func<VariableBinding, bool>? declared = null)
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
                if ((IsManual(find ? n.ImageSearchSourceMode : n.Text2) || includeInactiveSources) &&
                    (!sourceWired || includeWiredDefaults && !string.IsNullOrWhiteSpace(source)))
                    yield return new(n, "源图片", source,
                        path => { if (find) n.SourceImagePath = path; else n.Text3 = path; }, sourceWired);
            }
            if (n.Variable is { Type: PinKind.Image or PinKind.ImageArray, Literal.Length: > 0 } v &&
                (kind != NodeKind.GetVariable || declared?.Invoke(v) != true))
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
        // Importing or saving under another name loses the original JSON's
        // directory. Resolve editable backups as well, even if a wire or the
        // current source mode temporarily hides them.
        foreach (var item in EnumerateImages(graph, includeWiredDefaults: true, includeInactiveSources: true))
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

    internal static List<GraphValidationIssue> Inspect(IEnumerable<ContentAssetViewModel> assets, string directory) =>
        InspectSnapshots(assets.ToArray(), directory).Issues;

    internal static (int Count, List<GraphValidationIssue> Issues) InspectSnapshots(
        IReadOnlyCollection<ContentAssetViewModel> assets, string directory)
    {
        int count = 0;
        var issues = new List<GraphValidationIssue>();
        var inherited = SharedDeclarations(assets);
        foreach (var asset in assets)
        {
            var main = asset.EventGraphs.FirstOrDefault(g => g.EntryRole == GraphEntryRole.MainEvent)?.Graph;
            foreach (var item in asset.EventGraphs.Concat(asset.Functions)) InspectGraph(asset, item, main);
        }
        return (count, issues);

        void InspectGraph(ContentAssetViewModel asset, GraphListItemViewModel item, GraphFileModel? main)
        {
            // The declaration is checked separately. A shared library's GET
            // still needs its fallback if even one caller supplies no value.
            bool Declared(VariableBinding read) => ImageDeclaration(item.Graph, main, read) != null ||
                inherited.TryGetValue(item.Id, out var callers) && callers.All(root =>
                    ImageDeclaration(item.Graph, root, read) != null);
            foreach (var reference in EnumerateImages(item.Graph, true, false, Declared))
            {
                count++;
                Check(reference.Node, reference.Label, reference.Path, true, reference.WiredDefault);
            }
            foreach (var program in item.Graph.Nodes.Where(n => n.NodeTypeKey == "start_program" &&
                !string.IsNullOrWhiteSpace(n.ProgramPath)))
                Check(program, "外部程序", program.ProgramPath!, false);

            void Check(NodeFileModel node, string label, string value, bool image, bool backup = false)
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
                    if (backup) label += "（已连线备用图，打包时需要）";
                    issues.Add(new(node.Disabled || backup ? GraphValidationSeverity.Warning : GraphValidationSeverity.Error,
                        $"{node.Title} · {label}：{ex.Message}")
                        { AssetId = asset.Id, GraphId = item.Id, NodeId = node.Id });
                }
            }
        }
    }

    private static Dictionary<string, List<GraphFileModel?>> SharedDeclarations(IReadOnlyCollection<ContentAssetViewModel> assets)
    {
        var result = new Dictionary<string, List<GraphFileModel?>>(StringComparer.Ordinal);
        var readers = assets.Where(a => a.Kind == ContentAssetKind.FunctionLibrary)
            .SelectMany(a => a.Functions).Where(g => g.Graph.Nodes.Any(n => n.Variable is
                { Scope: VariableScope.Script, Type: PinKind.Image or PinKind.ImageArray } &&
                NodeDescriptorCatalog.FromTypeKey(n.NodeTypeKey) == NodeKind.GetVariable))
            .Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        if (readers.Count == 0) return result;
        var edges = GraphWorkspaceReadModel.Create(assets).DependencyIndex.CallEdges.ToLookup(e => e.SourceGraphId);
        foreach (var script in assets.Where(a => a.Kind == ContentAssetKind.Script))
        {
            var main = script.EventGraphs.FirstOrDefault(g => g.EntryRole == GraphEntryRole.MainEvent)?.Graph;
            foreach (string id in ReferencedGraphs(script, edges, requireResolved: false))
            {
                if (!readers.Contains(id)) continue;
                if (!result.TryGetValue(id, out var callers)) result.Add(id, callers = []);
                callers.Add(main);
            }
        }
        return result;
    }
}
