using System.Globalization;

namespace AutomationStudioWpf.Graph;

public sealed class GraphParameterDefinition : ObservableObject
{
    private string _name = "NewParam";
    private GraphParameterType _type = GraphParameterType.Boolean;
    private string _defaultValue = DefaultValueForType(GraphParameterType.Boolean);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, string.IsNullOrWhiteSpace(value) ? "NewParam" : value.Trim());
    }

    public GraphParameterType Type
    {
        get => _type;
        set => SetProperty(ref _type, value);
    }

    public string DefaultValue
    {
        get => _defaultValue;
        // Keep the serialized value independent of property assignment order.
        // Numeric/typed parsers trim their own inputs. Text is data, not a name.
        set => SetProperty(ref _defaultValue, value ?? string.Empty);
    }

    public PinKind ToPinKind() => PinFor(Type);

    // Keep one reversible contract for variable pins, functions, events and extraction.
    // Previously serialized Float, Vector3D/4D and ImageAsset still mean text.
    private static readonly IReadOnlyDictionary<GraphParameterType, PinKind> Types =
        new Dictionary<GraphParameterType, PinKind>
        {
            [GraphParameterType.Boolean] = PinKind.Boolean,
            [GraphParameterType.Vector2D] = PinKind.Vector2D,
            [GraphParameterType.Integer] = PinKind.Integer,
            [GraphParameterType.Real] = PinKind.Float,
            [GraphParameterType.String] = PinKind.String,
            [GraphParameterType.Color] = PinKind.Color,
            [GraphParameterType.Rect] = PinKind.Rect,
            [GraphParameterType.Image] = PinKind.Image,
            [GraphParameterType.Window] = PinKind.Window,
            [GraphParameterType.DateTime] = PinKind.DateTime,
            [GraphParameterType.Array] = PinKind.Array,
            [GraphParameterType.StringArray] = PinKind.StringArray,
            [GraphParameterType.IntegerArray] = PinKind.IntegerArray,
            [GraphParameterType.FloatArray] = PinKind.FloatArray,
            [GraphParameterType.BooleanArray] = PinKind.BooleanArray,
            [GraphParameterType.PointArray] = PinKind.PointArray,
            [GraphParameterType.ColorArray] = PinKind.ColorArray,
            [GraphParameterType.RectArray] = PinKind.RectArray,
            [GraphParameterType.ImageArray] = PinKind.ImageArray,
            [GraphParameterType.WindowArray] = PinKind.WindowArray,
            [GraphParameterType.DateTimeArray] = PinKind.DateTimeArray,
        };

    private static readonly IReadOnlyDictionary<PinKind, GraphParameterType> Reverse =
        Types.ToDictionary(pair => pair.Value, pair => pair.Key);

    internal static PinKind PinFor(GraphParameterType type) => Types.GetValueOrDefault(type, PinKind.String);

    internal static GraphParameterType ForPin(PinKind kind) =>
        Reverse.TryGetValue(kind, out var type) ? type :
            throw new InvalidOperationException($"函数边界不支持{VariableBinding.TypeLabel(kind)}引脚。");

    internal static bool UsesVariableParser(PinKind type) =>
        ArrayKinds.IsArray(type) || type is PinKind.Vector2D or PinKind.Rect or PinKind.Color or PinKind.DateTime or PinKind.Image or PinKind.Window;

    public static string Label(GraphParameterType type) => type switch
    {
        GraphParameterType.Boolean => "布尔",
        GraphParameterType.Vector2D => "坐标",
        GraphParameterType.Integer => "整数",
        GraphParameterType.Real => "浮点数",
        GraphParameterType.Float => "浮点文本",
        GraphParameterType.String => "文本",
        GraphParameterType.ImageAsset => "图片路径（旧版文本）",
        GraphParameterType.Vector3D => "三维向量",
        GraphParameterType.Vector4D => "四维向量",
        _ when UsesVariableParser(PinFor(type)) => VariableBinding.TypeLabel(PinFor(type)),
        _ => type.ToString(),
    };

    // Persist native numbers invariantly so a graph moved between PCs
    // keeps the same meaning irrespective of decimal separators.
    internal static bool TryNumber(GraphParameterType type, string raw, out object value)
    {
        if (type == GraphParameterType.Integer &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer))
        {
            value = integer;
            return true;
        }
        if (type == GraphParameterType.Real &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            value = number;
            return true;
        }
        value = 0;
        return false;
    }

    public GraphParameterDefinition Clone() => new()
    {
        Id = Id,
        Name = Name,
        Type = Type,
        DefaultValue = DefaultValue,
    };

    public static string DefaultValueForType(GraphParameterType type) => type switch
    {
        GraphParameterType.Boolean => "False",
        GraphParameterType.Vector2D => "0,0",
        GraphParameterType.Integer => "0",
        GraphParameterType.Real or GraphParameterType.Float => "0.0",
        GraphParameterType.Vector3D => "0,0,0",
        GraphParameterType.Vector4D => "0,0,0,0",
        _ when UsesVariableParser(PinFor(type)) => VariableBinding.Default(PinFor(type)),
        _ => string.Empty,
    };
}
