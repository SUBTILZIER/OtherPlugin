using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Graph;

public static class NodeTraits
{
    internal static bool IsRandomSource(NodeKind kind) =>
        NumericCatalog.Find(kind)?.Randomized == true ||
        kind is NodeKind.RandomBoolean or NodeKind.ArrayRandom or NodeKind.ArrayRandomText
            or NodeKind.ArrayRandomPoint or NodeKind.ArrayShuffle;

    public static bool IsPure(NodeKind kind) =>
        NodeDescriptorCatalog.TryGet(kind, out var descriptor) && descriptor.IsPure;

    public static bool HasExecutionPins(NodeKind kind) =>
        NodeDescriptorCatalog.TryGet(kind, out var descriptor) && descriptor.HasExecutionPins;

    public static bool ShouldAssignNodeNumber(NodeKind kind) =>
        NodeDescriptorCatalog.TryGet(kind, out var descriptor) && descriptor.ShouldAssignNumber;

    public static bool IsToDoTarget(NodeKind kind) =>
        NodeDescriptorCatalog.TryGet(kind, out var descriptor) && descriptor.IsToDoTarget;
}
