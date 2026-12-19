using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Runtime;

internal static partial class ValueToolEvaluator
{
    private sealed partial class Evaluation
    {
        private object? TextOperation()
        {
            switch (node.NodeKind)
            {
                case NodeKind.TextIsBlank: return string.IsNullOrWhiteSpace(Text());
                case NodeKind.TextNotContains: return !Text().Contains(Text("search"), Comparison());
                case NodeKind.TextReverse:
                    {
                        string s = Text();
                        var starts = StringInfo.ParseCombiningCharacters(s);
                        var reversed = new StringBuilder(s.Length);
                        for (int i = starts.Length - 1, end = s.Length; i >= 0; end = starts[i--])
                            reversed.Append(s, starts[i], end - starts[i]);
                        return reversed.ToString();
                    }
                case NodeKind.TextLeftPad:
                case NodeKind.TextRightPad:
                    {
                        string s = Text(), pad = Text("pad", true);
                        if (new StringInfo(pad).LengthInTextElements != 1) throw new FormatException("填充字符应恰好为一个可见字符。");
                        int count = Int("width") - new StringInfo(s).LengthInTextElements;
                        if (count <= 0) return s;
                        CheckLength(s.Length + (long)count * pad.Length);
                        string padding = string.Concat(Enumerable.Repeat(pad, count));
                        return node.NodeKind == NodeKind.TextLeftPad ? padding + s : s + padding;
                    }
                case NodeKind.TextSplitPair:
                    {
                        string s = Text(), sep = Text("separator", true);
                        int i = Need<bool>("last") ? s.LastIndexOf(sep, Comparison()) : s.IndexOf(sep, Comparison());
                        Set("found", i >= 0);
                        Set("left", i < 0 ? s : s[..i]);
                        Set("right", i < 0 ? "" : s[(i + sep.Length)..]);
                        return null;
                    }
                case NodeKind.FileExists: return File.Exists(Text("path"));
                case NodeKind.DirectoryExists: return Directory.Exists(Text("path"));
                case NodeKind.FormatText: return TextFormatter.Evaluate(plan, node, context);
                case NodeKind.TextLiteral: return Text();
                case NodeKind.SelectText: return Text(Need<bool>("condition") ? "a" : "b");
                case NodeKind.TextIsEmpty: return Text().Length == 0;
                case NodeKind.TextContains: return Text().Contains(Text("search"), Comparison());
                case NodeKind.TextStartsWith: return Text().StartsWith(Text("search"), Comparison());
                case NodeKind.TextEndsWith: return Text().EndsWith(Text("search"), Comparison());
                case NodeKind.TextFind:
                    {
                        var text = Text();
                        int index = text.IndexOf(Text("search"), Comparison());
                        if (index <= 0) return index;
                        // A match can begin inside one visible character (LF
                        // in CRLF, a combining mark or a joined emoji). Find
                        // its containing element in the original string; the
                        // truncated prefix has different grapheme boundaries.
                        var elements = StringInfo.GetTextElementEnumerator(text);
                        int element = -1;
                        while (elements.MoveNext() && elements.ElementIndex <= index)
                            element++;
                        return element;
                    }
                case NodeKind.TextReplace: return Replace(Text(), Text("search", true), Text("replacement"), Comparison());
                case NodeKind.TextTrim: return Text().Trim();
                case NodeKind.TextUpper: return Text().ToUpperInvariant();
                case NodeKind.TextLower: return Text().ToLowerInvariant();
                case NodeKind.TextLength: return new StringInfo(Text()).LengthInTextElements;
                case NodeKind.TextLeft:
                case NodeKind.TextRight:
                case NodeKind.TextMid:
                    {
                        var text = new StringInfo(Text());
                        int size = text.LengthInTextElements;
                        int count = Math.Min(Int("count"), size);
                        int start = node.NodeKind switch
                        {
                            NodeKind.TextMid => Int("start"),
                            NodeKind.TextRight => size - count,
                            _ => 0,
                        };
                        return start >= size || count == 0 ? "" : text.SubstringByTextElements(start, Math.Min(count, size - start));
                    }
                case NodeKind.TextBetween:
                    {
                        string text = Text(), left = Text("left", true), right = Text("right", true);
                        int start = text.IndexOf(left, StringComparison.Ordinal);
                        int end = start < 0 ? -1 : text.IndexOf(right, start + left.Length, StringComparison.Ordinal);
                        Set("found", end >= 0);
                        return end < 0 ? "" : text[(start + left.Length)..end];
                    }
                case NodeKind.TextSplit:
                    {
                        var items = Text().Split(Text("separator", true), MaxItems + 1, StringSplitOptions.None);
                        if (items.Length > MaxItems) throw new FormatException($"拆分结果超过 {MaxItems} 项。");
                        return JsonSerializer.SerializeToElement(items, ArrayJson);
                    }
                case NodeKind.TextIsNumeric:
                case NodeKind.TextToFloat:
                    {
                        bool valid = double.TryParse(Text(), NumberStyles.Float, Culture, out double parsed) && double.IsFinite(parsed);
                        if (node.NodeKind == NodeKind.TextIsNumeric) return valid;
                        Set("valid", valid);
                        return valid ? parsed : 0d;
                    }
                case NodeKind.TextToInt:
                    {
                        bool valid = int.TryParse(Text(), NumberStyles.Integer, Culture, out int parsed);
                        Set("valid", valid);
                        return valid ? parsed : 0;
                    }
                case NodeKind.FileName:
                    return Need<bool>("extension") ? Path.GetFileName(Text("path")) : Path.GetFileNameWithoutExtension(Text("path"));
                case NodeKind.PathExtension:
                    {
                        string ext = Path.GetExtension(Text("path"));
                        return Need<bool>("dot") ? ext : ext.TrimStart('.');
                    }
                case NodeKind.DirectoryName: return Path.GetDirectoryName(Text("path")) ?? "";
                case NodeKind.CombinePath:
                    {
                        string file = Text("file");
                        if (Path.IsPathRooted(file)) throw new FormatException("第二个输入应为相对路径。");
                        return Path.Combine(Text("folder"), file);
                    }
                default: throw new FormatException("未注册的数据运算。");
            }
        }
    }
}
