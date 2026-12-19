using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Services;

internal static class ArrayPinInference
{
    internal static PinKind? Kind(NodeBaseViewModel? node) => node switch
    {
        ValueToolNodeViewModel value => value.ArrayKind,
        IterationNodeViewModel each => each.ArrayKind,
        _ => null
    };

    internal static bool Editable(NodeBaseViewModel node) => node switch
    {
        ValueToolNodeViewModel t => t.CanChangeArrayType,
        IterationNodeViewModel n => n.CanChangeArrayType,
        _ => false
    };

    internal static bool HasDefaults(NodeBaseViewModel node) => node switch
    {
        ValueToolNodeViewModel t => t.HasArrayDefaults,
        IterationNodeViewModel n => n.Items != "[]",
        _ => false
    };

    internal static void Apply(NodeBaseViewModel node, PinKind kind)
    {
        if (node is IterationNodeViewModel loop) loop.ChangeArrayType(kind);
        if (node is ValueToolNodeViewModel tool) tool.ChangeArrayType(kind);
    }

    private static bool Depends(PinViewModel pin) => pin.Owner switch
    {
        ValueToolNodeViewModel { ArrayKind: not null } t => t.IsTypeDependent(pin),
        IterationNodeViewModel { IsEach: true } => pin.Name is "item" or "items",
        _ => false
    };

    // Only pristine, still unconnected array tools may infer their element type.
    // Never discard a manually entered list, a typed pin, or an existing link.
    private static bool Infer(PinViewModel pin, PinViewModel peer, out PinKind next)
    {
        next = PinKind.Array;
        if (!Depends(pin) || Kind(pin.Owner) != PinKind.StringArray || !Editable(pin.Owner) ||
            HasDefaults(pin.Owner) || peer.IsExecution) return false;
        if (ArrayKinds.IsTyped(pin.Kind)) next = ArrayKinds.Hint(peer);
        else if (!ArrayKinds.IsArray(peer.Kind)) next = ArrayKinds.FromElement(peer.Kind);
        return ArrayKinds.IsTyped(next) && next != PinKind.StringArray;
    }

    internal static bool CanInfer(PinViewModel from, PinViewModel to) =>
        Infer(to, from, out _) || Infer(from, to, out _);

    internal static void InferForConnection(PinViewModel from, PinViewModel to)
    {
        if (Infer(to, from, out var target)) Apply(to.Owner, target);
        else if (Infer(from, to, out var source)) Apply(from.Owner, source);
    }

    internal static PinKind SuggestedType(NodeKind kind, PinViewModel pin)
    {
        if (kind != NodeKind.ForEachLoop && !ArrayToolCatalog.Supports(kind)) return PinKind.Array;
        if (ArrayKinds.IsArray(pin.Kind)) return ArrayKinds.Hint(pin);
        bool hasElement = pin.IsOutput
            ? kind is NodeKind.MakeArray or NodeKind.ArrayAdd or NodeKind.ArraySet or NodeKind.ArrayInsert
                or NodeKind.ArrayFind or NodeKind.ArrayContains or NodeKind.ArrayAddUnique or NodeKind.ArrayRemoveItem
            : kind is NodeKind.ArrayGet or NodeKind.ArrayRandom or NodeKind.ForEachLoop;
        return hasElement ? ArrayKinds.FromElement(pin.Kind) : PinKind.Array;
    }
}
