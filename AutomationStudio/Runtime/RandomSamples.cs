using System.Text.Json;
using AutomationStudioWpf.Graph;

namespace AutomationStudioWpf.Runtime;

// One ledger per invocation, with lazy branch-local checkpoints. Physical
// generators are independent of the graph's logical execution order.
internal sealed class RandomStreams
{
    internal const int MaxVariants = 64;

    // The slot, its scope and the writer distinguish a new private assignment
    // from another reading of a moving parameter. They never decide whether
    // two samples in the same pass are equal: only the resolved inputs do.
    internal readonly record struct Source(object Flow, string? Writer, string Slot, bool Script, int Width,
        NodeKind? OutputKind = null, bool WroteDifferentValue = false);

    // The checkpoint is a count of actual uniform draws, not node visits.
    // NextInt64 may reject several samples, and equal bounds consume none.
    // Keep the framework RNG, including its seeded integer and shuffle paths.
    private sealed class Engine(int seed) : Random(seed)
    {
        internal long Position { get; private set; }

        protected override double Sample()
        {
            Position++;
            return base.Sample();
        }

        internal void Seek(long target)
        {
            while (Position < target) Sample();
        }
    }

    // Cloning a checkpoint does not copy System.Random internals. Generators
    // are reused at the same position (or advanced from an earlier one).
    // No sample history or worker contexts are retained here.
    private sealed class Engines(int seed)
    {
        private readonly List<Engine> _engines = [];

        internal T Draw<T>(ref long position, Func<Random, T> generate)
        {
            lock (_engines)
            {
                Engine? selected = null;
                foreach (var e in _engines)
                {
                    if (e.Position > position || e.Position <= (selected?.Position ?? -1)) continue;
                    selected = e;
                    if (e.Position == position) break;
                }
                if (selected == null)
                {
                    selected = new(seed);
                    if (_engines.Count >= MaxVariants * 2)
                        _engines.Remove(_engines.MaxBy(e => e.Position)!);
                    _engines.Add(selected);
                }
                selected.Seek(position);
                var value = generate(selected);
                position = selected.Position;
                return value;
            }
        }
    }

    private sealed class Cursor
    {
        internal long Position;
        internal RandomSamples.Input? Key;
        internal long Pass;
        internal long Order;
        internal Cursor Copy() => (Cursor)MemberwiseClone();
    }

    private sealed class Pool(Engines engines)
    {
        private readonly Engines _engines = engines;
        private readonly List<Cursor> _cursors = [];
        private object? _batch;
        private long _pass;
        private long _start;
        internal long LastVisit;

        internal Pool Copy()
        {
            var copy = new Pool(_engines) { _batch = _batch, _pass = _pass, _start = _start, LastVisit = LastVisit };
            foreach (var c in _cursors) copy._cursors.Add(c.Copy());
            return copy;
        }

        internal long Frontier => _cursors.Max(c => c.Position);

        internal void Reserve(int width)
        {
            int capacity = width <= 1 ? 1 : 2 * Math.Min(width, MaxVariants);
            while (_cursors.Count < capacity) _cursors.Add(new());
        }

        internal bool Has(RandomSamples.Input input) => _cursors.Exists(c => c.Key == input);
        internal bool Has(long order, RandomSamples.Input input) => _cursors.Exists(c => c.Order == order && c.Key == input);

        private void Prepare(ICollection<RandomSamples.Input> occupied)
        {
            foreach (var cursor in _cursors)
            {
                _start = Math.Max(_start, cursor.Position);
                // Only the preceding pass's keys and live inherited samples
                // can require an exact continuation. Don't keep old arrays.
                if (cursor.Pass < _pass && cursor.Key is { } key && !occupied.Contains(key))
                    cursor.Key = null;
            }

            foreach (var cursor in _cursors)
                if (cursor.Key == null) cursor.Position = _start;
        }

