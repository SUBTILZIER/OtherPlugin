using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Nodes.Common;
using AutomationStudioWpf.Nodes.Core;
using AutomationStudioWpf.Nodes.Debug;
using AutomationStudioWpf.Nodes.Input.Keyboard;
using AutomationStudioWpf.Nodes.Input.Mouse;
using AutomationStudioWpf.Nodes.Plugins.ImageRecognition;
using AutomationStudioWpf.Nodes.System.Window;
using AutomationStudioWpf.Runtime;

namespace AutomationStudioWpf.Nodes;

public sealed class NodeRegistry
{
    private readonly Dictionary<NodeKind, INodeExecutor> _executors;
    private readonly Dictionary<NodeKind, INodeDefinition> _definitions;

    private NodeRegistry(IEnumerable<INodeExecutor> executors, IEnumerable<INodeDefinition> definitions)
    {
        _executors = executors.ToDictionary(e => e.NodeKind);
        _definitions = definitions.ToDictionary(d => d.NodeKind);
    }

    public IReadOnlyCollection<INodeDefinition> Definitions => _definitions.Values;

    public static NodeRegistry CreateDefault()
    {
        return new NodeRegistry(
        [
            new DelayNodeExecutor(),
            new MouseClickNodeExecutor(),
            new MouseMoveNodeExecutor(),
            new ScrollWheelNodeExecutor(),
            new KeyboardNodeExecutor(),
            new KeyChordNodeExecutor(),
            new StartProgramNodeExecutor(),
            new SelectWindowNodeExecutor(),
            new PrintLogNodeExecutor(),
            new FindImageNodeExecutor(),
            new SetVariableNodeExecutor(),
            new CommonNodeExecutor(NodeKind.GetMousePosition),
            new CommonNodeExecutor(NodeKind.WaitImage),
            new CommonNodeExecutor(NodeKind.WaitImageDisappear),
            new CommonNodeExecutor(NodeKind.WaitWindow),
            new CommonNodeExecutor(NodeKind.CloseWindow),
            new CommonNodeExecutor(NodeKind.WindowExists),
            new CommonNodeExecutor(NodeKind.GetForegroundWindow),
            new CommonNodeExecutor(NodeKind.SaveScreenshot),
            new CommonNodeExecutor(NodeKind.ShowMessage),
        ],
        CreateDefaultDefinitions());
    }

    public bool TryGetExecutor(NodeKind kind, out INodeExecutor executor) => _executors.TryGetValue(kind, out executor!);

    public bool TryGetDefinition(NodeKind kind, out INodeDefinition definition) => _definitions.TryGetValue(kind, out definition!);

    private static IReadOnlyList<INodeDefinition> CreateDefaultDefinitions()
    {
        return NodeDescriptorCatalog.All
            .Select(descriptor =>
            {
                NodePresentationDescriptor presentation = NodePresentationCatalog.Get(descriptor.Kind);
                IReadOnlyList<NodePinDefinition> pins = descriptor.Pins
                    .Select(pin => new NodePinDefinition(pin.Name, pin.Label, pin.Kind, pin.Direction))
                    .ToList();
                var numeric = NumericCatalog.Find(descriptor.Kind);
                var tool = ValueToolCatalog.Find(descriptor.Kind);
                string hint = NodeGuide.Explain(descriptor.Kind);
                return (INodeDefinition)new NodeDefinition(
                    descriptor.Kind,
                    descriptor.TypeKey,
                    presentation.DisplayName,
                    presentation.Category,
                    pins,
                    BuildSearchTags(descriptor.Kind, descriptor.TypeKey, presentation.Category, pins),
                    IterationCatalog.IsControl(descriptor.Kind) ? descriptor.TypeKey :
                        numeric?.TypeKey ?? tool?.TypeKey ?? InspectorSchemaKey(presentation.InspectorKind),
                    defaultValues: numeric?.Arguments.ToDictionary(a => a.Name, a =>
                        a.Initial.ToString(global::System.Globalization.CultureInfo.InvariantCulture))
                        ?? tool?.Arguments.ToDictionary(a => a.Name, a => a.Initial)
                        ?? FlowCatalog.Find(descriptor.Kind)?.Defaults()
                        ?? (descriptor.Kind == NodeKind.ForRange ? IterationCatalog.RangeInputs.ToDictionary(a => a.Name, a =>
                            a.Initial.ToString(global::System.Globalization.CultureInfo.InvariantCulture)) : null),
                    validationHints: new Dictionary<string, string> { ["description"] = hint },
                    traits: descriptor.Traits,
                    canCreate: descriptor.CanCreate,
                    canDelete: descriptor.CanDelete,
                    runtimeSupport: descriptor.RuntimeSupport,
                    previewSupport: descriptor.PreviewSupport,
                    hasSerializer: descriptor.HasSerializer);
            })
            .ToList();
    }

    private static IReadOnlyList<string> BuildSearchTags(NodeKind kind, string typeKey, string category, IReadOnlyList<NodePinDefinition> pins)
    {
        return
        [
            kind.ToString(),
            typeKey,
            .. typeKey.Split('_', StringSplitOptions.RemoveEmptyEntries),
            category,
            .. category.Split('/', StringSplitOptions.RemoveEmptyEntries),
            .. pins.Select(pin => pin.Name),
            .. pins.Select(pin => pin.Label),
            .. IterationCatalog.Tags(kind),
            .. FlowCatalog.Find(kind)?.Keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [],
            .. kind switch
            {
                NodeKind.Increment => new[] { "++", "加一", "自增", "increment" },
                NodeKind.Decrement => new[] { "--", "减一", "自减", "decrement" },
                NodeKind.BooleanAnd => new[] { "&&", "与", "逻辑与", "and" },
                NodeKind.BooleanOr => new[] { "||", "或", "逻辑或", "or" },
                NodeKind.BooleanNot => new[] { "!", "非", "逻辑非", "not" },
                NodeKind.If => new[] { "if", "branch", "判断", "条件" },
                NodeKind.WaitImage => new[] { "等待图片出现", "等待找图", "wait image" },
                NodeKind.WaitImageDisappear => new[] { "等待图片消失", "wait disappear" },
                _ => global::System.Array.Empty<string>()
            },
            .. NumericCatalog.Find(kind)?.Aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [],
            .. ValueToolCatalog.Find(kind)?.Aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [],
        ];
    }

    private static string InspectorSchemaKey(NodeInspectorKind kind) => kind switch
    {
        NodeInspectorKind.FindImage => "find_image",
        NodeInspectorKind.MouseClick => "mouse_click",
        NodeInspectorKind.MouseMove => "mouse_move",
        NodeInspectorKind.Keyboard => "keyboard",
        NodeInspectorKind.ScrollWheel => "scroll_wheel",
        NodeInspectorKind.Delay => "delay",
        NodeInspectorKind.If => "if",
        NodeInspectorKind.ForLoop => "for_loop",
        NodeInspectorKind.WhileLoop => "while_loop",
        NodeInspectorKind.ToDo => "todo",
        NodeInspectorKind.StartProgram => "start_program",
        NodeInspectorKind.SelectWindow => "select_window",
        NodeInspectorKind.ParameterizedEntry => "parameterized_entry",
        NodeInspectorKind.Callable => "callable",
        _ => "common",
    };
}
