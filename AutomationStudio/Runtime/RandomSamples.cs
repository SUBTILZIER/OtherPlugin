using System.Text.Json;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// Shared by the branches of one graph invocation. Only the draw runs
// inside this lock; resolving arguments and polling never hold it.
internal sealed class RandomStreams
{
    internal const int MaxVariants = 64;

    // The slot, its scope and the writer distinguish a new private assignment
    // from another reading of a moving parameter. They never decide whether
    // two samples in the same pass are equal: only the resolved inputs do.
    internal readonly record struct Source(object Flow, string? Writer, string Slot, bool Script, int Width,
        NodeKind? OutputKind = null);

    // Preserve the seeded System.Random sequence. Count actual uniform draws
    // through its protected extension point: NextInt64 can consume a variable
    // number of samples; a degenerate bound consumes none. No reflection,
    // replay of the graph, or history of past arguments.
    private sealed class Cursor(int seed) : Random(seed)
    {
        internal long Position { get; private set; }
        internal RandomSamples.Input? Key;
        internal long Pass;
        internal long Order;

        protected override double Sample()
        {
            Position++;
            return base.Sample();
        }

        internal void Advance(long target)
        {
            while (Position < target) Sample();
        }
    }

    private sealed class Pool(int seed)
    {
        private readonly List<Cursor> _cursors = [];
        private object? _batch;
        private long _pass;
        private long _start;
        internal long LastVisit;

        internal void Reserve(int width)
        {
            // Never allocate a new history to catch up from the beginning.
            // The first pass learns about sibling readers even on cache hits.
            if (_start != 0) return;
            int capacity = width <= 1 ? 1 : 2 * Math.Min(width, MaxVariants);
            while (_cursors.Count < capacity) _cursors.Add(new(seed));
        }

        internal bool Has(RandomSamples.Input input) => _cursors.Exists(c => c.Key == input);
        internal bool Has(long order) => _cursors.Exists(c => c.Order == order);

        private void Prepare(ICollection<RandomSamples.Input> occupied)
        {
            long previous = _start;
            foreach (var cursor in _cursors)
            {
                _start = Math.Max(_start, cursor.Position);
                // Only the preceding pass's keys and live inherited samples
                // can require an exact continuation. Don't keep old arrays.
                if (cursor.Pass < _pass && cursor.Key is { } key && !occupied.Contains(key))
                    cursor.Key = null;
            }

            // Keep a spare bank at the pre-pass boundary for changing bounds.
            // Amortise the catch-up of retired, unusually slow cursors.
            long budget = Math.Max(256, 2 * (_start - previous));
            foreach (var cursor in _cursors)
                if (cursor.Key == null) cursor.Advance(Math.Min(_start, cursor.Position + budget));
        }

        internal (T Value, long Order) Draw<T>(object batch, RandomSamples.Input input,
            ICollection<RandomSamples.Input> occupied, long order, Func<Random, T> generate)
        {
            bool fresh = !ReferenceEquals(batch, _batch);
            if (fresh) Prepare(occupied);

            // An unchanged argument keeps its own cursor, even when a faster
            // sibling has already drawn for a new argument. A moving argument
            // starts at the same pre-pass boundary whichever worker came first.
            var cursor = _cursors.Find(c => c.Key == input);
            if (cursor == null && _cursors.Count == 1 && _cursors[0].Key is { } old && !occupied.Contains(old))
                cursor = _cursors[0];
            cursor ??= _cursors.Find(c => c.Key == null && c.Position == _start);
            if (cursor == null)
            {
                cursor = _cursors.Where(c => c.Key == null).MaxBy(c => c.Position);
                if (cursor == null)
                {
                    // Additional different inputs on a single serial pass.
                    cursor = new(seed);
                    if (_cursors.Count >= 2 * MaxVariants) _cursors.RemoveAt(1);
                    _cursors.Add(cursor);
                }
                else cursor.Advance(_start);
            }

            var result = generate(cursor);
            if (fresh) { _batch = batch; _pass++; }
            cursor.Pass = _pass;
            cursor.Key = input;
            cursor.Order = order;
            return (result, order);
        }
    }

    // The same slot can be assigned by different workers using completely
    // different expressions. A second mutation on an already participating
    // port is a separate variant, not permission to reset the first one.
    private sealed class Family
    {
        private readonly Dictionary<object, string?> _writers = [];
        private readonly Dictionary<int, Pool> _seeds = [];
        private object? _root;
        private Source? _source;
        private object? _batch;
        private long _pass;
        internal long LastOrder;

        internal bool Accepts(object reader)
        {
            if (reader is not Source incoming) return ReferenceEquals(_root, reader);
            return _source is { } first && first.OutputKind == incoming.OutputKind && first.Script == incoming.Script &&
                string.Equals(first.Slot, incoming.Slot, StringComparison.OrdinalIgnoreCase) &&
                (!_writers.TryGetValue(incoming.Flow, out var site) || site == incoming.Writer);
        }

        internal void Attend(object reader)
        {
            if (reader is not Source source)
            {
                _root ??= reader;
                return;
            }
            if (_source != null && !Accepts(reader)) return;
            if (_source == null || source.Width > _source.Value.Width)
            {
                _source = source;
                foreach (var pool in _seeds.Values) pool.Reserve(source.Width);
            }
            if (_writers.Count < MaxVariants) _writers.TryAdd(source.Flow, source.Writer);
        }

