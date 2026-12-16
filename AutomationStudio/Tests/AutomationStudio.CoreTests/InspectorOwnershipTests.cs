using System.ComponentModel;
using System.Text.Json;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.GraphCore;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudio.CoreTests;

[TestClass]
public sealed class InspectorOwnershipTests
{
    [TestMethod]
    public void BoundInspectorSourcesUsePropertyChangedRatherThanDescriptorSubscriptions()
    {
        var inspector = new InspectorViewModel();
        Assert.IsInstanceOfType<INotifyPropertyChanged>(inspector);
        var fieldGroup = inspector.AddSection("输入");
        Assert.IsInstanceOfType<INotifyPropertyChanged>(fieldGroup);
        var raised = new List<string?>();
        fieldGroup.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        fieldGroup.IsExpanded = !fieldGroup.IsExpanded;
        Assert.IsTrue(raised.Contains(nameof(InspectorSectionViewModel.IsExpanded)));
        int touched = 0;
        inspector.FieldChanged += _ => touched++;
        var field = inspector.AddField(fieldGroup, "sample", "值", InspectorFieldKind.Number, "1");
        inspector.Reset(null);
        field.Value = "8";
        Assert.AreEqual(0, touched, "Detached field still forwards into an unrelated selection");
    }

    [TestMethod]
    [DataRow(NodeKind.BooleanAnd)]
    [DataRow(NodeKind.BooleanOr)]
    [DataRow(NodeKind.StringConcat)]
    public void InspectingUnmodifiedVariadicValuesNeverRewritesLegacyFields(NodeKind kind)
    {
        var node = (CommonNodeViewModel)new NodeFactory().CreateNode(kind, 0, 0);
        var inspector = new InspectorViewModel();
        var provider = new CommonNodeInspectorProvider();
        string State() => JsonSerializer.Serialize(NodeSerializer.ToFileModel(node));
        string initial = State();
        provider.Load(node, inspector);
        provider.Apply(node, inspector);
        Assert.AreEqual(initial, State());
        var right = inspector.Find("right")!;
        if (right.IsBoolean) right.BooleanValue = true;
        else right.Value = "expected";
        provider.Apply(node, inspector);
        Assert.AreEqual(right.IsBoolean ? "True" : "expected", node.GetVariadicInputDefault("right"));
    }

    [TestMethod]
    public void EnteringAndLeavingTheInspectorDoesNotRoundCoordinatesOrSetManualPosition()
    {
        var node = new MouseMoveNodeViewModel("move") { PositionX = -12.3456789, PositionY = .00123, HasManualPosition = false };
        var inspector = new InspectorViewModel();
        var provider = new InputNodeInspectorProvider();
        provider.Load(node, inspector);
        provider.Apply(node, inspector);
        Assert.AreEqual(-12.3456789, node.PositionX);
        Assert.AreEqual(.00123, node.PositionY);
        Assert.IsFalse(node.HasManualPosition);
    }

    [TestMethod]
    public void OnlyUnconnectedThresholdsCanBeChangedInlineOrInBulk()
    {
        var find = new FindImageNodeViewModel("img") { SimilarityThresholdPercent = 88 };
        var threshold = find.FindPin(WaitInputs.Threshold)!;
        threshold.HasConnection = true;
        Assert.IsNull(InlineNodeValue.Read(find));
        Assert.IsNotNull(InlineNodeValue.Apply(find, "72"));
        Assert.AreEqual(88, find.SimilarityThresholdPercent);
        threshold.HasConnection = false;
        Assert.IsNull(InlineNodeValue.Apply(find, "72"));
        Assert.AreEqual(72, find.SimilarityThresholdPercent);
    }

    [TestMethod]
    public void ConnectingSourcesStartsNearTheManualValueAndHonorsDomainLimits()
    {
        var find = new FindImageNodeViewModel("img") { SimilarityThresholdPercent = 99 };
        var pin = find.FindPin(WaitInputs.Threshold)!;
        var constant = new NumberNodeViewModel("n", NumericCatalog.Find(NodeKind.FloatConstant)!);
        NumericSourceBuilder.ConfigureForInput(constant, pin);
        Assert.AreEqual(99d, constant.Default("literal"));
        var random = new NumberNodeViewModel("r", NumericCatalog.Find(NodeKind.RandomSteppedInteger)!);
        NumericSourceBuilder.ConfigureForInput(random, pin);
        Assert.AreEqual(94d, random.Default("min"));
        Assert.AreEqual(100d, random.Default("max"));
        Assert.AreEqual(1d, random.Default("step"));
        var wait = new CommonNodeViewModel("a", NodeKind.WaitWindow, "wait_window", "等待窗口") { Number2 = 50 };
        NumericSourceBuilder.ConfigureForInput(random, wait.FindPin(WaitInputs.Interval)!);
        Assert.AreEqual(50d, random.Default("min"));
        Assert.IsTrue(random.Default("max") > 50);
    }
}
