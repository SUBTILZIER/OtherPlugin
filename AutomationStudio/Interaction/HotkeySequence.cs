using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Interaction;

/// <summary>Logical presses only. Timestamps are monotonic milliseconds, captured before UI dispatch.</summary>
internal sealed class HotkeySequence(Action<ScriptHotkeyTrigger> trigger)
{
    private sealed record Pending(long First, int Count, int WaitMs, HotkeyBinding? Exact,
        HashSet<string>? Cancelled = null);
    private readonly Dictionary<HotkeyAddress, Pending> _pending = [];
    private Dictionary<HotkeyAddress, HotkeyBinding[]> _bindings = [];
    private readonly Dictionary<string, HotkeyBinding> _starts = new(StringComparer.Ordinal);
    private Func<ContentAssetViewModel, bool> _running = _ => false;

    private long _epoch;
    public bool HasPending => _pending.Count != 0;
    internal int PendingCount(HotkeyAddress key) => _pending.GetValueOrDefault(key)?.Count ?? 0;
    public void Cancel()
    {
        _epoch++;
        _pending.Clear();
    }

    public void CancelStarts()
    {
        _epoch++;
        foreach (var key in _pending.Keys.Where(IsStart).ToArray()) _pending.Remove(key);
    }

    public void Replace(IEnumerable<HotkeyBinding> bindings, Func<ContentAssetViewModel, bool> running, bool keepPending = false)
    {
        var previous = _bindings;
        _bindings = [];
        _starts.Clear();
        _running = running;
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
        foreach (var address in _pending.Keys.ToArray())
            if (!Handles(address)) _pending.Remove(address);
    }

    public bool HasKey(HotkeyAddress address) => _bindings.ContainsKey(address);
    public bool IsStart(HotkeyAddress address) => _bindings.TryGetValue(address, out var bindings) &&
        bindings[0].Action == ScriptHotkeyAction.Start;
    public bool HasStart(ContentAssetViewModel saved) =>
        _starts.TryGetValue(saved.Id, out var binding) && ReferenceEquals(saved, binding.Asset);

    public bool Handles(HotkeyAddress address) =>
        _bindings.TryGetValue(address, out var matches) && matches.Any(b =>
            b.Action == ScriptHotkeyAction.Start || _running(b.Asset) || HasPendingStart(b.Asset));

    private bool HasPendingStart(ContentAssetViewModel asset) =>
        _starts.TryGetValue(asset.Id, out var start) &&
        _pending.TryGetValue(start.Address, out var gesture) &&
        gesture.Cancelled?.Contains(asset.Id) != true &&
        (gesture.Exact?.Asset.Id == asset.Id || (gesture.Exact == null && start.Count > gesture.Count));

    private void CancelStart(ContentAssetViewModel asset)
    {
        if (!_starts.TryGetValue(asset.Id, out var start) ||
            !_pending.TryGetValue(start.Address, out var gesture)) return;
        // An earned match wins. Otherwise preserve a shorter partial gesture:
        // stopping a triple must not swallow the first tap of a double.
        bool shorter = _bindings[start.Address].Any(b => b.Count > gesture.Count &&
            b.Count < start.Count && gesture.Cancelled?.Contains(b.Asset.Id) != true);
        if (gesture.Exact?.Asset.Id == asset.Id ||
            gesture.Exact == null && start.Count > gesture.Count && !shorter)
        {
            _pending.Remove(start.Address);
            return;
        }
        // Preserve another script's earned match and its independent longer
        // alternatives. Never use pre-stop taps to restart the stopped script.
        if (start.Count <= gesture.Count) return;
        var cancelled = gesture.Cancelled ?? new(StringComparer.Ordinal);
        cancelled.Add(asset.Id);
        // When the only longer alternative is gone, the earned match is
        // ready. Dispatch on the next flush/press, after the stop callback.
        int wait = _bindings[start.Address].Where(b => b.Count > gesture.Count && !cancelled.Contains(b.Asset.Id))
            .Select(b => b.WindowMs).DefaultIfEmpty().Max();
        _pending[start.Address] = gesture with { Cancelled = cancelled, WaitMs = wait };
    }

    public void Press(HotkeyAddress address, long now)
    {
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
        if (first.Action == ScriptHotkeyAction.Stop && !_running(first.Asset) && !HasPendingStart(first.Asset))
        {
            _pending.Remove(address);
            return;
        }
        int count = (prior?.Count ?? 0) + 1;
        long started = prior?.First ?? now;
        long elapsed = now - started;
        int wait = 0;
        HotkeyBinding? exact = null;
        foreach (var candidate in candidates)
        {
            if (elapsed >= candidate.WindowMs || prior?.Cancelled?.Contains(candidate.Asset.Id) == true) continue;
            if (candidate.Count == count) exact = candidate;
            else if (candidate.Count > count) wait = Math.Max(wait, candidate.WindowMs);
        }
        // Remember only matches earned in their own window. Waiting for a slower
        // triple must not resurrect a double that arrived after its deadline.
        if (wait > 0) _pending[address] = new Pending(started, count, wait, exact, prior?.Cancelled);
        else Finish(address, exact);
    }

    public void Flush(long now)
    {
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
        if (binding == null) return;
        if (binding.Action == ScriptHotkeyAction.Stop)
        {
            // The address can serve several scripts. Only cancel the matching script's start.
            CancelStart(binding.Asset);
            if (!_running(binding.Asset)) return;
        }
        trigger(new ScriptHotkeyTrigger(binding.Asset, binding.Action));
    }
}