        internal (T Value, long Position) Draw<T>(object batch, RandomSamples.Input input,
            ICollection<RandomSamples.Input> occupied, long order, Func<Random, T>? generate, long restored)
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
                    cursor = new();
                    if (_cursors.Count >= 2 * MaxVariants) _cursors.RemoveAt(1);
                    _cursors.Add(cursor);
                }
                else cursor.Position = _start;
            }

            T result = default!;
            if (generate != null)
            {
                long progress = restored < 0 ? cursor.Position : restored;
                result = _engines.Draw(ref progress, generate);
                cursor.Position = progress;
            }
            else cursor.Position = restored;
            if (fresh) { _batch = batch; _pass++; }
            cursor.Pass = _pass;
            cursor.Key = input;
            cursor.Order = order;
            return (result, cursor.Position);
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

        internal Family Copy()
        {
            var clone = new Family { _root = _root, _source = _source, _batch = _batch, _pass = _pass, LastOrder = LastOrder };
            foreach (var pair in _writers) clone._writers.Add(pair.Key, pair.Value);
            foreach (var pair in _seeds) clone._seeds.Add(pair.Key, pair.Value.Copy());
            return clone;
        }

        internal bool Public => _root != null;
        internal long? Frontier(int seed) => _seeds.TryGetValue(seed, out var stream) && stream.LastVisit == _pass
            ? stream.Frontier : null;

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
        internal bool Has(long order, RandomSamples.Input input) => _seeds.Values.Any(p => p.Has(order, input));

        internal (T Value, long Position) Draw<T>(object batch, int seed, RandomSamples.Input input,
            object reader, ICollection<RandomSamples.Input> occupied, long order, Func<Random, T>? generate, long restored)
        {
            bool fresh = !ReferenceEquals(batch, _batch);
            long pass = fresh ? _pass + 1 : _pass;
            bool replace = !_seeds.TryGetValue(seed, out var pool) || pool.LastVisit < pass - 1;
            if (replace) pool = new Pool(new Engines(seed));
            pool!.Reserve(_source?.Width ?? (reader is Source src ? src.Width : 1));

            // A failed evaluation (for example inverted limits on a fresh
            // seed) is not a draw. Do not publish that seed or retire the
            // previous one until the evaluator has produced a real sample.
            var sample = pool.Draw(batch, input, occupied, order, generate, restored);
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

    // A fork reads the same immutable start position on every port. A worker
    // materializes only the nodes it samples. Neither scheduling nor the number
    // of unrelated random nodes in another worker advances its local sequence.
    private readonly RandomStreams? _parent;
    private readonly Dictionary<string, List<Family>> _streams = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _orders = new(StringComparer.Ordinal);
    // One arbitration rule for the cursor and the value published by a
    // successful join. Equal node visit counts do not imply equal progress:
    // a degenerate range draws nothing; a rejection may draw several times.
    internal readonly record struct Checkpoint(long Order, long Position, bool Public)
        : IComparable<Checkpoint>
    {
        public int CompareTo(Checkpoint other)
        {
            int comparison = Position.CompareTo(other.Position);
            if (comparison == 0) comparison = Order.CompareTo(other.Order);
            return comparison != 0 ? comparison : Public.CompareTo(other.Public);
        }
    }

    private readonly record struct Progress(RandomSamples.Input Input, object Reader, int? Seed, long Order, long Position)
    {
        internal Checkpoint Stamp => new(Order, Position, Reader is not Source);
    }
    private readonly Dictionary<string, Dictionary<RandomSamples.Input, Progress>> _progress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> _batches = new(StringComparer.Ordinal);

    internal RandomStreams(RandomStreams? parent = null) => _parent = parent;
    internal RandomStreams Fork() => new(this);
    private bool IsFork => _parent != null;

    private List<Family>? Read(string id) => _streams.GetValueOrDefault(id) ?? _parent?.Read(id);
    internal long Order(string id) => _orders.TryGetValue(id, out var n) ? n : _parent?.Order(id) ?? 0;

    private List<Family> Groups(string id)
    {
        if (!_streams.TryGetValue(id, out var groups))
            _streams[id] = groups = _parent?.Read(id)?.Select(f => f.Copy()).ToList() ?? [];
        return groups;
    }

    internal void Share(string id, object reader, long order, RandomSamples.Input input)
    {
        lock (_streams)
        {
            if (Read(id) != null) Groups(id).Find(g => g.Has(order, input))?.Attend(reader);
        }
    }

    internal (T Value, Checkpoint Stamp) Next<T>(string id, RandomSamples.Input input, int? seed,
        object reader, object batch, ICollection<RandomSamples.Input> occupied, Func<Random, T> generate)
    {
        lock (_streams)
        {
            var delta = new Progress(input, reader, seed, Order(id) + 1, -1);
            T result = seed.HasValue ? Advance(id, batch, occupied, ref delta, generate) : generate(Random.Shared);
            Save(id, batch, delta);
            return (result, delta.Stamp);
        }
    }

    private T Advance<T>(string id, object batch, ICollection<RandomSamples.Input> occupied,
        ref Progress delta, Func<Random, T>? generate)
    {
        var groups = Groups(id);
        var (input, reader, seed, order, position) = delta;
        int activeSeed = seed ?? throw new InvalidOperationException("Expected a seeded stream.");
        var exact = groups.Find(g => g.Has(activeSeed, input));
        var family = exact ?? groups.Find(g => g.Accepts(reader));
        // New arguments after a split start at the same pre-fork frontier
        // irrespective of which input path reached them. Existing arguments
        // retain their private cursors (and exact rejection-sampling counts).
        if (generate != null && exact == null && groups.Count > 0 &&
            (family != null || reader is not Source { WroteDifferentValue: true }) &&
            IsFork && !_progress.ContainsKey(id))
        {
            foreach (var candidate in groups)
            {
                if (candidate.Frontier(activeSeed) is not { } point) continue;
                if (candidate.Public) { position = point; break; }
                position = Math.Max(position, point);
            }
        }
        bool add = family == null;
        family ??= new Family();
        var result = family.Draw(batch, activeSeed, input, reader, occupied, order, generate, position);
        if (add)
        {
            if (groups.Count >= MaxVariants) groups.Remove(groups.MinBy(g => g.LastOrder)!);
            groups.Add(family);
        }
        delta = delta with { Position = result.Position };
        return result.Value;
    }

    private void Save(string id, object batch, Progress delta)
    {
        _orders[id] = Math.Max(Order(id), delta.Order);
        if (!IsFork) return;
        if (!_progress.TryGetValue(id, out var draws)) _progress.Add(id, draws = []);
        if (!ReferenceEquals(_batches.GetValueOrDefault(id), batch))
        {
            _batches[id] = batch;
            draws.Clear();
        }
        if (draws.Count >= MaxVariants * 2 && !draws.ContainsKey(delta.Input))
            draws.Remove(draws.MinBy(p => p.Value.Order).Key);
        draws[delta.Input] = delta;
    }

    // Even a failed branch really consumed the draws it made. Commit the
    // furthest progress per input (not the first port). Publishing results
    // is a separate operation performed only on a successful join.
    internal void Join(IEnumerable<RandomStreams> workers)
    {
        var used = workers.SelectMany(w => w._progress).GroupBy(p => p.Key, StringComparer.Ordinal);
        foreach (var node in used)
        {
            var batch = new object();
            var consumed = new HashSet<RandomSamples.Input>();
            // Retiring a seed or reserving a family changes subsequent
            // lookups. Apply distinct keys in a canonical order as well.
            var ordered = node.SelectMany(p => p.Value.Values).OrderBy(p => p.Seed)
                .ThenBy(p => p.Input.A).ThenBy(p => p.Input.B).ThenBy(p => p.Input.C)
                .ThenBy(p => p.Input.Source as string, StringComparer.Ordinal)
                .ThenBy(p => p.Reader is Source s ? s.Writer : null, StringComparer.Ordinal);
            foreach (var group in ordered.GroupBy(p => p.Input))
            {
                var winner = group.MaxBy(p => p.Stamp);
                if (winner.Seed.HasValue)
                {
                    Advance<object>(node.Key, batch, consumed, ref winner, null);
                    consumed.Add(winner.Input);
                    foreach (var peer in group)
                        Share(node.Key, peer.Reader, winner.Order, winner.Input);
                }
                Save(node.Key, batch, winner);
            }
            // A worker with fewer real draws can still have visited more
            // nodes. Future serial reads must be later than either worker.
            _orders[node.Key] = node.Max(p => p.Value.Values.Max(v => v.Order));
        }
    }
}

