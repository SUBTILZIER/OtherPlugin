using AutomationStudioWpf.Logging;
using AutomationStudioWpf.Services;
using AutomationStudioWpf.Adapters;
using AutomationStudioWpf.GraphCore;

namespace AutomationStudioWpf.Interaction;

internal enum ScriptRunStopReason
{
    GlobalHotkey,
    Toolbar,
    ApplicationExit,
}

internal sealed class ScriptRunManager : IDisposable
{
    private readonly Func<ContentAssetViewModel, CancellationToken, Task<GraphWorkspaceReadModel?>> _compileScript;
    private readonly Func<ContentAssetViewModel, GraphWorkspaceReadModel, CancellationToken, Task<Runtime.GraphExecutionResult>> _runOnce;
    private readonly Action<string> _setStatus;
    private readonly object _stateGate = new();
    private readonly object _callbackGate = new();
    private readonly Dictionary<string, ScriptRunState> _running = new(StringComparer.Ordinal);
    // Only the latest reservation may start after waiting for an old run to exit.
    // Unique tickets prevent an old continuation matching a subsequent fresh start.
    private readonly Dictionary<string, object> _pendingStarts = new(StringComparer.Ordinal);
    private bool _disposed;
    public event Action? RunningStateChanged;
    public bool IsAnyHotkeyRunActive
    {
        get
        {
            lock (_stateGate)
                return _running.Count > 0 || _pendingStarts.Count > 0;
        }
    }

    public bool IsHotkeyRunActive(ContentAssetViewModel asset) => StopTarget(asset) != null;

    // A restart owns the stop gesture as soon as it is accepted, even
    // while the previous execution is unwinding. The same ticket remains
    // valid after admission; rejected duplicate starts do not replace it.
    internal object? StopTarget(ContentAssetViewModel asset)
    {
        lock (_stateGate)
            return _pendingStarts.GetValueOrDefault(asset.Id) ?? _running.GetValueOrDefault(asset.Id)?.Ticket;
    }

    public ScriptRunManager(
        Func<ContentAssetViewModel, CancellationToken, Task<GraphWorkspaceReadModel?>> compileScript,
        Func<ContentAssetViewModel, GraphWorkspaceReadModel, CancellationToken, Task<Runtime.GraphExecutionResult>> runOnce,
        Action<string> setStatus)
    {
        _compileScript = compileScript;
        _runOnce = runOnce;
        _setStatus = setStatus;
    }

    public Task StartFromHotkeyAsync(ContentAssetViewModel asset) => StartConfiguredAsync(asset, fromHotkey: true);

    internal async Task StartConfiguredAsync(ContentAssetViewModel asset, bool fromHotkey = false)
    {
        if (RuntimeShutdownGate.IsShutdownStarted || asset.Kind != ContentAssetKind.Script || asset.IsPractice ||
            (fromHotkey && !asset.IsScriptEnabled))
            return;

        var settings = asset.RunSettings.Clone();
        settings.Normalize();
        if (fromHotkey)
        {
            string? problem = ScriptRunEdit.CheckBindings(settings, true)?.Message;
            if (settings.LoopMode == ScriptLoopMode.UntilStopped && !settings.StopHotkey.IsConfigured)
                problem ??= "循环到终止键模式必须配置终止热键。";
            if (problem != null)
            {
                string message = $"脚本未启动：{asset.Name} · {problem}";
                Logger.Warn(message);
                PublishStatus(message);
                return;
            }
        }

        ScriptRunState? existing;
        var ticket = new object();
        bool duplicateBlocked;
        lock (_stateGate)
        {
            if (_disposed || RuntimeShutdownGate.IsShutdownStarted)
                return;

            _running.TryGetValue(asset.Id, out existing);
            duplicateBlocked = settings.PreventDuplicateRun && (existing != null || _pendingStarts.ContainsKey(asset.Id));
            if (!duplicateBlocked) _pendingStarts[asset.Id] = ticket;
        }

        if (duplicateBlocked)
        {
            PublishStatus($"脚本正在运行，已忽略重复启动：{asset.Name}");
            return;
        }

        if (existing is not null)
        {
            existing.TryCancel();
            PublishStatus($"脚本已请求重启：{asset.Name}");
            try
            {
                await existing.RunningTask;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Warn($"等待旧脚本结束时发现异常，继续重启：{asset.Name}：{ex.Message}");
            }
        }

        ScriptRunState state;
        lock (_stateGate)
        {
            if (!ReferenceEquals(_pendingStarts.GetValueOrDefault(asset.Id), ticket)) return;
            _pendingStarts.Remove(asset.Id);
            if (_disposed || RuntimeShutdownGate.IsShutdownStarted) return;

            state = new ScriptRunState(asset, ticket);
            _running[asset.Id] = state;
            state.RunningTask = RunManagedStateAsync(state, settings, fromHotkey);
        }

        NotifyRunningStateChanged();
        state.Start();
        await state.RunningTask;
    }

