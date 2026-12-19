using System.Globalization;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class NumericDisplayTests
{
    private static string Format(object value, string format) => TextFormatter.Format("x", value, format);

    [TestMethod]
    [DataRow(2.5, 0, "3")]
    [DataRow(-2.5, 0, "-3")]
    [DataRow(1.25, 1, "1.3")]
    [DataRow(-1.25, 1, "-1.3")]
    [DataRow(1.125, 2, "1.13")]
    [DataRow(-1.125, 2, "-1.13")]
    [DataRow(1.005, 2, "1.01")]
    [DataRow(2.675, 2, "2.68")]
    [DataRow(99.995, 2, "100.00")]
    [DataRow(1.25e-5, 6, "0.000013")]
    [DataRow(497.0, 2, "497.00")]
    public void PreviewAndReloadedGraphAgreeOnPrecision(double value, int digits, string expected)
    {
        var g = new BlueprintGraph();
        var number = g.Number(FloatConstant, value);
        var text = g.Tool(FormatText);
        string mask = digits == 0 ? "0" : "0." + new string('0', digits);
        text.ChangePattern("{x:F" + digits + "} / {x:" + mask + "}");
        var cast = g.Tool(FloatToText, "0", digits.ToString(CultureInfo.InvariantCulture));
        g.Link(number, text, "value", "arg_x");
        g.Link(number, cast, "value", "input");
        var a = g.Print(g.Start, "");
        var b = g.Print(a, "");
        g.Link(text, a, "value", "message");
        g.Link(cast, b, "value", "message");

        string joined = $"{expected} / {expected}";
        Assert.AreEqual(joined, g.Sample(text)["value"]);
        Assert.AreEqual(expected, g.Sample(cast)["value"]);
        g.Run($"{joined}|{expected}");
        Assert.AreEqual(value, g.Sample(number));
    }

    [TestMethod]
    public void PrecisionAndOptionalZerosPreserveTheOriginalLayout()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.AreEqual("1,234.13", Format(1234.125, "N2"));
            Assert.AreEqual("13 %", Format(.125, "P0"));
            Assert.AreEqual("-56.3 %", Format(-.5625, "P1"));
            Assert.AreEqual("0.13 %", Format(.00125, "P2"));
            Assert.AreEqual("-001.13", Format(-1.125, "000.0#"));
            Assert.AreEqual("002", Format(1.999, "000.##"));
            Assert.AreEqual("01.20", Format(1.2, "00.#0#"));
            Assert.AreEqual("1.13", Format("1.125e0", "F02"));
            Assert.AreEqual("1.01", Format(1.005f, "F2"));
            Assert.AreEqual("1.13", Format(1.125f, "0.##"));
            Assert.AreEqual("001", Format(1L, "D3"));
            Assert.ThrowsExactly<FormatException>(() => Format(1d, "D3"));
            Assert.AreEqual("001.005", Format("001.005", ""));
            Assert.AreEqual("497.0", Format(497d, ""));
            Assert.AreEqual("1.0E+30", Format(1e30, ""));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public void NeighbouringFloatingValuesAreNotShiftedAcrossATie()
    {
        foreach (double midpoint in new[] { 1.125, 1.005 })
        {
            string below = midpoint == 1.125 ? "1.12" : "1.00";
            string rounded = midpoint == 1.125 ? "1.13" : "1.01";
            foreach (string format in new[] { "F2", "0.00", "N2" })
            {
                Assert.AreEqual(below, Format(Math.BitDecrement(midpoint), format));
                Assert.AreEqual("-" + below, Format(Math.BitIncrement(-midpoint), format));
                Assert.AreEqual(rounded, Format(midpoint, format));
                Assert.AreEqual(rounded, Format(Math.BitIncrement(midpoint), format));
            }
        }
        Assert.AreEqual("56.2 %", Format(Math.BitDecrement(.5625), "P1"));
        Assert.AreEqual("56.3 %", Format(Math.BitIncrement(.5625), "P1"));
        var g = new BlueprintGraph();
        Assert.AreEqual("0.000000000000001", g.Sample(g.Tool(FloatToText, "5E-16", "15"))["value"]);
        Assert.AreEqual("0.000000000000000", g.Sample(g.Tool(FloatToText, "4.999999999999999E-16", "15"))["value"]);
    }

    [TestMethod]
    public void FixedMasksDoNotDropLargeIntegerDigitsOrExactFractions()
    {
        Assert.AreEqual("1234567890123456.00", Format(1234567890123456d, "0.00"));
        Assert.AreEqual("123456789012345.375", Format(123456789012345.375, "0.000"));
        Assert.AreEqual("123456789012345.13", Format(123456789012345.125, "F2"));
        Assert.AreEqual("12,345,678,901,234,537.5 %", Format(123456789012345.375, "P1"));
        Assert.AreEqual(Format(double.MaxValue, "F2"), Format(double.MaxValue, "00.00##"));
        Assert.AreEqual("0.000000000000", Format(double.Epsilon, "F12"));
        Assert.AreEqual("-0.00", Format(-.001, "F2"));
    }
}