/// <summary>Samples are scoped to one forward pass through a graph or one
/// iteration. Cache the draw, never its consumer, its data dependencies or
/// a live variable. No generator lives in the cache.</summary>
internal sealed class RandomSamples(RandomStreams streams, object? scope = null, Func<string, object>? readerScope = null) : IDisposable
{
    // The default is the invocation, not the worker that happened to arrive
    // first. Private argument sources have a stable per-port flow identity.
    private readonly object _reader = scope ?? streams;
    internal readonly record struct Input(double A = 0, double B = 0, double C = 0, object? Source = null);
    private readonly Dictionary<string, Bucket> _values = new(StringComparer.Ordinal);
    internal bool ResampleReads { get; set; }

    internal RandomStreams Streams => streams;
    private RandomSamples? _parent;
    private sealed class Reservation(object value)
    {
        internal readonly object Value = value;
        internal int Users;
    }
    private Dictionary<(string, Input), Reservation>? _initial;
    private readonly HashSet<(string, Input)> _reserved = [];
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
    private sealed class Bucket : Dictionary<Input, (object Result, RandomStreams.Checkpoint Stamp)>
    {
        internal object Batch = new();
        internal long ForkOrder;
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
        if (_parent != null) _parent.CopyTo(pending);
        CopyTo(pending);
        pending._initial = _parent?._initial ?? [];
        foreach (var item in pending._values) item.Value.ForkOrder = streams.Order(item.Key);
        return pending;
    }

