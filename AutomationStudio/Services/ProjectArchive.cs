using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

internal sealed record ProjectManifest(string Format, string RootId, List<ContentAssetModel> Assets)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<GraphLibraryItem> Graphs => Assets.SelectMany(a => a.EventGraphs.Concat(a.Functions));
    // Review and writing must use exactly the same list, including defaults
    // that become visible again when a user disconnects a manual image pin.
    public IEnumerable<ImageReference> References() =>
        Graphs.SelectMany(g => GraphResources.Images(g.Graph, includeWiredDefaults: true));
}

internal sealed record ImportedProject(ProjectManifest Manifest, Dictionary<string, byte[]> Images);

/// <summary>Projects carry one script, referenced function graphs, and named
/// image data only. Archive entry names are never passed to an extraction API.</summary>
internal static class ProjectArchive
{
    private const string Format = "AutomationStudio.Project/1";
    private const int MaxJson = 16 * 1024 * 1024;
    private const int MaxBytes = 128 * 1024 * 1024;
    private const int MaxFiles = 256;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 64, IgnoreReadOnlyProperties = true };

    public static ProjectManifest Create(IReadOnlyCollection<ContentAssetViewModel> assets, ContentAssetViewModel script)
    {
        if (script.Kind != ContentAssetKind.Script || !assets.Contains(script))
            throw new InvalidOperationException("请选择需要导出的脚本。");
        var index = GraphWorkspaceReadModel.Create(assets).DependencyIndex;
        var edges = index.CallEdges.ToLookup(e => e.SourceGraphId);
        var graphs = GraphResources.ReferencedGraphs(script, edges, requireResolved: true);
        var root = GraphLibraryMapper.ToContentAssetModel(script);
        root.RunSettings = script.SettingsForTransfer();
        var models = new List<ContentAssetModel> { root };
        foreach (var source in assets.Where(a => a.Kind == ContentAssetKind.FunctionLibrary && a.Functions.Any(g => graphs.Contains(g.Id))))
        {
            var library = GraphLibraryMapper.ToContentAssetModel(source);
            library.Functions.RemoveAll(g => !graphs.Contains(g.Id));
            library.EventGraphs.Clear();
            models.Add(library);
        }
        foreach (var model in models)
        {
            model.ParentFolderId = null;
            model.IsScriptEnabled = false;
        }
        var manifest = new ProjectManifest(Format, script.Id, models);
        PrepareManifest(manifest);
        GraphResources.BindImageReads(root, manifest.Graphs);
        return manifest;
    }

    public static int Write(string path, ProjectManifest project, string directory)
    {
        var manifest = JsonSerializer.Deserialize<ProjectManifest>(JsonSerializer.SerializeToUtf8Bytes(project, Json), Json)!;
        PrepareManifest(manifest);
        GraphResources.BindImageReads(manifest.Assets[0], manifest.Graphs);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        foreach (var entry in manifest.References())
        {
            if (string.IsNullOrWhiteSpace(entry.Path)) continue;
            if (!mapped.TryGetValue(entry.Path, out var uri))
            {
                string source = GraphResources.LocalFile(entry.Path, directory);
                using var input = File.OpenRead(source);
                var bytes = ReadBounded(input, input.Length, ImageAssetStore.MaxAssetBytes);
                string extension = Path.GetExtension(source);
                VerifySignature(bytes, extension);
                uri = ImageAssetStore.Identify(bytes, extension);
                if (entry.Path.StartsWith(ImageAssetStore.Prefix, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Path.Equals(uri, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"图片已被替换：{entry.Node.Title}");
                if (files.TryAdd(uri, bytes)) size += bytes.Length;
                if (files.Count > MaxFiles || size > MaxBytes)
                    throw new InvalidDataException("项目包图片超过 256 张或 128 MB。");
                mapped.Add(entry.Path, uri);
            }
            entry.Replace(uri);
        }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        if (data.Length > MaxJson) throw new InvalidDataException("项目图表超过 16 MB。");
        string destination = Path.GetFullPath(path);
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var output = zip.CreateEntry("project.json", CompressionLevel.Optimal).Open()) output.Write(data);
                foreach (var (uri, bytes) in files)
                {
                    using var output = zip.CreateEntry("Images/" + uri[ImageAssetStore.Prefix.Length..], CompressionLevel.Fastest).Open();
                    output.Write(bytes);
                }
            }
            _ = Read(temp);
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
        return files.Count;
    }

    public static ImportedProject Read(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    internal static ImportedProject Read(Stream file)
    {
        if (file.Length > MaxBytes + MaxJson + 1024 * 1024) throw new InvalidDataException("项目包超过大小限制。");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is 0 or > MaxFiles + 1 || zip.GetEntry("project.json") is not { } header)
            throw new InvalidDataException("项目清单缺失或文件数量超限。");
        using var input = header.Open();
        var manifest = JsonSerializer.Deserialize<ProjectManifest>(ReadBounded(input, header.Length, MaxJson), Json);
        PrepareManifest(manifest);
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long size = 0;
        foreach (var item in zip.Entries)
        {
            if (item == header) continue;
            if (!item.FullName.StartsWith("Images/", StringComparison.Ordinal))
                throw new InvalidDataException("项目包包含未知条目。");
            string uri = ImageAssetStore.Prefix + item.FullName[7..];
            if (!ImageAssetStore.TryGetName(uri, out var name) || images.ContainsKey(uri) || item.Length > MaxBytes - size)
                throw new InvalidDataException("图片路径异常、重复或超过容量。");
            using var image = item.Open();
            var bytes = ReadBounded(image, item.Length, ImageAssetStore.MaxAssetBytes);
            string extension = Path.GetExtension(name);
            VerifySignature(bytes, extension);
            if (ImageAssetStore.Identify(bytes, extension) != uri) throw new InvalidDataException("图片校验失败。");
            images.Add(uri, bytes);
            size += bytes.Length;
        }
        var references = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in manifest!.References())
        {
            if (string.IsNullOrWhiteSpace(reference.Path)) continue;
            // Older projects did not package wired defaults. Never resolve a
            // foreign local path against this computer when disconnecting a pin.
            if (reference.WiredDefault && !images.ContainsKey(reference.Path))
            {
                reference.Replace("");
                continue;
            }
            references.Add(reference.Path);
        }
        if (!references.SetEquals(images.Keys)) throw new InvalidDataException("项目包含缺失、多余或外部引用的图片。");
        // Validate old packages against their original reference set first.
        // Only then drop superseded GET backups which nothing else uses.
        if (GraphResources.BindImageReads(manifest.Assets[0], manifest.Graphs))
        {
            references = manifest.References().Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
            foreach (string unused in images.Keys.Where(k => !references.Contains(k)).ToArray()) images.Remove(unused);
        }
        return new(manifest, images);
    }

    public static AssetCloneResult Materialize(ImportedProject project,
        IReadOnlyCollection<ContentAssetViewModel> workspace, string? folder)
    {
        var source = project.Manifest.Assets.Select(GraphLibraryMapper.ToContentAssetViewModel).ToList();
        var cloned = new AssetCloneService().CloneTree(source, source, folder);
        var used = workspace.Where(a => a.ParentFolderId == folder).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < cloned.RootClones.Count; i++)
        {
            var target = cloned.RootClones[i];
            string baseName = source[i].Name;
            string name = baseName;
            int suffix = 1;
            while (!used.Add(name)) name = $"{baseName}_{++suffix}";
            target.Name = name;
            target.ParentFolderId = folder;
            target.IsScriptEnabled = false;
            target.IsDirty = true;
        }
        // Resolve every call against only the package, not an unrelated user function.
        var read = GraphWorkspaceReadModel.Create(cloned.AllClones);
        if (read.Snapshot.HasErrors || read.DependencyIndex.CallEdges.Any(e => e.TargetGraphId is null))
            throw new InvalidDataException("项目包含重复编号或缺失的函数、事件。");
        var builder = new GraphRuntimePlanBuilder();
        foreach (var graph in read.Snapshot.Assets.SelectMany(a => a.Graphs))
        {
            var plan = builder.Build(graph);
            if (!plan.Success) throw new InvalidDataException($"项目图表「{graph.Name}」包含无效节点或连接。");
        }
        foreach (var (uri, bytes) in project.Images)
            ImageAssetStore.Store(bytes, Path.GetExtension(uri));
        return cloned;
    }

    private static void PrepareManifest(ProjectManifest? manifest)
    {
        if (manifest is not { Format: Format, Assets.Count: > 0 and <= 128 } ||
            manifest.Assets.Any(a => a is null || a.EventGraphs is null || a.Functions is null ||
                string.IsNullOrWhiteSpace(a.Name) || a.Name.Length > 256 || a.Name.Any(char.IsControl)) ||
            manifest.Assets[0].Kind != ContentAssetKind.Script || manifest.Assets[0].Id != manifest.RootId ||
            manifest.Assets.Skip(1).Any(a => a.Kind != ContentAssetKind.FunctionLibrary) ||
            manifest.Assets.Select(a => a.Id).Distinct().Count() != manifest.Assets.Count ||
            manifest.Assets.Any(a => string.IsNullOrWhiteSpace(a.Id) || a.ParentFolderId is not null))
            throw new InvalidDataException("不支持此项目格式或资产结构无效。");
        var graphs = manifest.Graphs.ToList();
        if (graphs.Count is 0 or > 2048 || graphs.Any(g => g?.Graph?.Nodes is null || g.Graph.Connections is null ||
            g.Graph.Nodes.Any(n => n is null || n.Parameters is null || n.InputParameters is null || n.OutputParameters is null ||
                n.VariadicInputCount > 1024 || !double.IsFinite(n.X) || !double.IsFinite(n.Y)) ||
            g.Graph.Connections.Any(c => c is null)) || graphs.Select(g => g.Id).Distinct().Count() != graphs.Count ||
            graphs.Sum(g => (long)g.Graph.Nodes.Count) > 20000)
            throw new InvalidDataException("图表数量、编号或节点数量异常。");
        foreach (var item in graphs)
        {
            var nodes = item.Graph.Nodes;
            if (string.IsNullOrWhiteSpace(item.Id) || nodes.Select(n => n.Id).Distinct().Count() != nodes.Count ||
                nodes.Any(n => string.IsNullOrWhiteSpace(n.Id) ||
                    !NodeDescriptorCatalog.TryFromTypeKey(n.NodeTypeKey, out var kind) ||
                    !NodeDescriptorCatalog.Get(kind).HasSerializer))
                throw new InvalidDataException($"不支持的节点或重复编号：{item.Name}");
            GraphResources.ClearInactiveProjectSources(item.Graph);
        }
    }

    private static byte[] ReadBounded(Stream input, long length, int max)
    {
        if (length <= 0 || length > max) throw new InvalidDataException("文件为空或超过项目包容量限制。");
        byte[] data = new byte[(int)length];
        input.ReadExactly(data);
        if (input.ReadByte() != -1) throw new InvalidDataException("文件长度与清单不一致。");
        return data;
    }

    private static void VerifySignature(ReadOnlySpan<byte> data, string extension)
    {
        bool ok = extension.ToLowerInvariant() switch
        {
            ".png" => data.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]),
            ".jpg" or ".jpeg" => data.StartsWith((ReadOnlySpan<byte>)[255, 216, 255]),
            ".bmp" => data.StartsWith("BM"u8),
            _ => false,
        };
        if (!ok) throw new InvalidDataException("图片格式与扩展名不符，仅支持 PNG、JPEG、BMP。");
    }
}
