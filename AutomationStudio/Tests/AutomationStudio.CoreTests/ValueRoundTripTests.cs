using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ValueRoundTripTests
{
    [TestMethod]
    [DataRow("汉字中文", "中", 2, "中")]
    [DataRow("A\r\nB", "\n", 1, "\r\n")]
    [DataRow("A\r\nB", "B", 2, "B")]
    [DataRow("e\u0301", "\u0301", 0, "e\u0301")]
    [DataRow("汉👩‍💻字", "💻", 1, "👩‍💻")]
    [DataRow("汉👩‍💻字", "字", 2, "字")]
    [DataRow("汉👩‍💻字", "甲", -1, "")]
    public void FindAndMidUseTheSameTextElements(string text, string part, int index, string expected)
    {
        var g = new BlueprintGraph();
        var find = g.Tool(TextFind, text, part);
        Assert.AreEqual(index, g.Sample(find)["value"]);
        if (index < 0) return;
        var mid = g.Tool(TextMid, text, "0", "1");
        g.Link(find, mid, "value", "start");
        Assert.AreEqual(expected, g.Sample(mid)["value"]);
        var print = g.Print(g.Start, "");
        g.Link(mid, print, "value", "message");
        g.Run(expected);
    }

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("sv-SE")]
    [DataRow("ar-SA")]
    public void CoordinatesAndRectangleRowsArePortableAcrossCultures(string name)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            var g = new BlueprintGraph();
            var text = g.Tool(PointToText, "-12,-34");
            var point = g.Tool(TextToPoint);
            g.Link(text, point, "value", "text");
            var parsed = g.Sample(point);
            Assert.AreEqual(true, parsed["valid"]);
            Assert.AreEqual(new System.Drawing.Point(-12, -34), parsed["value"]);
            var print = g.Print(g.Start, "");
            g.Link(point, print, "value", "message");
            g.Run("(-12, -34)");

            var rect = ArrayValue.Parse(PinKind.RectArray, "[[-10,-20,3,4]]");
            var row = ArrayValue.RowText(rect[0]);
            Assert.AreEqual("-10,-20,3,4", row);
            Assert.IsTrue(rect.SameItems(ArrayValue.FromRows(PinKind.RectArray, [row])));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
