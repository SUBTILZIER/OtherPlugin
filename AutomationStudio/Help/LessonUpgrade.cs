using System.IO;
using System.Text.Json;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Help;

/// <summary>1.6.0 wrote shipped lessons into the user's library. Only remove byte-equivalent
/// templates from the working copy. Unexpected data is always retained; no destructive save at startup.</summary>
internal static class LessonUpgrade
{
    internal static int Separate(ICollection<ContentAssetViewModel> assets, string? libraryPath,
        IReadOnlySet<string>? pending = null)
    {
        if (!assets.Any(a => a.Id.StartsWith(DemoLibrary.RootId, StringComparison.Ordinal))) return 0;
        var removable = new HashSet<ContentAssetViewModel>();
        var targets = assets.SelectMany(a => a.Functions.Concat(a.EventGraphs)
            .SelectMany(g => g.Graph.Nodes).Where(n => !string.IsNullOrEmpty(n.FunctionId))
            .Select(n => (a.Id, function: n.FunctionId!))).ToLookup(t => t.function, t => t.Id, StringComparer.Ordinal);
        // Only the original 1.6 catalog could have been materialized on startup.
        foreach (var lesson in Lessons.All.Where(l => l.Number < 26))
        {
            if (pending?.Contains(lesson.AssetId) == true) continue;
            var item = assets.FirstOrDefault(a => a.Id == lesson.AssetId);
            if (item is not { Kind: ContentAssetKind.Script, IsScriptEnabled: false } ||
                item.Name != lesson.Title || item.ParentFolderId != DemoLibrary.GroupId(lesson.Group) ||
                item.Functions.Any(f => targets[f.Id].Any(id => id != item.Id))) continue;
            if (Identity(item) == Identity(DemoLibrary.Reference(lesson))) removable.Add(item);
        }

        bool Empty(ContentAssetViewModel folder) => folder.IsFolder && folder.Functions.Count == 0 &&
            folder.EventGraphs.Count == 0 && assets.All(a => a.ParentFolderId != folder.Id || removable.Contains(a));
        // Only discard the old, empty, system-created shell. Never classify
        // personal graphs by name or structure, even if they resemble old examples.
        var archive = assets.FirstOrDefault(a => a.Id == DemoLibrary.RootId + ".legacy" &&
            a.Name == "旧版保留" && (a.ParentFolderId is null || a.ParentFolderId == DemoLibrary.RootId));
        if (archive is not null && Empty(archive)) removable.Add(archive);

        for (int i = 0; i < Lessons.Groups.Length; i++)
        {
            var group = assets.FirstOrDefault(a => a.Id == DemoLibrary.GroupId(i));
            if (group != null && group.Name == $"{i + 1:00} · {Lessons.Groups[i]}" &&
                group.ParentFolderId == DemoLibrary.RootId && Empty(group)) removable.Add(group);
        }
        var root = assets.FirstOrDefault(a => a.Id == DemoLibrary.RootId && a.ParentFolderId is null &&
            a.IsFolder && a.Name == "演示案例");
        if (root != null && Empty(root)) removable.Add(root);
        if (removable.Count == 0 && root == null) return 0;
        if (libraryPath != null && File.Exists(libraryPath))
        {
            string backup = libraryPath + ".pre-1.6.1.bak";
            if (!File.Exists(backup)) File.Copy(libraryPath, backup);
        }
        foreach (var item in removable) assets.Remove(item);
        if (root != null && !removable.Contains(root))
        {
            string name = "旧版演示与练习";
            int suffix = 1;
            while (assets.Any(a => a.ParentFolderId == null && a.Name == name))
                name = $"旧版演示与练习 {++suffix}";
            root.Name = name;
        }
        return removable.Count(a => !a.IsFolder);
    }

    // Imported examples received new asset/graph IDs, and local calls point to those IDs.
    // Keep everything else, including edits to layout, defaults, triggers, names and annotations.
    private static string Identity(ContentAssetViewModel asset)
    {
        var dto = GraphLibraryMapper.ToContentAssetModel(asset);
        dto.Id = "";
        dto.ParentFolderId = null;
        var graphs = dto.EventGraphs.Concat(dto.Functions).ToList();
        var map = graphs.Select((g,i) => (g.Id, value: i.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(p => p.Id, p => p.value, StringComparer.Ordinal);
        foreach (var graph in graphs)
        {
            graph.Id = map[graph.Id];
            foreach (var node in graph.Graph.Nodes)
                if (node.FunctionId != null && map.TryGetValue(node.FunctionId, out var id)) node.FunctionId = id;
        }
        return JsonSerializer.Serialize(dto);
    }
}
