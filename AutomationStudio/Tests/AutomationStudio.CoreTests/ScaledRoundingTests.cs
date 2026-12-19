using System.Globalization;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ScaledRoundingTests
{
    [TestMethod]
    [DataRow(0.5005, 501, "00:00.501", "0.501")]
    [DataRow(1.0015, 1002, "00:01.002", "1.002")]
    [DataRow(59.9995, 60000, "01:00.000", "60.000")]
    [DataRow(0.0005, 1, "00:00.001", "0.001")]
    public void SecondsAndDurationFormattingUseTheSameMilliseconds(
        double seconds, int expected, string duration, string threePlaces)
    {
        var g = new BlueprintGraph();
        var source = g.Number(FloatConstant, seconds);
        var conversion = g.Number(SecondsToMs);
        var fromSeconds = g.Tool(DurationText);
        var fromMs = g.Tool(DurationText, "0", "True");
        var fixedText = g.Tool(FloatToText, "0", "3");
        g.Link(source, conversion, "value", "seconds");
        g.Link(source, fromSeconds, "value", "duration");
        g.Link(conversion, fromMs, "value", "duration");
        g.Link(source, fixedText, "value", "input");
        Assert.AreEqual(expected, g.Sample(conversion));
        Assert.AreEqual(duration, g.Sample(fromSeconds)["value"]);
        Assert.AreEqual(duration, g.Sample(fromMs)["value"]);
        Assert.AreEqual(threePlaces, g.Sample(fixedText)["value"]);
    }

    [TestMethod]
    public void MillisecondNeighboursAndOverflowStayDistinct()
    {
        var g = new BlueprintGraph();
        Assert.AreEqual(500, g.Sample(g.Number(SecondsToMs, Math.BitDecrement(.5005))));
        Assert.AreEqual(501, g.Sample(g.Number(SecondsToMs, Math.BitIncrement(.5005))));
        Assert.AreEqual("-00:00.501", g.Sample(g.Tool(DurationText, "-0.5005"))["value"]);
        Assert.AreEqual("00:00.000", g.Sample(g.Tool(DurationText, "-0.0001"))["value"]);
        Assert.AreEqual(int.MaxValue, g.Sample(g.Number(SecondsToMs, Math.BitDecrement(2147483.6475))));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => g.Sample(g.Number(SecondsToMs, 2147483.6475)));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => g.Sample(g.Number(SecondsToMs, double.MaxValue)));
    }

    [TestMethod]
    [DataRow(0.15, 0.1, 0.2)]
    [DataRow(-0.15, 0.1, -0.2)]
    [DataRow(0.35, 0.1, 0.4)]
    [DataRow(0.3, 0.1, 0.3)]
    [DataRow(0.005, 0.01, 0.01)]
    [DataRow(347d, 50d, 350d)]
    [DataRow(1.5e-30, 1e-30, 2e-30)]
    [DataRow(1234567890123.15, .1, 1234567890123.2)]
    [DataRow(123456789012345.125, .01, 123456789012345.13)]
    public void SnapUsesTheNearestDecimalStep(double input, double step, double expected)
    {
        var g = new BlueprintGraph();
        var rounded = (double)g.Sample(g.Number(SnapToStep, input, step));
        Assert.AreEqual(expected, rounded);
        Assert.AreEqual(expected, g.Sample(g.Number(SnapToStep, rounded, step)));
    }

    [TestMethod]
    public void SnapRespectsOneUlpAndRangeChecks()
    {
        var g = new BlueprintGraph();
        Assert.AreEqual(.1, g.Sample(g.Number(SnapToStep, Math.BitDecrement(.15), .1)));
        Assert.AreEqual(.2, g.Sample(g.Number(SnapToStep, Math.BitIncrement(.15), .1)));
        Assert.AreEqual(-.1, g.Sample(g.Number(SnapToStep, Math.BitIncrement(-.15), .1)));
        Assert.AreEqual(-.2, g.Sample(g.Number(SnapToStep, Math.BitDecrement(-.15), .1)));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() =>
            g.Sample(g.Number(SnapToStep, double.MaxValue, double.Epsilon)));
    }

    [TestMethod]
    [DataRow("1.001", 10010000L)]
    [DataRow("-1.001", -10010000L)]
    [DataRow("0.5005", 5005000L)]
    [DataRow("-0.5005", -5005000L)]
    [DataRow("0.00000015", 2L)]
    [DataRow("-0.00000015", -2L)]
    [DataRow("0.0000001", 1L)]
    public void DateOffsetsRoundAtTicksWithoutLosingTimezone(string seconds, long ticks)
    {
        var start = new DateTimeOffset(2024, 2, 29, 23, 59, 59, 500, TimeSpan.FromHours(8));
        var g = new BlueprintGraph();
        var shift = g.Tool(DateAddSeconds, start.ToString("O", CultureInfo.InvariantCulture), seconds);
        var parts = g.Tool(BreakDate);
        var elapsed = g.Tool(DateDiffSeconds, start.ToString("O", CultureInfo.InvariantCulture));
        g.Link(shift, parts, "value", "time");
        g.Link(shift, elapsed, "value", "end");
        var expected = start.AddTicks(ticks);
        var actual = (DateTimeOffset)g.Sample(shift)["value"];
        Assert.IsTrue(actual.EqualsExact(expected));
        Assert.AreEqual(expected.Millisecond, g.Sample(parts)["ms"]);
        Assert.AreEqual(ticks / (double)TimeSpan.TicksPerSecond, g.Sample(elapsed)["value"]);
    }

    [TestMethod]
    public void DateTickNeighboursRemainDistinctAndOverflowIsReported()
    {
        var g = new BlueprintGraph();
        string start = "2026-01-01T00:00:00+00:00";
        DateTimeOffset Shift(double seconds) => (DateTimeOffset)g.Sample(
            g.Tool(DateAddSeconds, start, seconds.ToString("R", CultureInfo.InvariantCulture)))["value"];
        Assert.AreEqual(1L, (Shift(Math.BitDecrement(1.5e-7)) - Shift(0)).Ticks);
        Assert.AreEqual(2L, (Shift(Math.BitIncrement(1.5e-7)) - Shift(0)).Ticks);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => Shift(double.MaxValue));
        Assert.ThrowsExactly<PureNodeEvaluationException>(() =>
            g.Sample(g.Tool(DateAddSeconds, "9999-12-31T23:59:59.9999999+00:00", "0.0000001")));
    }
}