        internal bool Has(int seed, RandomSamples.Input input) =>
            _seeds.TryGetValue(seed, out var pool) && pool.LastVisit == _pass && pool.Has(input);
        internal bool Has(long order) => _seeds.Values.Any(p => p.Has(order));

        internal (T Value, long Order) Draw<T>(object batch, int seed, RandomSamples.Input input,
            object reader, ICollection<RandomSamples.Input> occupied, long order, Func<Random, T> generate)
        {
            bool fresh = !ReferenceEquals(batch, _batch);
            long pass = fresh ? _pass + 1 : _pass;
            bool replace = !_seeds.TryGetValue(seed, out var pool) || pool.LastVisit < pass - 1;
            if (replace) pool = new Pool(seed);
            pool!.Reserve(_source?.Width ?? (reader is Source src ? src.Width : 1));

            // A failed evaluation (for example inverted limits on a fresh
            // seed) is not a draw. Do not publish that seed or retire the
            // previous one until the evaluator has produced a real sample.
            var sample = pool.Draw(batch, input, occupied, order, generate);
            if (fresh)
            {
                _batch = batch;
                _pass = pass;
                if (_seeds.Count > 1)
                    foreach (var pair in _seeds)
                        if (pair.Value.LastVisit < pass - 1) _seeds.Remove(pair.Key);
            }
            if (replace)
            {
                if (_seeds.Count >= MaxVariants) _seeds.Remove(_seeds.MinBy(p => p.Value.LastVisit).Key);
                _seeds[seed] = pool;
            }
            pool.LastVisit = pass;
            LastOrder = order;
            Attend(reader);
            return sample;
        }
    }

    private readonly Dictionary<string, List<Family>> _streams = new(StringComparer.Ordinal);
    private long _order;

    internal void Share(string id, object reader, long order)
    {
        lock (_streams)
        {
            if (_streams.TryGetValue(id, out var groups))
                groups.Find(g => g.Has(order))?.Attend(reader);
        }
    }

    internal (T Value, long Order) Next<T>(string id, RandomSamples.Input input, int? seed,
        object reader, object batch, ICollection<RandomSamples.Input> occupied, Func<Random, T> generate)
    {
        lock (_streams)
        {
            if (seed is null) return (generate(Random.Shared), ++_order);
            if (!_streams.TryGetValue(id, out var groups)) _streams[id] = groups = [];
            var family = groups.Find(g => g.Has(seed.Value, input)) ?? groups.Find(g => g.Accepts(reader));
            bool add = family == null;
            family ??= new Family();
            var sample = family.Draw(batch, seed.Value, input, reader, occupied, ++_order, generate);
            if (add)
            {
                if (groups.Count >= MaxVariants) groups.Remove(groups.MinBy(g => g.LastOrder)!);
                groups.Add(family);
            }
            return sample;
        }
    }
}

/// <summary>Samples are scoped to one forward pass through a graph or one
/// iteration. Cache the draw, never its consumer, its data dependencies or
/// a live variable. No generator lives in the cache.</summary>
internal sealed class RandomSamples(RandomStreams streams, object? scope = null, Func<string, object>? readerScope = null)
{
    // The default is the invocation, not the worker that happened to arrive
    // first. Private argument sources have a stable per-port flow identity.
    private readonly object _reader = scope ?? streams;
    internal readonly record struct Input(double A = 0, double B = 0, double C = 0, object? Source = null);
    private readonly Dictionary<string, Bucket> _values = new(StringComparer.Ordinal);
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
    internal RandomSamples FreshPass() => new(streams, _reader, readerScope) { _boundary = _boundary };

    // A lightweight pass marker can survive Stage()/CopyTo() without
    // retaining any samples or references to a worker's RuntimeContext.
    private sealed class Bucket : Dictionary<Input, (object Result, long Order)>
    {
        internal object Batch = new();
    }

    private Bucket Slots(string id)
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
        => DrawFor(id, input, seed, seed.HasValue ? readerScope?.Invoke(id) ?? _reader : _reader, generate);

    private T DrawFor<T>(string id, Input input, int? seed, object reader, Func<Random, T> generate) where T : notnull
    {
        var slots = Slots(id);
        if (!ResampleReads && slots.TryGetValue(input, out var entry))
        {
            if (seed.HasValue) streams.Share(id, reader, entry.Order);
            return (T)entry.Result;
        }
        if (!ResampleReads && _parent is { } parent)
        {
            // First concurrent read of the same wire draws once. A fork
            // changing the arguments must not overwrite another fork's value.
            lock (parent._values)
            {
                T shared = parent.DrawFor(id, input, seed, reader, generate);
                slots[input] = parent._values[id][input];
                return shared;
            }
        }
        // Polling starts a fresh evaluation, including for an unbounded wait.
        if (ResampleReads)
        {
            slots.Clear();
            slots.Batch = new();
        }
        ICollection<Input> occupied = slots.Keys;
        if (seed.HasValue && _boundary is { } boundary)
        {
            lock (boundary._values)
                if (boundary._values.TryGetValue(id, out var inherited) && inherited.Count > 0)
                    occupied = slots.Keys.Concat(inherited.Keys).ToHashSet();
        }
        var (result, order) = streams.Next(id, input, seed, reader, slots.Batch, occupied, generate);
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
            if (slots.Count == 0) slots.Batch = entries.Batch;
            foreach (var (input, value) in entries)
                if (!slots.TryGetValue(input, out var existing) || existing.Order < value.Order)
                    slots[input] = value;
        }
    }
}
