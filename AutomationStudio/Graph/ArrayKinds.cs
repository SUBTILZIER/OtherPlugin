namespace AutomationStudioWpf.Graph;

/// <summary>Array pin kinds are persisted, not inferred again when opening a graph.
/// Array is the original untyped JSON/match-list contract.</summary>
public static class ArrayKinds
{
    public static IReadOnlyList<PinKind> Typed { get; } =
        [PinKind.StringArray, PinKind.IntegerArray, PinKind.FloatArray, PinKind.BooleanArray, PinKind.PointArray, PinKind.ColorArray,
         PinKind.RectArray, PinKind.ImageArray, PinKind.WindowArray, PinKind.DateTimeArray];

    public static bool IsTyped(PinKind kind) => kind is PinKind.StringArray or PinKind.IntegerArray or
        PinKind.FloatArray or PinKind.BooleanArray or PinKind.PointArray or PinKind.ColorArray or
        PinKind.RectArray or PinKind.ImageArray or PinKind.WindowArray or PinKind.DateTimeArray;
    public static bool IsArray(PinKind kind) => kind == PinKind.Array || IsTyped(kind);

    public static PinKind Element(PinKind kind) => kind switch
    {
        PinKind.StringArray => PinKind.String,
        PinKind.IntegerArray => PinKind.Integer,
        PinKind.FloatArray => PinKind.Float,
        PinKind.BooleanArray => PinKind.Boolean,
        PinKind.PointArray => PinKind.Vector2D,
        PinKind.ColorArray => PinKind.Color,
        PinKind.DateTimeArray => PinKind.DateTime,
        PinKind.WindowArray => PinKind.Window,
        PinKind.ImageArray => PinKind.Image,
        PinKind.RectArray => PinKind.Rect,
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
        PinKind.DateTime => PinKind.DateTimeArray,
        PinKind.Window => PinKind.WindowArray,
        PinKind.Image => PinKind.ImageArray,
        PinKind.Rect => PinKind.RectArray,
        _ => PinKind.Array,
    };

    public static string Sample(PinKind kind) => kind switch
    {
        PinKind.IntegerArray => "[120, 250, 500]",
        PinKind.FloatArray => "[0.1, 0.25, 1.5]",
        PinKind.BooleanArray => "[true, false, true]",
        PinKind.PointArray => "[[320,180], [640,360]]",
        PinKind.ColorArray => "[\"#4FA3FF\", \"#62DFBC\"]",
        PinKind.RectArray => "[[10,20,320,240],[-80,40,80,50]]",
        PinKind.WindowArray => "[\"notepad.exe\",\"explorer.exe\"]",
        PinKind.ImageArray => "[\"button.png\",\"icon.png\"]",
        PinKind.DateTimeArray => "[\"2026-01-02T12:00:00Z\",\"2026-01-02T14:30:00Z\"]",
        PinKind.StringArray => "[\"青松\", \"远山\", \"微雨\"]",
        _ => "[1, \"文本\", true]",
    };

    // TextSplit and FindImage predate typed arrays. Their wire IDs must stay
    // readable, but unlike a legacy JSON variable their element type is known.
    internal static PinKind Contract(NodeKind? source, string name, PinKind stored) =>
        (source,name,stored) switch
        {
            (NodeKind.FindImage, "matches", PinKind.Array) => PinKind.PointArray,
            (NodeKind.TextSplit, "value", PinKind.Array) => PinKind.StringArray,
            _ => stored
        };
    internal static PinKind Contract(PinViewModel pin) => pin.IsInput ? pin.Kind :
        Contract(pin.Owner.NodeKind,pin.Name,pin.Kind);

    internal static PinKind Hint(PinViewModel output) => output.Kind == PinKind.Array ? output.Owner.NodeKind switch
    {
        NodeKind.GetVariable when output.Owner is VariableNodeViewModel variable => variable.ArrayHint,
        _ => Contract(output)
    } : output.Kind;
}