    // Seedless first reads use a reservation shared by active workers.
    // A successful nested stage transfers its claim one level up. A failed
    // stage releases *only* its own claims, never a concurrent sibling's.
    internal void Publish(RandomSamples target)
    {
        CopyTo(target);
        Release(target._parent);
    }

    // A cancelled parent can leave the join before selecting the failure pin.
    // Releasing a published or unused stage is intentionally a no-op.
    public void Dispose() => Release(null);

    private void Release(RandomSamples? outer)
    {
        if (_initial == null || _reserved.Count == 0) return;
        lock (_initial)
        {
            foreach (var key in _reserved)
            {
                if (outer != null && ReferenceEquals(outer._initial, _initial) && outer._reserved.Add(key)) continue;
                if (--_initial[key].Users == 0) _initial.Remove(key);
            }
            _reserved.Clear();
        }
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
            if (seed.HasValue) streams.Share(id, reader, entry.Stamp.Order, input);
            return (T)entry.Result;
        }
        if (!ResampleReads && _parent is { } parent)
        {
            if (!ReferenceEquals(streams, parent.Streams))
            {
                if (parent._values.TryGetValue(id, out var initial) && initial.TryGetValue(input, out var prior))
                {
                    slots[input] = prior;
                    if (seed.HasValue) streams.Share(id, reader, prior.Stamp.Order, input);
                    return (T)prior.Result;
                }
                if (!seed.HasValue && parent._initial is { } shared)
                {
                    lock (shared)
                    {
                        if (!shared.TryGetValue((id, input), out var value))
                        {
                            value = new Reservation(generate(Random.Shared));
                            shared.Add((id, input), value);
                        }
                        if (parent._reserved.Add((id, input))) value.Users++;
                        generate = _ => (T)value.Value;
                    }
                }
            }
            else
            {
                // Inheritance on the same ledger is a plain fan-out, not a
                // separate sequence. Resolve and memoize the first draw once.
                lock (parent._values)
                {
                    T shared = parent.DrawFor(id, input, seed, reader, generate);
                    slots[input] = parent._values[id][input];
                    return shared;
                }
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
        var (result, stamp) = streams.Next(id, input, seed, reader, slots.Batch, occupied, generate);
        slots[input] = (result, stamp);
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
            {
                if (slots.TryGetValue(input, out var existing))
                {
                    // A prior pass is superseded even after a seed reset.
                    // Only fresh sibling draws compete for the same output.
                    bool competing = target._initial != null && existing.Stamp.Order > slots.ForkOrder &&
                        value.Stamp.Order > slots.ForkOrder;
                    if (competing ? existing.Stamp.CompareTo(value.Stamp) >= 0 :
                        existing.Stamp.Order >= value.Stamp.Order) continue;
                }
                slots[input] = value;
            }
        }
    }
}
