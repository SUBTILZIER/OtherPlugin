using System.Text.Json;

namespace AutomationStudioWpf.Runtime;

// Shared by the branches of one graph invocation. Only the draw runs
// inside this lock; resolving arguments and polling never hold it.
internal sealed class RandomStreams
{
    private sealed class Lane(int seed, RandomSamples.Input input)
    {
        internal readonly int Seed = seed;
        internal readonly Random Generator = new(seed);
        internal RandomSamples.Input Input = input;
    }
    private readonly Dictionary<string, List<Lane>> _streams = new(StringComparer.Ordinal);
    private long _order;
    internal (T Value, long Order) Next<T>(string id, RandomSamples.Input input, int? seed,
        ICollection<RandomSamples.Input>? occupied, Func<Random, T> generate)
    {
        lock (_streams)
        {
            if (seed is null) return (generate(Random.Shared), ++_order);
            if (!_streams.TryGetValue(id, out var lanes)) _streams[id] = lanes = [];
            // Only competing inputs in the same pass need different generators.
            // A changing bound in a later iteration advances the same stream;
            // a changed seed restarts it. Prefer exact matches when readers swap.
            int index = lanes.FindIndex(l => l.Input == input);
            if (index < 0) index = lanes.FindIndex(l => occupied?.Contains(l.Input) != true);
            if (index < 0)
            {
                if (lanes.Count >= 64) lanes.RemoveAt(1);
                index = lanes.Count;
                lanes.Add(new(seed.Value, input));
            }
            if (lanes[index].Seed != seed.Value) lanes[index] = new(seed.Value, input);
            else lanes[index].Input = input;
            return (generate(lanes[index].Generator), ++_order);
        }
    }
}

/// <summary>Samples are scoped to one forward pass through a graph or one
/// iteration. Cache the draw, never its consumer, its data dependencies or
/// a live variable. No generator lives in the cache.</summary>
internal sealed class RandomSamples(RandomStreams streams)
{
    internal readonly record struct Input(double A = 0, double B = 0, double C = 0, object? Source = null);
    private readonly Dictionary<string, Dictionary<Input, (object Result, long Order)>> _values = new(StringComparer.Ordinal);
    internal bool ResampleReads { get; set; }

    private RandomSamples? _parent;
    private RandomSamples? _boundary;
    internal void Inherit(RandomSamples parent)
    {
        _parent = parent;
        _boundary = parent;
    }

    // A loop or an execution back edge detaches from the first shared
    // sample, but still belongs to the same branch's parameter scope.
    internal RandomSamples FreshPass() => new(streams) { _boundary = _boundary };

    private Dictionary<Input, (object Result, long Order)> Slots(string id)
    {
        if (!_values.TryGetValue(id, out var slots)) _values[id] = slots = [];
        return slots;
    }

    // Initial reads are shared within a fork. Until the join succeeds,
    // no new samples may be published into the caller's pass.
    internal RandomSamples Stage()
    {
        var pending = FreshPass();
        pending._parent = _parent;
        CopyTo(pending);
        return pending;
    }

    // All inputs have already been resolved. Only the small draw operation is
    // shared across siblings; never hold the lock while evaluating the graph.
    internal T Draw<T>(string id, Input input, int? seed, Func<Random, T> generate) where T : notnull
    {
        var slots = Slots(id);
        if (!ResampleReads && slots.TryGetValue(input, out var entry)) return (T)entry.Result;
        if (!ResampleReads && _parent is { } parent)
        {
            // First concurrent read of the same wire draws once. A fork
            // changing the arguments must not overwrite another fork's value.
            lock (parent._values)
            {
                T shared = parent.Draw(id, input, seed, generate);
                slots[input] = parent._values[id][input];
                return shared;
            }
        }
        // Polling starts a fresh evaluation, including for an unbounded wait.
        if (ResampleReads) slots.Clear();
        ICollection<Input>? occupied = slots.Keys;
        if (seed.HasValue && _boundary is { } boundary)
        {
            lock (boundary._values)
                if (boundary._values.TryGetValue(id, out var inherited) && inherited.Count > 0)
                    occupied = slots.Keys.Concat(inherited.Keys).ToHashSet();
        }
        var (result, order) = streams.Next(id, input, seed, occupied, generate);
        slots[input] = (result, order);
        return result;
    }

    internal bool Boolean(string id) => Draw(id, default, null, static random => random.Next(2) == 1);

    internal int Index(string id, object items, int count)
    {
        // Store only the chosen index. Resolve the element and its validity
        // together from the current input; never resurrect a missing point.
        object identity = items switch
        {
            ArrayValue typed => typed.ToString(), // canonical immutable JSON
            JsonElement json => json.GetRawText(),
            _ => items // a new FindImage result owns a new Point[]
        };
        var key = new Input(count, Source: identity);
        return Draw(id, key, null, random => count == 0 ? -1 : random.Next(count));
    }

    internal ArrayValue Shuffle(string id, ArrayValue data, int? seed)
    {
        var key = new Input(seed ?? 0, seed.HasValue ? 1 : 0, Source: data.ToString());
        return Draw(id, key, seed, data.Shuffled);
    }

    internal void Clear()
    {
        _values.Clear();
        _parent = null;
    }

    internal void CopyTo(RandomSamples target)
    {
        // An old initial read arriving last must not win over a newer
        // poll/iteration simply because its branch has a higher port number.
        foreach (var (id, entries) in _values)
        {
            var slots = target.Slots(id);
            foreach (var (input, value) in entries)
                if (!slots.TryGetValue(input, out var existing) || existing.Order < value.Order)
                    slots[input] = value;
        }
    }
}