    public bool StopFromHotkey(ContentAssetViewModel asset)
    {
        ScriptRunState? state;
        bool revoked;
        lock (_stateGate)
        {
            revoked = _pendingStarts.Remove(asset.Id);
            _running.TryGetValue(asset.Id, out state);
        }
        // Cancel outside the lock; callbacks can synchronously re-enter the manager.
        if (state?.TryCancel() != true && !revoked) return false;
        if (revoked && state is null) NotifyRunningStateChanged();

        Logger.Info($"终止热键请求停止脚本：{asset.Name}");
        PublishStatus($"正在停止脚本：{asset.Name}");
        return true;
    }

    public void StopAll(ScriptRunStopReason reason)
    {
        List<ScriptRunState> states;
        bool revoked;
        lock (_stateGate)
        {
            revoked = _pendingStarts.Count > 0;
            _pendingStarts.Clear();
            states = _running.Values.ToList();
        }
        if (revoked) NotifyRunningStateChanged();
        if (states.Count == 0) return;

        string reasonText = reason switch
        {
            ScriptRunStopReason.Toolbar => "顶部停止按钮",
            ScriptRunStopReason.ApplicationExit => "应用退出",
            _ => "终止热键",
        };
        Logger.Info($"{reasonText}请求停止全部正式运行的脚本。");
        foreach (var state in states)
            state.TryCancel();
        PublishStatus("正在停止运行中的脚本…");
    }

    internal void BeginShutdown()
    {
        List<ScriptRunState> states;
        lock (_stateGate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _pendingStarts.Clear();
            states = _running.Values.ToList();
        }

        foreach (ScriptRunState state in states)
            state.TryCancel();

        // Wait for an already-running callback to leave. New callbacks observe _disposed and no-op.
        lock (_callbackGate)
        {
        }
    }

    internal void CancelAllWithoutUi() => BeginShutdown();

    public void Dispose() => BeginShutdown();

    private async Task RunManagedStateAsync(ScriptRunState state, ScriptRunSettings settings, bool fromHotkey)
    {
        await state.WaitForStartAsync();
        try
        {
            await RunLoopAsync(state.Asset, settings, state.Cancellation.Token, fromHotkey);
        }
        catch (OperationCanceledException)
        {
            Logger.Info($"脚本已停止：{state.Asset.Name}");
            PublishStatus($"脚本已停止：{state.Asset.Name}");
        }
        catch (Exception ex)
        {
            Logger.Error($"脚本执行失败：{state.Asset.Name}：{ex.Message}");
            PublishStatus($"脚本执行失败：{state.Asset.Name}");
        }
        finally
        {
            bool removed;
            lock (_stateGate)
            {
                removed = _running.TryGetValue(state.Asset.Id, out ScriptRunState? current) &&
                          ReferenceEquals(current, state);
                if (removed)
                    _running.Remove(state.Asset.Id);
            }

            state.Dispose();
            if (removed)
                NotifyRunningStateChanged();
        }
    }

    private void NotifyRunningStateChanged()
    {
        lock (_callbackGate)
        {
            lock (_stateGate)
            {
                if (_disposed)
                    return;
            }

            try
            {
                RunningStateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Logger.Error($"刷新脚本运行状态失败：{ex.Message}");
            }
        }
    }

    private void PublishStatus(string message)
    {
        lock (_callbackGate)
        {
            lock (_stateGate)
            {
                if (_disposed)
                    return;
            }

            _setStatus(message);
        }
    }

