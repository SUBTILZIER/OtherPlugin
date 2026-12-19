using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Interaction;

/// <summary>Logical presses only. Timestamps are monotonic milliseconds, captured before UI dispatch.</summary>
internal sealed class HotkeySequence(Action<ScriptHotkeyTrigger> trigger)
{
    private sealed record Pending(long First, int Count, int WaitMs, HotkeyBinding? Exact,
        HashSet<string>? Cancelled = null, object? StopOwner = null)
    {
        // WaitMs belongs to the group, not to each competing binding.
        internal bool CanAdvance(HotkeyBinding next, long now) =>
            next.Count > Count && now - First < next.WindowMs && Cancelled?.Contains(next.Asset.Id) != true;
    }

    private readonly Dictionary<HotkeyAddress, Pending> _pending = [];
    private Dictionary<HotkeyAddress, HotkeyBinding[]> _bindings = [];
    private readonly Dictionary<string, HotkeyBinding> _starts = new(StringComparer.Ordinal);
    private Func<ContentAssetViewModel, object?> _stopTarget = _ => null;
    private static readonly object Launching = new();

    private long _epoch, _now; // Press/Flush event time; never mix timer time into queued presses.
    public bool HasPending => _pending.Count != 0;
    internal int PendingCount(HotkeyAddress key) => _pending.GetValueOrDefault(key)?.Count ?? 0;
    public void Cancel()
    {
        _epoch++;
        _pending.Clear();
    }

    public void CancelStarts(Func<HotkeyAddress, bool>? filter = null)
    {
        _epoch++;
        foreach (var key in _pending.Keys.Where(k => IsStart(k) && (filter == null || filter(k))).ToArray())
            _pending.Remove(key);
        ReconcileStops();
    }

    // Rehearsal has no run manager or real execution generations.
    public void Replace(IEnumerable<HotkeyBinding> bindings, Func<ContentAssetViewModel, bool> running, bool keepPending = false) =>
        ReplaceWithOwners(bindings, asset => running(asset) ? asset : null, keepPending);

    public void ReplaceWithOwners(IEnumerable<HotkeyBinding> bindings,
        Func<ContentAssetViewModel, object?> stopTarget, bool keepPending = false)
    {
        var previous = _bindings;
        _bindings = [];
        _starts.Clear();
        _stopTarget = stopTarget;
        if (!keepPending) Cancel();
        foreach (var group in bindings.GroupBy(b => b.Address))
        {
            var next = group.OrderBy(b => b.Count).ToArray();
            bool retain = keepPending && previous.TryGetValue(group.Key, out var old) && old.SequenceEqual(next);
            _bindings[group.Key] = retain ? previous[group.Key] : next;
            if (!retain) _pending.Remove(group.Key);
            foreach (var start in next.Where(b => b.Action == ScriptHotkeyAction.Start))
                _starts[start.Asset.Id] = start;
        }
        ReconcileStops();
    }

    public bool HasKey(HotkeyAddress address) => _bindings.ContainsKey(address);
    public bool IsStart(HotkeyAddress address) => _bindings.TryGetValue(address, out var bindings) &&
        bindings[0].Action == ScriptHotkeyAction.Start;
    public bool HasStart(ContentAssetViewModel saved) =>
        _starts.TryGetValue(saved.Id, out var binding) && ReferenceEquals(saved, binding.Asset);

    public bool Handles(HotkeyAddress address, long? now = null) =>
        _bindings.TryGetValue(address, out var matches) && matches.Any(b =>
            b.Action == ScriptHotkeyAction.Start || _stopTarget(b.Asset) != null || HasPendingStart(b.Asset, now ?? _now));

    private bool HasPendingStart(ContentAssetViewModel asset, long now) =>
        _starts.TryGetValue(asset.Id, out var start) &&
        _pending.TryGetValue(start.Address, out var gesture) &&
        (gesture.Exact?.Asset.Id == asset.Id || (gesture.Exact == null && gesture.CanAdvance(start, now)));

    // Partial stops target either an eligible gesture or its active run.
    // Never let an expired, cancelled or losing gesture donate taps to the
    // next run. Transfer ownership before a callback can re-enter Replace.
    private void ReconcileStops(HotkeyBinding? launching = null)
    {
        if (_pending.Count == 0) return;
        foreach (var (key, prior) in _pending.ToArray())
        {
            if (!_bindings.TryGetValue(key, out var group)) { _pending.Remove(key); continue; }
            if (group[0].Action != ScriptHotkeyAction.Stop) continue;
            var asset = group[0].Asset;
            var current = _stopTarget(asset);
            if (prior.StopOwner == null)
            {
                // A stop begun while an exact start was waiting can transfer
                // only to the run created by that start, not a manual launch.
                if (launching?.Asset.Id == asset.Id)
                    _pending[key] = prior with { StopOwner = current ?? Launching };
                else if (current != null || !HasPendingStart(asset, _now))
                    _pending.Remove(key);
            }
            else if (ReferenceEquals(prior.StopOwner, Launching) && current != null)
                _pending[key] = prior with { StopOwner = current };
            else if (!ReferenceEquals(prior.StopOwner, current))
                _pending.Remove(key);
        }
    }

