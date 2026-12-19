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
        private object? EditArray()
        {
            var type = node.ArrayKind ?? PinKind.StringArray;
            if (node.NodeKind == NodeKind.SelectArray)
                return ArrayValue.Require(type, Read(Need<bool>("condition") ? "items" : "other"));
            if (node.NodeKind == NodeKind.MakeArray)
                return ArrayValue.Create(type, spec.Arguments.Select(arg => Read(arg.Name)));
            var data = ArrayValue.Require(type, Read("items"));
            object Item() => ArrayValue.CoerceItem(type, Read("item"));
            switch (node.NodeKind)
            {
                case NodeKind.ArrayLiteral: return data;
                case NodeKind.ArrayFind: return data.IndexOf(Item());
                case NodeKind.ArrayContains: return data.IndexOf(Item()) >= 0;
                case NodeKind.ArraySlice: return data.Slice(Int("start"), Int("count"));
                case NodeKind.ArrayReverse: return data.Edit(list => list.Reverse());
                case NodeKind.ArrayClear: return ArrayValue.Create(type, []);
                case NodeKind.ArrayAppend: return data.Append(ArrayValue.Require(type, Read("other")));
                case NodeKind.ArrayEqual: return data.SameItems(ArrayValue.Require(type, Read("other")));
                case NodeKind.ArrayUnique: return data.DistinctItems();
                case NodeKind.ArraySort: return data.Sorted(Need<bool>("descending"));
                case NodeKind.ArrayShuffle:
                    return context.Samples.Shuffle(node.Id, data, Need<bool>("seeded") ? Int("seed") : null);
                case NodeKind.ArraySwap:
                    {
                        int first = Int("index"), second = Int("second");
                        bool canSwap = data.IsValid(first) && data.IsValid(second);
                        Set("valid", canSwap);
                        return canSwap ? data.Edit(list => (list[first], list[second]) = (list[second], list[first])) : data;
                    }
                case NodeKind.ArrayAddUnique:
                    {
                        var element = Item();
                        int existing = data.IndexOf(element);
                        Set("index", existing < 0 ? data.Count : existing);
                        Set("added", existing < 0);
                        return existing < 0 ? data.Edit(list => list.Add(element)) : data;
                    }
                case NodeKind.ArrayRemoveItem:
                    {
                        var element = Item();
                        var changed = data.Edit(list => list.RemoveAll(v => Equals(v, element)));
                        Set("removed", data.Count - changed.Count);
                        return changed;
                    }
                case NodeKind.ArrayAdd:
                    Set("index", data.Count);
                    return data.Edit(list => list.Add(Item()));
                case NodeKind.ArrayRandom:
                case NodeKind.ArrayGet:
                case NodeKind.ArrayInsert:
                case NodeKind.ArraySet:
                case NodeKind.ArrayRemoveAt:
                    bool random = node.NodeKind == NodeKind.ArrayRandom;
                    int index = random ? context.Samples.Index(node.Id, data, data.Count) : Int("index");
                    if (random) Set("index", index);
                    bool valid = data.IsValid(index) || node.NodeKind == NodeKind.ArrayInsert && index == data.Count;
                    Set("valid", valid);
                    if (node.NodeKind is NodeKind.ArrayRandom or NodeKind.ArrayGet)
                        return valid ? data[index] : null;
                    if (!valid) return data;
                    return data.Edit(list =>
                    {
                        if (node.NodeKind == NodeKind.ArrayRemoveAt) list.RemoveAt(index);
                        else if (node.NodeKind == NodeKind.ArraySet) list[index] = Item();
                        else list.Insert(index, Item());
                    });
            }
            throw new FormatException("未注册的数组操作。");
        }

        private object? ReadArray()
        {
            object data = Read("items");
            int length = data switch
            {
                ArrayValue typed => typed.Count,
                Point[] positions => positions.Length,
                JsonElement { ValueKind: JsonValueKind.Array } json => json.GetArrayLength(),
                _ => throw new FormatException("需要数组或找图坐标集。")
            };
            if (node.NodeKind == NodeKind.ArrayLength) return length;
            if (node.NodeKind == NodeKind.ArrayLastIndex) return length - 1;
            if (node.NodeKind == NodeKind.ArrayIsEmpty) return length == 0;
            object At(int index) => data switch
            {
                ArrayValue typed => typed[index],
                Point[] points => points[index],
                _ => ((JsonElement)data)[index]
            };
            if (node.NodeKind == NodeKind.TextJoin)
            {
                var separator = Text("separator");
                var result = new StringBuilder();
                for (int i = 0; i < length; i++)
                {
                    if (i != 0) Append(result, separator);
                    Append(result, RuntimeContext.FormatValue(At(i)));
                }
                return result.ToString();
            }
            bool random = node.NodeKind is NodeKind.ArrayRandomText or NodeKind.ArrayRandomPoint;
            int index = random ? context.Samples.Index(node.Id, data, length) : Int("index");
            if (random) Set("index", index);
            bool valid = index >= 0 && index < length;
            if (node.NodeKind == NodeKind.ArrayIsValid) return valid;
            if (node.NodeKind is NodeKind.ArrayGetText or NodeKind.ArrayRandomText)
            {
                Set("valid", valid);
                return valid ? RuntimeContext.FormatValue(At(index)) : "";
            }
            Point? point = valid ? PointAt(At(index)) : null;
            Set("valid", point.HasValue);
            return point;
        }
    }
}
