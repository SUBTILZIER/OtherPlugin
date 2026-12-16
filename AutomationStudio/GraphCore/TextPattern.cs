using System.Globalization;
using System.Text;

namespace AutomationStudioWpf.GraphCore;

/// <summary>Template syntax only. Placeholder names are data, never expressions,
/// property paths, or format strings passed directly to the CLR.</summary>
public sealed class TextPattern
{
    public const int MaxLength = 8192;
    public const int MaxArguments = 32;
    public const int MaxName = 48;
    public const int MaxResult = 65_536;
    public const string Initial = "{x}：{y}";
    public const string ImageExample = "找图截图{x}：\n找图坐标{y}";
    public static string Pin(string name) => "arg_" + name;
    public static bool IsName(string text) => text.Length is > 0 and <= MaxName &&
        text.All(c => char.IsLetterOrDigit(c) || c == '_');

    internal static string NextName(IEnumerable<string> used)
    {
        var names = new HashSet<string>(used, StringComparer.Ordinal);
        foreach (var key in new[] { "x", "y", "z" })
            if (!names.Contains(key)) return key;
        for (int i = 4; ; i++)
            if (!names.Contains($"arg{i}")) return $"arg{i}";
    }

    private readonly record struct Part(string Text, string? Name = null, string Format = "");
    private readonly List<Part> _parts = [];
    private readonly List<string> _names = [];
    public IReadOnlyList<string> Names => _names;
    public string? Error { get; private set; }
    private TextPattern() { }

    public static TextPattern Parse(string pattern)
    {
        var result = new TextPattern();
        result.Error = result.Scan(pattern);
        return result;
    }

    private string? Scan(string text)
    {
        if (text.Length > MaxLength) return $"模板最多 {MaxLength} 个字符。";
        var literal = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch is not ('{' or '}')) { literal.Append(ch); continue; }
            if (i + 1 < text.Length && text[i + 1] == ch) { literal.Append(ch); i++; continue; }
            if (ch == '}') return $"第 {i + 1} 个字符多了右花括号。要显示右花括号请写 }}}}。";
            int end = text.IndexOf('}', i + 1);
            if (end < 0) return $"从第 {i + 1} 个字符开始的参数缺少右花括号。";
            string token = text[(i + 1)..end];
            int colon = token.IndexOf(':');
            string name = (colon < 0 ? token : token[..colon]).Trim();
            string format = colon < 0 ? "" : token[(colon + 1)..].Trim();
            if (!IsName(name))
                return $"第 {i + 1} 个字符处的参数名无效。请使用 1～{MaxName} 个字母、汉字、数字或下划线。";
            if (colon >= 0 && !ValidFormat(format))
                return $"「{name}」的格式无效。可用 F2、0.00、D3、P1、X、Y、是|否 或 yyyy-MM-dd HH:mm:ss。";
            if (!_names.Contains(name))
            {
                if (_names.Count >= MaxArguments) return $"最多使用 {MaxArguments} 个不同参数。";
                _names.Add(name);
            }
            if (literal.Length != 0)
            {
                _parts.Add(new(literal.ToString()));
                literal.Clear();
            }
            _parts.Add(new(token, name, format));
            i = end;
        }
        if (literal.Length > 0) _parts.Add(new(literal.ToString()));
        return null;
    }

    public static bool IsDateFormat(string format) => format is
        "yyyy-MM-dd" or "yyyy-MM-dd HH:mm:ss" or "HH:mm:ss" or "HH:mm:ss.fff" or
        "yyyyMMdd" or "yyyyMMdd_HHmmss" or "HHmmss";

    private static bool ValidFormat(string format)
    {
        if (format.Length is 0 or > 64 || format.IndexOfAny(['{', '}', '\r', '\n']) >= 0) return false;
        if (format is "X" or "Y" || IsDateFormat(format)) return true;
        int pipe = format.IndexOf('|');
        if (pipe >= 0) return pipe > 0 && pipe < format.Length - 1 && pipe == format.LastIndexOf('|');
        if (format[0] is 'F' or 'N' or 'P' or 'D')
            return format.Length <= 3 && int.TryParse(format.AsSpan(1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int digits) && digits <= 12;
        int dot = format.IndexOf('.');
        return format.Length <= 13 && (dot < 0
            ? format.All(c => c == '0')
            : dot > 0 && dot < format.Length - 1 && format[..dot].All(c => c == '0')
                && format[(dot + 1)..].All(c => c is '0' or '#'));
    }

    public string Render(Func<string, string, string> resolve)
    {
        if (Error is not null) throw new FormatException(Error);
        var sb = new StringBuilder();
        foreach (var part in _parts)
        {
            string item = part.Name is null ? part.Text : resolve(part.Name, part.Format);
            if (item.Length > MaxResult - sb.Length) throw new FormatException($"格式化文本超过 {MaxResult} 个字符。");
            sb.Append(item);
        }
        return sb.ToString();
    }
}