    private async Task RunLoopAsync(ContentAssetViewModel asset, ScriptRunSettings settings, CancellationToken ct, bool fromHotkey)
    {
        if (settings.LoopMode == ScriptLoopMode.Duration && GetDuration(settings) <= TimeSpan.Zero)
        {
            Logger.Warn($"脚本循环时长无效：{asset.Name}。循环一段时间模式必须大于 0 秒。");
            PublishStatus($"脚本循环时长无效：{asset.Name}");
            return;
        }

        ct.ThrowIfCancellationRequested();
        GraphWorkspaceReadModel? readModel = await _compileScript(asset, ct);
        ct.ThrowIfCancellationRequested();
        if (readModel is null)
            return;

        // A queued restart can obtain a different revision from the one that
        // registered the hotkey. An unavailable plan is not a safe empty plan.
        if (readModel.DependencyIndex.GetMainEvent(asset.Id) != null &&
            readModel.ConfiguredPlan(asset.Id) is { Success: false } invalid)
        {
            string detail = invalid.Issues.FirstOrDefault(i => i.Severity == GraphValidationSeverity.Error)?.Message
                ?? "运行计划不可用。";
            string failure = $"脚本未启动：{asset.Name}：{detail}";
            Logger.Error(failure);
            PublishStatus(failure);
            return;
        }

        // Recheck the exact compiled snapshot even for a queued/restarted hotkey.
        bool needsProtection = fromHotkey && ContinuousInputs.NeedsStop(settings);
        Runtime.LoopBounds? proof = null;
        if (needsProtection && ContinuousInputs.Find(readModel, asset.Id, out proof) is { } input)
        {
            string message = ContinuousInputs.Message(asset.Name, input);
            Logger.Warn(message);
            PublishStatus(message);
            return;
        }

        using var budget = new Runtime.ExecutionBudget(
            settings.LoopMode == ScriptLoopMode.Duration ? GetDuration(settings) : null, ct);
        using var guard = new Runtime.HotkeyInputGuard(needsProtection, budget.Token,
            needsProtection ? (plan, library) => ContinuousInputs.ResolveBounds(proof, plan, library) : null);
        CancellationToken runToken = guard.Token;

        long iteration = 0;
        long lastYield = 0;
        Logger.Info($"正式版本开始：{asset.Name} · {asset.RunSummary}");
        Runtime.GraphExecutionResult? fatalResult = null;
        try
        {
            while (!runToken.IsCancellationRequested)
            {
                iteration++;
                if (settings.LoopMode == ScriptLoopMode.Count && iteration > settings.LoopCount)
                    break;

                if (budget.Expired) break;

                if (iteration == 1 || iteration % 100 == 0) PublishStatus($"正在运行：{asset.Name} · 第 {iteration} 次");
                Runtime.ExecutionBudget.Checkpoint(runToken);
                var result = await _runOnce(asset, readModel, runToken);
                if (!result.Success)
                {
                    fatalResult = result;
                    break;
                }

                if (settings.LoopMode == ScriptLoopMode.Count && iteration >= settings.LoopCount)
                    break;
                // Very short graphs can continuously enqueue normal-priority continuations.
                // Periodically let input/stop commands and paint work drain, without adding
                // a fixed sleep to the user's per-iteration timing.
                if (budget.ElapsedMilliseconds - lastYield >= 12 &&
                    SynchronizationContext.Current is System.Windows.Threading.DispatcherSynchronizationContext)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    lastYield = budget.ElapsedMilliseconds;
                }
            }
        }
        catch (OperationCanceledException) when (guard.Reason != null)
        {
            // The execution scope has now cleaned up all its held input.
        }
        catch (OperationCanceledException) when (budget.Expired && !ct.IsCancellationRequested)
        {
            // Share the completion status with an expiry between iterations.
        }

        if (fatalResult is { InputFailure: true })
        {
            // Already logged by the executor. A late release fault must be
            // visible even when a user stop or deadline caused the cleanup.
            PublishStatus($"脚本执行失败：{asset.Name}：{fatalResult.Message}");
            return;
        }
        if (guard.Reason is { } reason)
        {
            string message = $"「{asset.Name}」{reason}";
            Logger.Error(message);
            PublishStatus(message);
            return;
        }

        if (ct.IsCancellationRequested)
            ct.ThrowIfCancellationRequested();

        if (budget.Expired)
        {
            Logger.Info($"脚本运行时长已到：{asset.Name}");
            PublishStatus($"脚本运行时长已到：{asset.Name}");
            return;
        }

        if (fatalResult is not null)
        {
            string detail = string.IsNullOrWhiteSpace(fatalResult.Message) ? "未知执行错误" : fatalResult.Message;
            Logger.Error($"脚本执行失败：{asset.Name}：{detail}");
            PublishStatus($"脚本执行失败：{asset.Name}：{detail}");
            return;
        }

        Logger.Info($"正式版本结束：{asset.Name} · 已运行 {iteration} 次");
        PublishStatus($"脚本执行结束：{asset.Name}");
    }

    private static TimeSpan GetDuration(ScriptRunSettings settings) =>
        new(settings.DurationHours, settings.DurationMinutes, settings.DurationSeconds);

    private sealed class ScriptRunState(ContentAssetViewModel asset, object ticket) : IDisposable
    {
        private readonly object _cancellationGate = new();
        private readonly TaskCompletionSource _startSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _disposed;

        public ContentAssetViewModel Asset { get; } = asset;
        public object Ticket { get; } = ticket;

        public CancellationTokenSource Cancellation { get; } = new();

        public Task RunningTask { get; set; } = Task.CompletedTask;

        public void Start() => _startSignal.TrySetResult();

        public Task WaitForStartAsync() => _startSignal.Task;

        public bool TryCancel()
        {
            lock (_cancellationGate)
            {
                if (_disposed || Cancellation.IsCancellationRequested)
                    return false;

                Cancellation.Cancel();
                return true;
            }
        }

        public void Dispose()
        {
            lock (_cancellationGate)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _startSignal.TrySetCanceled();
                Cancellation.Dispose();
            }
        }
    }
}
