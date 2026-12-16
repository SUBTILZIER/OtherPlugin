using System.Text.Json.Serialization;
using System.Windows;

namespace AutomationStudioWpf.Graph;

/// <summary>Pure editor geometry in graph coordinates. Membership follows containment,
/// not a single group ID on the node: nested frames can share any number of nodes.</summary>
public sealed record GraphCommentFrame(string Id, string Text, double X, double Y, double Width, double Height,
    int Tone = 0, bool MoveContents = true)
{
    // A null paint follows the theme's preset. Custom RGB is independent of fill opacity.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomColor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FillOpacityPercent { get; init; }

    public const double MinWidth = 162;
    public const double MinHeight = 80;
    public const double Header = 34;
    [JsonIgnore] public Rect Bounds => new(X, Y, Width, Height);

    internal GraphCommentFrame WithBounds(Rect r) => this with { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
    internal GraphCommentFrame Offset(Vector delta) => this with { X = X + delta.X, Y = Y + delta.Y };
    internal bool Includes(NodeBaseViewModel n) => Bounds.Contains(new Rect(n.X, n.Y, n.Width, n.Height));
    internal bool Includes(GraphCommentFrame other) => Id != other.Id && Bounds != other.Bounds && Bounds.Contains(other.Bounds);
    internal bool Valid => !string.IsNullOrWhiteSpace(Id) && double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(Width) && double.IsFinite(Height) && Width >= MinWidth && Height >= MinHeight;
}
