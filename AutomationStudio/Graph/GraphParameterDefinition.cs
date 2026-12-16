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
        set => SetProperty(ref _defaultValue, value.Trim());
    }

    public PinKind ToPinKind() => PinFor(Type);

    internal static PinKind PinFor(GraphParameterType type) => type switch
    {
        GraphParameterType.Boolean => PinKind.Boolean,
        GraphParameterType.Vector2D => PinKind.Vector2D,
        GraphParameterType.Integer => PinKind.Integer,
        GraphParameterType.Real => PinKind.Float,
        GraphParameterType.Array => PinKind.Array,
        GraphParameterType.StringArray => PinKind.StringArray,
        GraphParameterType.IntegerArray => PinKind.IntegerArray,
        GraphParameterType.FloatArray => PinKind.FloatArray,
        GraphParameterType.BooleanArray => PinKind.BooleanArray,
        GraphParameterType.PointArray => PinKind.PointArray,
        GraphParameterType.ColorArray => PinKind.ColorArray,
        _ => PinKind.String,
    };

    public static string Label(GraphParameterType type) => type switch
    {
        GraphParameterType.Boolean => "布尔",
        GraphParameterType.Vector2D => "坐标",
        GraphParameterType.Integer => "整数",
        GraphParameterType.Real => "浮点数",
        GraphParameterType.Float => "浮点文本",
        GraphParameterType.String => "文本",
        GraphParameterType.ImageAsset => "图片路径",
        GraphParameterType.Vector3D => "三维向量",
        GraphParameterType.Vector4D => "四维向量",
        _ when ArrayKinds.IsArray(PinFor(type)) => VariableBinding.TypeLabel(PinFor(type)),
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
        _ when ArrayKinds.IsArray(PinFor(type)) => "[]",
        _ => string.Empty,
    };
}
