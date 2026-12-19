using System.Globalization;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ArrayBoundaryParityTests
{
    [TestMethod]
    [DataRow("[\"\\uD800\"]")]
    [DataRow("[\"\\uDF01\"]")]
    [DataRow("[\"\\uD801\\uD801\"]")]
    [DataRow("[\"\\udc01X\"]")]
    public void BrokenEscapesAreValidationErrorsNotRuntimeCrashes(string text)
    {
        Assert.ThrowsExactly<FormatException>(() => ArrayValue.Parse(PinKind.StringArray, text));
        Assert.ThrowsExactly<FormatException>(() => RuntimeVariables.Parse(new("数组", Type: PinKind.Array, Literal: text)));
        Assert.AreEqual(PinKind.Array, ArrayValue.Guess(text));
        var g = new BlueprintGraph();
        var reader = g.Tool(ArrayGetText, text, "0");
        g.Tool(ArrayLiteral, text);
        var plan = g.Reload(false);
        Assert.IsTrue(new GraphValidator().Validate(plan).HasErrors);
        Assert.ThrowsExactly<PureNodeEvaluationException>(() => GraphRuntimeExecutor.PreviewTool(plan, reader.Id, default));
    }

    [TestMethod]
    public void ValidateNestedJsonKeysAndValuesWithoutRewritingEscapes()
    {
        foreach (string bad in new[] { "[{\"\\uD800\":0}]", "[{\"值\":[\"\\udfff\"]}]", "[\"\uD800\"]" })
            Assert.ThrowsExactly<FormatException>(() => RuntimeVariables.Parse(new("数组", Type: PinKind.Array, Literal: bad)));
        string json = "[\"汉字\",\"\\u4E2D\",\"\\uD83D\\uDE03\",\"\\\\uD800\"]";
        var typed = ArrayValue.Parse(PinKind.StringArray, json);
        CollectionAssert.AreEqual(new[] { "汉字", "中", "😃", "\\uD800" },
            Enumerable.Range(0, typed.Count).Select(i => (string)typed[i]).ToArray());
        Assert.AreEqual(json, RuntimeContext.FormatValue(RuntimeVariables.Parse(new("数组", Type: PinKind.Array, Literal: json))));
    }

    [TestMethod]
    [DataRow("5E-324")]
    [DataRow("-5E-324")]
    [DataRow("1E-150")]
    [DataRow("-1E-150")]
    [DataRow("1")]
    [DataRow("-1")]
    public void IntermediateOverflowDoesNotEraseSmallTerms(string value)
    {
        double residual = double.Parse(value, CultureInfo.InvariantCulture);
        foreach (string items in new[]
            { $"[1e308,1e308,-1e308,-1e308,{value}]", $"[1e308,-1e308,1e308,-1e308,{value}]" })
        {
            var g = new BlueprintGraph();
            Assert.AreEqual(residual, g.Sample(g.Tool(FloatArraySum, items))["value"]);
            var average = (double)g.Sample(g.Tool(FloatArrayAverage, items))["value"];
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(residual / 5), BitConverter.DoubleToInt64Bits(average));
        }
    }

    [TestMethod]
    public void OverflowAndRepresentableAveragesRemainDistinct()
    {
        var g = new BlueprintGraph();
        foreach (double v in new[] { double.MinValue, double.MaxValue })
        {
            string edge = v.ToString("R", CultureInfo.InvariantCulture);
            var items = $"[{edge},{edge}]";
            Assert.AreEqual(v, g.Sample(g.Tool(FloatArrayAverage, items))["value"]);
            var error = Assert.ThrowsExactly<PureNodeEvaluationException>(() => g.Sample(g.Tool(FloatArraySum, items)));
            StringAssert.Contains(error.Message, "超出浮点范围");
        }
    }
}
