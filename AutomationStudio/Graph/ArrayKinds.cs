namespace AutomationStudioWpf.Graph;

/// <summary>Array pin kinds are persisted, not inferred again when opening a graph.
/// Array is the original untyped JSON/match-list contract.</summary>
public static class ArrayKinds
{
    public static IReadOnlyList<PinKind> Typed { get; } =
        [PinKind.StringArray, PinKind.IntegerArray, PinKind.FloatArray, PinKind.BooleanArray, PinKind.PointArray, PinKind.ColorArray];

    public static bool IsTyped(PinKind kind) => kind is PinKind.StringArray or PinKind.IntegerArray or
        PinKind.FloatArray or PinKind.BooleanArray or PinKind.PointArray or PinKind.ColorArray;
    public static bool IsArray(PinKind kind) => kind == PinKind.Array || IsTyped(kind);

    public static PinKind Element(PinKind kind) => kind switch
    {
        PinKind.StringArray => PinKind.String,
        PinKind.IntegerArray => PinKind.Integer,
        PinKind.FloatArray => PinKind.Float,
        PinKind.BooleanArray => PinKind.Boolean,
        PinKind.PointArray => PinKind.Vector2D,
        PinKind.ColorArray => PinKind.Color,
        _ => throw new ArgumentException("请先选择数组元素类型。")
    };

    public static PinKind FromElement(PinKind element) => element switch
    {
        PinKind.String => PinKind.StringArray,
        PinKind.Integer => PinKind.IntegerArray,
        PinKind.Float => PinKind.FloatArray,
        PinKind.Boolean => PinKind.BooleanArray,
        PinKind.Vector2D => PinKind.PointArray,
        PinKind.Color => PinKind.ColorArray,
        _ => PinKind.Array,
    };

    public static string Sample(PinKind kind) => kind switch
    {
        PinKind.IntegerArray => "[120, 250, 500]",
        PinKind.FloatArray => "[0.1, 0.25, 1.5]",
        PinKind.BooleanArray => "[true, false, true]",
        PinKind.PointArray => "[[320,180], [640,360]]",
        PinKind.ColorArray => "[\"#4FA3FF\", \"#62DFBC\"]",
        PinKind.StringArray => "[\"青松\", \"远山\", \"微雨\"]",
        _ => "[1, \"文本\", true]",
    };

    internal static PinKind Hint(PinViewModel output) => output.Kind == PinKind.Array ? output.Owner.NodeKind switch
    {
        NodeKind.FindImage when output.Name == "matches" => PinKind.PointArray,
        NodeKind.TextSplit => PinKind.StringArray,
        NodeKind.GetVariable when output.Owner is VariableNodeViewModel variable => variable.ArrayHint,
        _ => PinKind.Array
    } : output.Kind;
}
