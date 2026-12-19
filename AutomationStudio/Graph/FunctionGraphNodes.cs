using System.Collections.ObjectModel;

namespace AutomationStudioWpf.Graph;

public abstract class ParameterNodeBaseViewModel : NodeBaseViewModel
{
    protected ParameterNodeBaseViewModel(string id, string title) : base(id, title)
    {
    }

    public ObservableCollection<GraphParameterDefinition> Parameters { get; } = [];

    public void AddParameter(string prefix = "NewParam")
    {
        Parameters.Add(new GraphParameterDefinition
        {
            Name = $"{prefix}{Parameters.Count + 1}",
            DefaultValue = GraphParameterDefinition.DefaultValueForType(GraphParameterType.Boolean),
        });
        SyncPins();
    }

    public void RemoveParameter(GraphParameterDefinition parameter)
    {
        Parameters.Remove(parameter);
        SyncPins();
    }

    public void MoveParameter(GraphParameterDefinition parameter, int offset)
    {
        int oldIndex = Parameters.IndexOf(parameter);
        if (oldIndex < 0)
            return;
        int newIndex = Math.Clamp(oldIndex + offset, 0, Parameters.Count - 1);
        if (oldIndex == newIndex)
            return;
        Parameters.Move(oldIndex, newIndex);
        SyncPins();
    }

    public bool RenameParameter(GraphParameterDefinition parameter, string name)
    {
        if (!Parameters.Contains(parameter))
            return false;

        string normalized = name.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        bool changed = !string.Equals(parameter.Name, normalized, StringComparison.Ordinal);
        if (changed)
            parameter.Name = normalized;

        PreviewParameterName(parameter, parameter.Name);

        return changed;
    }

    internal void PreviewParameterName(GraphParameterDefinition parameter, string name)
    {
        if (!Parameters.Contains(parameter))
            return;

        string displayName = string.IsNullOrWhiteSpace(name) ? parameter.Name : name.Trim();
        foreach (PinViewModel pin in InputPins.Concat(OutputPins).Where(pin => pin.Name == parameter.Id))
            pin.UpdateDisplayName(displayName);
    }

    public abstract void SyncPins();
}

public sealed class FunctionEntryNodeViewModel : ParameterNodeBaseViewModel
{
    public FunctionEntryNodeViewModel(string id) : base(id, "函数开始")
    {
        AddOutput("exec_out", "执行输出", PinKind.Execution);
        SyncPins();
    }

    public override NodeKind NodeKind => NodeKind.FunctionEntry;
    public override string NodeTypeKey => "function_entry";
    public override bool CanDelete => false;

    public override void RefreshDescription() => Description = $"输入参数 {Parameters.Count} 个";

    public override void SyncPins()
    {
        for (int i = OutputPins.Count - 1; i >= 0; i--)
            if (OutputPins[i].Kind != PinKind.Execution)
                OutputPins.RemoveAt(i);
        foreach (var parameter in Parameters)
            AddOutput(parameter.Id, parameter.Name, parameter.ToPinKind());
        RefreshDescription();
    }
}

public sealed class FunctionReturnNodeViewModel : ParameterNodeBaseViewModel
{
    public FunctionReturnNodeViewModel(string id) : base(id, "函数返回")
    {
        AddInput("exec_in", "执行输入", PinKind.Execution);
        SyncPins();
    }

    public override NodeKind NodeKind => NodeKind.FunctionReturn;
    public override string NodeTypeKey => "function_return";
    public override bool CanDelete => false;

    public override void RefreshDescription() => Description = $"输出参数 {Parameters.Count} 个";

    public override void SyncPins()
    {
        for (int i = InputPins.Count - 1; i >= 0; i--)
            if (InputPins[i].Kind != PinKind.Execution)
                InputPins.RemoveAt(i);
        foreach (var parameter in Parameters)
            AddInput(parameter.Id, parameter.Name, parameter.ToPinKind());
        RefreshDescription();
    }
}

public sealed class FunctionCallNodeViewModel : NodeBaseViewModel
{
    public FunctionCallNodeViewModel(string id, string functionId, string title) : base(id, title)
    {
        FunctionId = functionId;
    }

    public override NodeKind NodeKind => NodeKind.FunctionCall;
    public override string NodeTypeKey => "function_call";
    public string FunctionId { get; set; }
    public ObservableCollection<GraphParameterDefinition> InputParameters { get; } = [];
    public ObservableCollection<GraphParameterDefinition> OutputParameters { get; } = [];

    public void ConfigurePins(IEnumerable<GraphParameterDefinition> inputs, IEnumerable<GraphParameterDefinition> outputs)
    {
        CallNodeParameterSync.Merge(InputParameters, inputs, preserveDefaultValue: true);
        CallNodeParameterSync.Merge(OutputParameters, outputs, preserveDefaultValue: false);
        SyncPins();
    }

    public void SyncPins()
    {
        CallNodeParameterSync.SyncPins(this, PinDirection.Input, InputParameters);
        CallNodeParameterSync.SyncPins(this, PinDirection.Output, OutputParameters);
        OnPropertyChanged(nameof(Height));
        RefreshDescription();
    }

    public override void RefreshDescription() => Description = $"调用函数：{Title}";
}

internal static class CallNodeParameterSync
{
    // Labels and ordering can change while an external caller is still open.
    // Keep connected endpoints by identity instead of replacing the entire wire set.
    internal static void SyncPins(NodeBaseViewModel owner, PinDirection direction,
        IReadOnlyList<GraphParameterDefinition> parameters)
    {
        bool input = direction == PinDirection.Input;
        var pins = input ? owner.InputPins : owner.OutputPins;
        if (pins.Count == 0)
            pins.Add(new PinViewModel(owner, input ? "exec_in" : "exec_out",
                input ? "执行输入" : "执行输出", direction, PinKind.Execution));
        int index = 1;
        foreach (var parameter in parameters)
        {
            var kind = parameter.ToPinKind();
            int next = index;
            while (next < pins.Count && (pins[next].Name != parameter.Id || pins[next].Kind != kind)) next++;
            if (next == pins.Count)
                pins.Insert(index, new(owner, parameter.Id, parameter.Name, direction, kind));
            else
            {
                if (next != index) pins.Move(next, index);
                pins[index].UpdateDisplayName(parameter.Name);
                pins[index].AnchorPoint = default;
            }
            index++;
        }
        while (pins.Count > index) pins.RemoveAt(pins.Count - 1);
    }

    public static void Merge(
        ObservableCollection<GraphParameterDefinition> target,
        IEnumerable<GraphParameterDefinition> signature,
        bool preserveDefaultValue)
    {
        var oldById = target
            .GroupBy(parameter => parameter.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        target.Clear();
        foreach (var parameter in signature)
        {
            var next = parameter.Clone();
            if (preserveDefaultValue &&
                oldById.TryGetValue(parameter.Id, out var old) &&
                old.ToPinKind() == parameter.ToPinKind())
            {
                next.DefaultValue = old.DefaultValue;
            }

            target.Add(next);
        }
    }
}
