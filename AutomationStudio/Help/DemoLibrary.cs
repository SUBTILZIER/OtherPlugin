using System.IO;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Help;

/// <summary>The embedded originals never depend on working directory, user filenames or an installed browser.</summary>
internal static class DemoLibrary
{
    public const string RootId = "nodemeow.lessons";
    public static string GroupId(int group) => $"{RootId}.group{group}";

    internal static GraphFileModel Preview(Lesson lesson)
    {
        if (lesson.Unit > 0) return CourseExamples.Build(lesson.Number, preview: true).EventGraphs[0].Graph;
        var graph = lesson.Number < 24
            ? Read(lesson).Manifest.Assets[0].EventGraphs[0].Graph
            : BuildExercise(lesson.Number).EventGraphs[0].Graph;
        LegacyLessonNotes.Apply(lesson.Number, graph);
        return graph;
    }

    private static ImportedProject Read(Lesson lesson)
    {
        using var stream = typeof(DemoLibrary).Assembly.GetManifestResourceStream("NodeMeow.Lessons." + lesson.Key)
            ?? throw new InvalidDataException($"缺少案例资源：{lesson.Title}");
        return ProjectArchive.Read(stream);
    }

    internal static ContentAssetViewModel Reference(Lesson lesson)
    {
        var source = lesson.Number < 24
            ? GraphLibraryMapper.ToContentAssetViewModel(Read(lesson).Manifest.Assets.Single())
            : BuildExercise(lesson.Number, legacy: true);
        source.Name = lesson.Title;
        source.RunSettings = new ScriptRunSettings();
        source.IsScriptEnabled = false;
        return source;
    }

    internal static ContentAssetViewModel Practice(Lesson lesson)
    {
        var asset = Fresh(lesson);
        asset.PracticeKey = lesson.Key;
        asset.Name = "练习 · " + lesson.Title;
        asset.IsDirty = false;
        foreach (var graph in asset.Functions.Concat(asset.EventGraphs)) graph.IsDirty = graph.IsCompileDirty = false;
        return asset;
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

        foreach (var item in source.EventGraphs.Concat(source.Functions))
            LegacyLessonNotes.Apply(lesson.Number, item.Graph);
        source.Name = lesson.Title;
        source.RunSettings = new ScriptRunSettings();
        source.IsScriptEnabled = false;
        return source;
    }

    private static ContentAssetViewModel BuildExercise(int number, bool legacy = false)
    {
        if (number >= Course.FirstId) return CourseExamples.Build(number);
        var asset = new ContentAssetViewModel { Kind = ContentAssetKind.Script };
        var main = GraphStructureNormalizer.CreateMainEventGraph("主事件图");
        asset.EventGraphs.Add(main);
        if (number >= 26)
        {
            main.Graph = new BlueprintExercises().Build(number);
            return asset;
        }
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
        if (number == 24 && !legacy)
        {
            // A locked desktop can deny GetCursorPos. Do not read a missing coordinate.
            var branch = factory.CreateNode(NodeKind.If, 666, 120);
            var fallback = (PrintLogNodeViewModel)factory.CreateNode(NodeKind.PrintLog, 972, 272);
            print.X = 972; print.Y = 28;
            fallback.Message = "未读到坐标，请在可交互的 Windows 桌面上重试。";
            graph.AddNode(branch); graph.AddNode(fallback);
            graph.CreateConnection(action.FindPin("exec_out")!, branch.FindPin("exec_in")!);
            graph.CreateConnection(action.FindPin("result")!, branch.FindPin("condition")!);
            graph.CreateConnection(branch.FindPin("exec_true")!, print.FindPin("exec_in")!);
            graph.CreateConnection(branch.FindPin("exec_false")!, fallback.FindPin("exec_in")!);
        }
        else graph.CreateConnection(action.FindPin("exec_out")!, print.FindPin("exec_in")!);
        if (number == 24) graph.CreateConnection(action.FindPin("position")!, print.FindPin("message")!);
        main.Graph = graph.ExportGraphModel(main.Name);
        return asset;
    }
}
