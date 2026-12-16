using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class ExtendedMathTests
{
    private static NumberNodeViewModel Number(NodeKind kind, params double[] arguments)
    {
        var spec = NumericCatalog.Find(kind)!;
        return new NumberNodeViewModel("math", spec,
            arguments.Select((value, index) => (value, index)).ToDictionary(t => spec.Arguments[t.index].Name, t => t.value));
    }
    private static object Evaluate(NumberNodeViewModel n) =>
        GraphRuntimeExecutor.PreviewNumbers(new([NodeSerializer.ToRuntimeNode(n)], []), n.Id, 1, default).Single();

    [TestMethod]
    [DataRow(NodeKind.MathSquare, -6d, 0d, 0d, 36d)]
    [DataRow(NodeKind.MathSqrt, 49d, 0d, 0d, 7d)]
    [DataRow(NodeKind.MathPower, 2d, -1d, 0d, .5d)]
    [DataRow(NodeKind.MathSafeDivide, 10d, 0d, 0d, 0d)]
    [DataRow(NodeKind.MathSafeDivide, 10d, 4d, 0d, 2.5d)]
    [DataRow(NodeKind.MathRemainder, -10.5d, 4d, 0d, -2.5d)]
    [DataRow(NodeKind.MathFraction, -2.125d, 0d, 0d, -.125d)]
    [DataRow(NodeKind.MathSign, -11d, 0d, 0d, -1d)]
    [DataRow(NodeKind.MathSign, 0d, 0d, 0d, 0d)]
    [DataRow(NodeKind.MathHypot, 3d, -4d, 0d, 5d)]
    [DataRow(NodeKind.MathSmoothStep, .5d, 1d, 0d, .5d)]
    [DataRow(NodeKind.MathSmoothStep, -2d, 0d, 5d, 0d)]
    [DataRow(NodeKind.MathSmoothStep, 8d, 0d, 5d, 1d)]
    [DataRow(NodeKind.MathSin, 90d, 0d, 0d, 1d)]
    [DataRow(NodeKind.MathCos, 180d, 0d, 0d, -1d)]
    [DataRow(NodeKind.MathTan, 45d, 0d, 0d, 1d)]
    [DataRow(NodeKind.MathAtan2, 1d, 0d, 0d, 90d)]
    [DataRow(NodeKind.ToRadians, 180d, 0d, 0d, Math.PI)]
    [DataRow(NodeKind.ToDegrees, Math.PI, 0d, 0d, 180d)]
    [DataRow(NodeKind.MathExp, 1d, 0d, 0d, Math.E)]
    [DataRow(NodeKind.MathLog, Math.E, 0d, 0d, 1d)]
    [DataRow(NodeKind.SecondsToMs, .0125d, 0d, 0d, 13d)]
    public void BoundaryValues(NodeKind kind, double a, double b, double c, double expected)
    {
        var inputs = new[] { a, b, c };
        object output = Evaluate(Number(kind, inputs[..NumericCatalog.Find(kind)!.Arguments.Length]));
        Assert.AreEqual(expected, Convert.ToDouble(output), 1e-10);
    }

    [TestMethod]
    public void ExtrapolationAndTolerance()
    {
        Assert.AreEqual(250d, Evaluate(Number(NodeKind.MapRangeUnclamped, 1.5, 0, 1, 100, 200)));
        Assert.AreEqual(0d, Evaluate(Number(NodeKind.MapRangeUnclamped, 2, 1, 0, 100, 200)));
        Assert.AreEqual(true, Evaluate(Number(NodeKind.MathNearlyEqual, 1.5, 1, .5)));
        Assert.AreEqual(false, Evaluate(Number(NodeKind.MathNearlyEqual, 1.501, 1, .5)));
    }

    [TestMethod]
    public void InvalidDomainsAreNotNaNOrInventedValues()
    {
        foreach (var n in new[]{
            Number(NodeKind.MathTan,270),Number(NodeKind.MathTan,-90),Number(NodeKind.MathLog,0),
            Number(NodeKind.MathSqrt,-1),Number(NodeKind.MathRemainder,1,0),
            Number(NodeKind.MathNearlyEqual,1,2,-1),Number(NodeKind.MathSmoothStep,0,4,4),
            Number(NodeKind.MapRangeUnclamped,10,2,2,10,20),Number(NodeKind.SecondsToMs,-1)})
        {
            Assert.IsNotNull(n.ValidationError);
            Assert.ThrowsExactly<PureNodeEvaluationException>(() => Evaluate(n));
        }
        foreach (var n in new[]{
            Number(NodeKind.MathSquare,double.MaxValue),Number(NodeKind.MathPower,-1,.5),
            Number(NodeKind.MathExp,1000),Number(NodeKind.SecondsToMs,99999999)})
            Assert.ThrowsExactly<PureNodeEvaluationException>(() => Evaluate(n));
    }
}
