using System.IO;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Help;

/// <summary>The embedded originals never depend on working directory, user filenames or an installed browser.</summary>
internal static class DemoLibrary
{
    public const string RootId = "nodemeow.lessons";
    private const string ArchiveId = RootId + ".legacy";
    public static string GroupId(int group) => $"{RootId}.group{group}";

    internal static GraphFileModel Preview(Lesson lesson)
    {
        if (lesson.Number >= 24) return BuildExercise(lesson.Number).EventGraphs[0].Graph;
        return Read(lesson).Manifest.Assets[0].EventGraphs[0].Graph;
    }

    private static ImportedProject Read(Lesson lesson)
    {
        using var stream = typeof(DemoLibrary).Assembly.GetManifestResourceStream("NodeMeow.Lessons." + lesson.Key)
            ?? throw new InvalidDataException($"缺少案例资源：{lesson.Title}");
        return ProjectArchive.Read(stream);
    }

    internal static ContentAssetViewModel Fresh(Lesson lesson)
    {
        ContentAssetViewModel source;
        if (lesson.Number < 24)
        {
            var package = Read(lesson);
            source = ProjectArchive.Materialize(package, [], null).RootClones.Single();
        }
        else source = BuildExercise(lesson.Number);

        source.Name = lesson.Title;
        source.RunSettings = new ScriptRunSettings();
        source.IsScriptEnabled = false;
        return source;
    }

    private static ContentAssetViewModel BuildExercise(int number)
    {
        var asset = new ContentAssetViewModel { Kind = ContentAssetKind.Script };
        var main = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        asset.EventGraphs.Add(main);
        var graph = new GraphEditorService();
        var factory = new NodeFactory();
        var start = factory.CreateStartNode(30, 120);
        var print = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 694, 120);
        NodeBaseViewModel action;
        if (number == 24)
            action = factory.CreateNode(NodeKind.GetMousePosition, 314, 120);
        else
        {
            var function = GraphStructureNormalizer.CreateFunctionGraph("问候");
            asset.Functions.Add(function);
            var body = new GraphEditorService();
            var entry = new FunctionEntryNodeViewModel("entry") { X = 30, Y = 80 };
            var message = new PrintLogNodeViewModel("message") { X = 380, Y = 80, Message = "来自函数" };
            var ret = new FunctionReturnNodeViewModel("return") { X = 680, Y = 80 };
            body.AddNode(entry); body.AddNode(message); body.AddNode(ret);
            body.CreateConnection(entry.FindPin("exec_out")!, message.FindPin("exec_in")!);
            body.CreateConnection(message.FindPin("exec_out")!, ret.FindPin("exec_in")!);
            function.Graph = body.ExportGraphModel(function.Name, GraphAssetKind.Function);
            action = factory.CreateFunctionCallNode(function.Id, function.Name, [], [], 308, 120);
            print.Message = "返回主图";
        }
        graph.AddNode(start); graph.AddNode(action); graph.AddNode(print);
        graph.CreateConnection(start.FindPin("exec_out")!, action.FindPin("exec_in")!);
        graph.CreateConnection(action.FindPin("exec_out")!, print.FindPin("exec_in")!);
        if (number == 24) graph.CreateConnection(action.FindPin("position")!, print.FindPin("message")!);
        main.Graph = graph.ExportGraphModel(main.Name);
        return asset;
    }

    private static ContentAssetViewModel Folder(string id, string name, string? parent = null) =>
        new() { Kind = ContentAssetKind.Folder, Id = id, Name = name, ParentFolderId = parent };

    // Add missing IDs in one batch. Never overwrite an edited lesson, or adopt a user folder by name.
    internal static List<ContentAssetViewModel> Missing(IEnumerable<ContentAssetViewModel> current)
    {
        var assets = current.ToList();
        var ids = assets.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var result = new List<ContentAssetViewModel>();
        void Add(ContentAssetViewModel item)
        {
            if (!ids.Add(item.Id)) return;
            string name = item.Name;
            int suffix = 1;
            while (assets.Any(a => a.ParentFolderId == item.ParentFolderId &&
                string.Equals(a.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                item.Name = $"{name}（内置 {suffix++}）";
            result.Add(item);
            assets.Add(item);
        }
        Add(Folder(RootId, "演示案例"));
        for (int i = 0; i < Lessons.Groups.Length; i++)
            Add(Folder(GroupId(i), $"{i + 1:00} · {Lessons.Groups[i]}", RootId));
        foreach (var lesson in Lessons.All.Where(l => !ids.Contains(l.AssetId)))
        {
            var model = GraphLibraryMapper.ToContentAssetModel(Fresh(lesson));
            model.Id = lesson.AssetId;
            model.ParentFolderId = GroupId(lesson.Group);
            Add(GraphLibraryMapper.ToContentAssetViewModel(model));
        }
        return result;
    }

    // These are not shipped originals. Only regroup known legacy layouts; preserve IDs, contents and references.
    internal static int ArchiveLegacy(ICollection<ContentAssetViewModel> assets, string libraryPath)
    {
        if (assets.Any(x => x.Id == ArchiveId)) return 0;
        var candidates = assets.Where(a => a.ParentFolderId is null && !a.IsEditing && !a.IsDirty).ToArray();
        static string Signature(ContentAssetViewModel a) => string.Join(",", a.EventGraphs.Concat(a.Functions)
            .SelectMany(g => g.Graph.Nodes).Select(n => n.NodeTypeKey));
        var move = candidates.Where(a => a.Kind == ContentAssetKind.Script && (a.Name, Signature(a)) is
            ("屏幕找图1", "start,find_image,print_log,string_concat,mouse_move") or
            ("条件判断示例1", "start,delay,if,print_log,print_log")).ToList();
        var demo = candidates.FirstOrDefault(a => a.Name == "演示脚本" && a.Kind == ContentAssetKind.Script &&
            Signature(a) == "start,function_call,function_call,multi_thread,function_call,print_log,function_entry,function_return,print_log");
        var library = candidates.FirstOrDefault(a => a.Name == "演示函数库" && a.Kind == ContentAssetKind.FunctionLibrary &&
            Signature(a) == "function_entry,function_return,get_mouse_position,string_concat,print_log");
        if (demo != null && library != null && library.Functions.Count == 1 &&
            demo.EventGraphs.Any(g => g.Graph.Nodes.Any(node => node.FunctionId == library.Functions[0].Id)))
        {
            move.Add(library);
            move.Add(demo);
        }
        if (move.Count == 0 || !File.Exists(libraryPath)) return 0;
        string backup = libraryPath + ".pre-1.6.0.bak";
        if (!File.Exists(backup)) File.Copy(libraryPath, backup);
        assets.Add(Folder(ArchiveId, "旧版保留", RootId));
        foreach (var item in move) item.ParentFolderId = ArchiveId;
        return move.Count;
    }
}