    private void CancelStart(ContentAssetViewModel asset)
    {
        if (!_starts.TryGetValue(asset.Id, out var start) ||
            !_pending.TryGetValue(start.Address, out var gesture)) return;
        // An earned match wins. Otherwise preserve a shorter partial gesture:
        // stopping a triple must not swallow the first tap of a double.
        bool earned = gesture.Exact?.Asset.Id == asset.Id;
        if (!earned && !gesture.CanAdvance(start, _now)) return;
        bool shorter = _bindings[start.Address].Any(b => b.Count < start.Count && gesture.CanAdvance(b, _now));
        if (earned || gesture.Exact == null && !shorter)
        {
            _pending.Remove(start.Address);
            return;
        }
        // Preserve another script's earned match and its independent longer
        // alternatives. Never use pre-stop taps to restart the stopped script.
        var cancelled = gesture.Cancelled ?? new(StringComparer.Ordinal);
        cancelled.Add(asset.Id);
        // When the only longer alternative is gone, the earned match is
        // ready. Dispatch on the next flush/press, after the stop callback.
        int wait = _bindings[start.Address].Where(b => b.Asset.Id != asset.Id && gesture.CanAdvance(b, _now))
            .Select(b => b.WindowMs).DefaultIfEmpty().Max();
        _pending[start.Address] = gesture with { Cancelled = cancelled, WaitMs = wait };
    }

    public void Press(HotkeyAddress address, long now)
    {
        _now = now;
        if (!_bindings.TryGetValue(address, out var candidates)) return;
        if (_pending.TryGetValue(address, out var prior) && now - prior.First >= prior.WaitMs)
        {
            long epoch = _epoch;
            Finish(address, prior.Exact);
            // An action can synchronously pause listening, terminate or reload a script.
            if (epoch != _epoch || !_bindings.TryGetValue(address, out var current) || current != candidates) return;
            prior = null;
        }

        var first = candidates[0];
        bool stop = first.Action == ScriptHotkeyAction.Stop;
        object? owner = stop ? _stopTarget(first.Asset) : null;
        if (stop && owner == null && !HasPendingStart(first.Asset, now))
        {
            _pending.Remove(address);
            return;
        }
        // A fresh reservation can precede the next RunningStateChanged
        // notification. Compare tickets at the tap as well as during refresh.
        if (stop && !ReferenceEquals(prior?.StopOwner, owner)) prior = null;
        int count = (prior?.Count ?? 0) + 1;
        long started = prior?.First ?? now;
        int wait = 0;
        HotkeyBinding? exact = null;
        foreach (var candidate in candidates)
        {
            if (prior != null && !prior.CanAdvance(candidate, now)) continue;
            if (candidate.Count == count) exact = candidate;
            else if (candidate.Count > count) wait = Math.Max(wait, candidate.WindowMs);
        }
        // Remember only matches earned in their own window. Waiting for a slower
        // triple must not resurrect a double that arrived after its deadline.
        if (wait > 0)
        {
            _pending[address] = new Pending(started, count, wait, exact, prior?.Cancelled, owner);
            if (first.Action == ScriptHotkeyAction.Start && _pending.Count > 1) ReconcileStops();
        }
        else Finish(address, exact);
    }

    public void Flush(long now)
    {
        _now = now;
        ReconcileStops();
        if (_pending.Count == 0) return;
        foreach (var (key, state) in _pending.ToArray())
        {
            if (now - state.First >= state.WaitMs && ReferenceEquals(state, _pending.GetValueOrDefault(key)))
                Finish(key, state.Exact);
        }
    }

    private void Finish(HotkeyAddress address, HotkeyBinding? binding)
    {
        _pending.Remove(address);
        if (binding?.Action == ScriptHotkeyAction.Stop) CancelStart(binding.Asset);
        ReconcileStops(binding?.Action == ScriptHotkeyAction.Start ? binding : null);
        if (binding == null || binding.Action == ScriptHotkeyAction.Stop && _stopTarget(binding.Asset) == null) return;
        try { trigger(new ScriptHotkeyTrigger(binding.Asset, binding.Action)); }
        finally { ReconcileStops(); }
    }
}
