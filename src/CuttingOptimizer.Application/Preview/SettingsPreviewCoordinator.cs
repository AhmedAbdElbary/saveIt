using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Preview;

/// <summary>Lifecycle status of the live illustrative preview panel.</summary>
public enum SettingsPreviewStatus
{
    Incomplete,
    InvalidDraft,
    Evaluating,
    Ready,
    EvaluationError
}

/// <summary>Immutable state snapshot published by <see cref="SettingsPreviewCoordinator"/>.</summary>
public sealed record SettingsPreviewState(
    SettingsPreviewStatus Status,
    long InputRevision,
    long RequestSequence,
    PreviewSettingKey? ActiveSetting,
    PreviewSettingKey? EffectiveHighlightedSetting,
    PreviewSamplePreset SelectedSample,
    PreviewEvaluationResult? CurrentResult,
    PreviewEvaluationResult? LastValidResult,
    bool IsStale,
    IReadOnlyList<SettingsDraftFieldError> ValidationErrors,
    IReadOnlyList<ValidationError> EvaluationErrors,
    string? FailureMessage,
    bool IsEvaluating,
    PreviewSettingFeedback? ActiveFeedback,
    PreviewObjectiveWorkedComparison ObjectiveComparison,
    PreviewBoundaryPolicyExample BoundaryPolicyExample,
    string TextSummary)
{
    /// <summary>Result to render visually: current valid evaluation, or retained prior result solely when labeled stale.</summary>
    public PreviewEvaluationResult? DisplayedResult
    {
        get
        {
            return CurrentResult ?? LastValidResult;
        }
    }
}

/// <summary>
/// Coordinates <see cref="SettingsDraftController"/> edits, sample preset selection, focus highlights,
/// and bounded server-side preview evaluation with monotonic (requestSequence, inputRevision) gating
/// so older asynchronous responses can never overwrite newer settings or sample selections (TA-026).
/// Has zero dependencies on optimizer, job, persistence, or usage services.
/// </summary>
public sealed class SettingsPreviewCoordinator : IDisposable
{
    private static readonly string[] RequiredFieldPaths =
    [
        SettingsDraftFieldPaths.Unit,
        SettingsDraftFieldPaths.StockLength,
        SettingsDraftFieldPaths.BladeWidth,
        SettingsDraftFieldPaths.KerfAccountingMode,
        SettingsDraftFieldPaths.MinReusableRemnant
    ];

    private readonly object _sync = new();
    private readonly SettingsDraftController _draft;
    private readonly Func<PreviewEvaluationRequest, CancellationToken, Task<CreationResult<PreviewEvaluationResult>>> _evaluatorAsync;
    private readonly PreviewObjectiveWorkedComparison _referenceObjectiveComparison;
    private readonly PreviewBoundaryPolicyExample _referenceBoundaryPolicyExample;

    private PreviewSamplePreset _selectedSample;
    private PreviewSettingKey? _lastChangedSetting;
    private SettingsDraftInput _lastDraftValues;
    private long _latestDraftRevision;
    private long _latestRequestSequence;
    private PreviewEvaluationResult? _lastValidResult;
    private CancellationTokenSource? _inFlightCts;
    private SettingsPreviewState _current;
    private bool _disposed;

    /// <summary>Initializes a coordinator invoking the supplied <see cref="PreviewEvaluator"/> in-process.</summary>
    public SettingsPreviewCoordinator(
        SettingsDraftController draft,
        PreviewEvaluator evaluator,
        PreviewSamplePreset? initialSample = null)
        : this(draft, WrapEvaluator(evaluator), initialSample)
    {
    }

    /// <summary>Initializes a coordinator with an injectable asynchronous evaluation delegate.</summary>
    public SettingsPreviewCoordinator(
        SettingsDraftController draft,
        Func<PreviewEvaluationRequest, CancellationToken, Task<CreationResult<PreviewEvaluationResult>>> evaluatorAsync,
        PreviewSamplePreset? initialSample = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(evaluatorAsync);

        _draft = draft;
        _evaluatorAsync = evaluatorAsync;
        _selectedSample = initialSample ?? PreviewSamplePresets.Default;
        _referenceObjectiveComparison = PreviewEvaluator.GetReferenceObjectiveComparison();
        _referenceBoundaryPolicyExample = PreviewEvaluator.GetReferenceBoundaryPolicyExample();

        var initialSnapshot = _draft.Current;
        _lastDraftValues = initialSnapshot.Values;
        _latestDraftRevision = initialSnapshot.InputRevision;
        _current = BuildUnavailableState(
            SettingsPreviewStatus.Incomplete,
            initialSnapshot,
            requestSequence: 0,
            selectedSample: _selectedSample,
            lastValidResult: null,
            highlightedSetting: initialSnapshot.ActiveSetting,
            evaluationErrors: Array.Empty<ValidationError>(),
            failureMessage: null);

        _draft.Changed += HandleDraftChanged;
        _draft.ActiveSettingChanged += HandleActiveSettingChanged;

        if (initialSnapshot.IsValid)
        {
            _ = DispatchEvaluation(initialSnapshot);
        }
        else if (HasNonBlankRequiredError(initialSnapshot))
        {
            _current = BuildUnavailableState(
                SettingsPreviewStatus.InvalidDraft,
                initialSnapshot,
                requestSequence: 0,
                selectedSample: _selectedSample,
                lastValidResult: null,
                highlightedSetting: initialSnapshot.ActiveSetting,
                evaluationErrors: Array.Empty<ValidationError>(),
                failureMessage: null);
        }
    }

    /// <summary>Raised whenever preview state, status, highlights, or evaluated geometry change.</summary>
    public event Action<SettingsPreviewState>? StateChanged;

    /// <summary>Latest immutable preview state snapshot.</summary>
    public SettingsPreviewState Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    /// <summary>Switches the active illustrative sample preset by ID without mutating draft settings.</summary>
    public Task SelectSampleAsync(string? sampleId)
    {
        if (!PreviewSamplePresets.TryGetById(sampleId, out var preset) || preset is null)
        {
            return Task.CompletedTask;
        }

        return SelectSampleAsync(preset);
    }

    /// <summary>Switches the active illustrative sample preset without mutating draft settings.</summary>
    public Task SelectSampleAsync(PreviewSamplePreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        SettingsDraftSnapshot snapshot;
        lock (_sync)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            if (string.Equals(_selectedSample.Id, preset.Id, StringComparison.Ordinal))
            {
                return Task.CompletedTask;
            }

            _selectedSample = preset;
            snapshot = _draft.Current;
        }

        return DispatchEvaluation(snapshot);
    }

    /// <summary>Forces a fresh evaluation for the current draft snapshot and selected sample preset.</summary>
    public Task RefreshAsync()
    {
        SettingsDraftSnapshot snapshot;
        lock (_sync)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            snapshot = _draft.Current;
        }

        return DispatchEvaluation(snapshot);
    }

    /// <summary>Unsubscribes from the draft controller and cancels any in-flight evaluation.</summary>
    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ctsToCancel = _inFlightCts;
            _inFlightCts = null;
        }

        _draft.Changed -= HandleDraftChanged;
        _draft.ActiveSettingChanged -= HandleActiveSettingChanged;

        if (ctsToCancel is not null)
        {
            ctsToCancel.Cancel();
            ctsToCancel.Dispose();
        }
    }

    private void HandleDraftChanged(SettingsDraftSnapshot snapshot)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (snapshot.InputRevision == 0 || HasDraftReset(_lastDraftValues, snapshot.Values))
            {
                _lastChangedSetting = snapshot.ActiveSetting;
            }
            else
            {
                var changedSetting = DetectSingleChangedSetting(_lastDraftValues, snapshot.Values);
                if (changedSetting is not null)
                {
                    _lastChangedSetting = changedSetting;
                }
            }

            _lastDraftValues = snapshot.Values;
        }

        _ = DispatchEvaluation(snapshot);
    }

    private void HandleActiveSettingChanged(PreviewSettingKey? activeSetting)
    {
        SettingsPreviewState? nextState = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _lastChangedSetting = activeSetting;
            var highlighted = activeSetting;
            var feedback = ResolveActiveFeedback(highlighted, _current.CurrentResult, _draft.ServerLimits);
            nextState = _current with
            {
                ActiveSetting = activeSetting,
                EffectiveHighlightedSetting = highlighted,
                ActiveFeedback = feedback
            };
            _current = nextState;
        }

        if (nextState is not null)
        {
            RaiseStateChanged(nextState);
        }
    }

    private Task DispatchEvaluation(SettingsDraftSnapshot snapshot)
    {
        CancellationTokenSource? previousCts;
        CancellationTokenSource? nextCts = null;
        long requestSequence;
        PreviewEvaluationRequest? request = null;
        SettingsPreviewState immediateState;

        lock (_sync)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            previousCts = _inFlightCts;
            _inFlightCts = null;

            _latestDraftRevision = snapshot.InputRevision;
            _latestRequestSequence++;
            requestSequence = _latestRequestSequence;

            var highlighted = snapshot.ActiveSetting ?? _lastChangedSetting;

            if (!snapshot.IsValid || snapshot.ValidatedDraft is not { } valid)
            {
                var status = HasNonBlankRequiredError(snapshot)
                    ? SettingsPreviewStatus.InvalidDraft
                    : SettingsPreviewStatus.Incomplete;
                immediateState = BuildUnavailableState(
                    status,
                    snapshot,
                    requestSequence,
                    _selectedSample,
                    _lastValidResult,
                    highlighted,
                    Array.Empty<ValidationError>(),
                    failureMessage: null);
                _current = immediateState;
            }
            else
            {
                nextCts = new CancellationTokenSource();
                _inFlightCts = nextCts;

                request = new PreviewEvaluationRequest(
                    snapshot.InputRevision,
                    valid.Settings,
                    _selectedSample.Demand,
                    valid.RequestedLimits,
                    snapshot.ActiveSetting,
                    _selectedSample.Label);

                immediateState = _current with
                {
                    Status = SettingsPreviewStatus.Evaluating,
                    InputRevision = snapshot.InputRevision,
                    RequestSequence = requestSequence,
                    ActiveSetting = snapshot.ActiveSetting,
                    EffectiveHighlightedSetting = highlighted,
                    SelectedSample = _selectedSample,
                    CurrentResult = null,
                    LastValidResult = _lastValidResult,
                    IsStale = _lastValidResult is not null,
                    IsEvaluating = true,
                    ValidationErrors = Array.Empty<SettingsDraftFieldError>(),
                    EvaluationErrors = Array.Empty<ValidationError>(),
                    FailureMessage = null,
                    ActiveFeedback = ResolveActiveFeedback(highlighted, null, _draft.ServerLimits),
                    TextSummary = BuildEvaluatingSummary(_selectedSample, snapshot.InputRevision)
                        + (_lastValidResult is not null
                            ? " Previous valid preview is shown as STALE and does not represent the pending evaluation."
                            : string.Empty)
                };
                _current = immediateState;
            }
        }

        if (previousCts is not null)
        {
            previousCts.Cancel();
            previousCts.Dispose();
        }

        RaiseStateChanged(immediateState);

        if (request is null || nextCts is null)
        {
            return Task.CompletedTask;
        }

        return ExecuteEvaluationAsync(request, requestSequence, snapshot, nextCts);
    }

    private async Task ExecuteEvaluationAsync(
        PreviewEvaluationRequest request,
        long requestSequence,
        SettingsDraftSnapshot snapshot,
        CancellationTokenSource cts)
    {
        CreationResult<PreviewEvaluationResult>? outcome = null;
        string? exceptionMessage = null;
        var cancelled = false;

        try
        {
            outcome = await _evaluatorAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            exceptionMessage = $"Preview evaluation failed: {ex.Message}";
        }

        if (cancelled)
        {
            return;
        }

        SettingsPreviewState? nextState = null;
        CancellationTokenSource? ctsToDispose = null;

        lock (_sync)
        {
            if (ReferenceEquals(_inFlightCts, cts))
            {
                _inFlightCts = null;
                ctsToDispose = cts;
            }

            // Focus can change without a new input revision, so resolve it at completion time.
            var activeSetting = _draft.ActiveSetting;
            var highlighted = activeSetting ?? _lastChangedSetting;
            var completionSnapshot = snapshot with { ActiveSetting = activeSetting };

            // Discard stale or out-of-order responses that no longer match the newest revision/request.
            if (_disposed
                || requestSequence != _latestRequestSequence
                || request.InputRevision != _latestDraftRevision)
            {
                nextState = null;
            }
            else if (exceptionMessage is not null)
            {
                nextState = BuildUnavailableState(
                    SettingsPreviewStatus.EvaluationError,
                    completionSnapshot,
                    requestSequence,
                    _selectedSample,
                    _lastValidResult,
                    highlighted,
                    Array.Empty<ValidationError>(),
                    exceptionMessage);
                _current = nextState;
            }
            else if (outcome is null || !outcome.IsSuccess || outcome.Value is null)
            {
                var evalErrors = outcome?.Errors ?? Array.AsReadOnly(new[] { new ValidationError("preview", "Preview evaluation returned no result.") });
                var failureMessage = BuildEvaluationErrorMessage(evalErrors);
                nextState = BuildUnavailableState(
                    SettingsPreviewStatus.EvaluationError,
                    completionSnapshot,
                    requestSequence,
                    _selectedSample,
                    _lastValidResult,
                    highlighted,
                    evalErrors,
                    failureMessage);
                _current = nextState;
            }
            else if (outcome.Value.InputRevision != request.InputRevision)
            {
                var mismatchMessage = $"Preview response revision ({outcome.Value.InputRevision}) did not match requested revision ({request.InputRevision}).";
                nextState = BuildUnavailableState(
                    SettingsPreviewStatus.EvaluationError,
                    completionSnapshot,
                    requestSequence,
                    _selectedSample,
                    _lastValidResult,
                    highlighted,
                    Array.Empty<ValidationError>(),
                    mismatchMessage);
                _current = nextState;
            }
            else
            {
                var result = outcome.Value;
                _lastValidResult = result;
                nextState = new SettingsPreviewState(
                    SettingsPreviewStatus.Ready,
                    result.InputRevision,
                    requestSequence,
                    activeSetting,
                    highlighted,
                    _selectedSample,
                    result,
                    result,
                    IsStale: false,
                    Array.Empty<SettingsDraftFieldError>(),
                    Array.Empty<ValidationError>(),
                    FailureMessage: null,
                    IsEvaluating: false,
                    ResolveActiveFeedback(highlighted, result, _draft.ServerLimits),
                    result.ObjectiveWorkedComparison,
                    result.BoundaryPolicyExample,
                    result.TextSummary);
                _current = nextState;
            }
        }

        ctsToDispose?.Dispose();

        if (nextState is not null)
        {
            RaiseStateChanged(nextState);
        }
    }

    private SettingsPreviewState BuildUnavailableState(
        SettingsPreviewStatus status,
        SettingsDraftSnapshot snapshot,
        long requestSequence,
        PreviewSamplePreset selectedSample,
        PreviewEvaluationResult? lastValidResult,
        PreviewSettingKey? highlightedSetting,
        IReadOnlyList<ValidationError> evaluationErrors,
        string? failureMessage)
    {
        var isStale = lastValidResult is not null;
        var summary = status switch
        {
            SettingsPreviewStatus.Incomplete => isStale
                ? $"Preview unavailable: required settings are incomplete. Previous valid preview for {lastValidResult!.SampleLabel} is shown as STALE and does not reflect the current draft."
                : "Preview unavailable: complete the required settings (unit, stock length, blade width, kerf accounting mode, and minimum reusable remnant) to evaluate the illustrative sample.",
            SettingsPreviewStatus.InvalidDraft => isStale
                ? $"Preview invalid: current settings contain validation errors. Previous valid preview for {lastValidResult!.SampleLabel} is shown as STALE and does not reflect the current invalid settings."
                : "Preview invalid: fix the highlighted configuration errors. No plausible diagram is drawn from silent defaults.",
            SettingsPreviewStatus.EvaluationError => isStale
                ? $"{failureMessage ?? "Preview evaluation failed."} Previous valid preview for {lastValidResult!.SampleLabel} is shown as STALE and does not reflect the current settings."
                : failureMessage ?? "Preview evaluation failed.",
            _ => "Preview unavailable."
        };

        return new SettingsPreviewState(
            status,
            snapshot.InputRevision,
            requestSequence,
            snapshot.ActiveSetting,
            highlightedSetting,
            selectedSample,
            CurrentResult: null,
            lastValidResult,
            isStale,
            snapshot.Errors,
            evaluationErrors,
            failureMessage,
            IsEvaluating: false,
            ResolveActiveFeedback(highlightedSetting, null, _draft.ServerLimits),
            _referenceObjectiveComparison,
            _referenceBoundaryPolicyExample,
            summary);
    }

    private static PreviewSettingFeedback? ResolveActiveFeedback(
        PreviewSettingKey? highlightedSetting,
        PreviewEvaluationResult? currentResult,
        ServerLimits serverLimits)
    {
        if (highlightedSetting is not { } key)
        {
            return null;
        }

        if (currentResult is not null)
        {
            foreach (var item in currentResult.SettingFeedback)
            {
                if (item.SettingKey == key)
                {
                    return item;
                }
            }
        }

        return PreviewEvaluator.GetReferenceSettingFeedback(key, serverLimits);
    }

    private static bool HasNonBlankRequiredError(SettingsDraftSnapshot snapshot)
    {
        foreach (var error in snapshot.Errors)
        {
            if (!IsBlankRequiredFieldError(snapshot, error.Field))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlankRequiredFieldError(SettingsDraftSnapshot snapshot, string fieldPath)
    {
        if (!Array.Exists(RequiredFieldPaths, path => string.Equals(path, fieldPath, StringComparison.Ordinal)))
        {
            return false;
        }

        var values = snapshot.Values;
        return fieldPath switch
        {
            SettingsDraftFieldPaths.Unit => values.Unit.Length == 0,
            SettingsDraftFieldPaths.StockLength => values.StockLength.Length == 0,
            SettingsDraftFieldPaths.BladeWidth => values.BladeWidth.Length == 0,
            SettingsDraftFieldPaths.KerfAccountingMode => values.KerfAccountingMode.Length == 0,
            SettingsDraftFieldPaths.MinReusableRemnant => values.MinReusableRemnant.Length == 0,
            _ => false
        };
    }

    private static bool HasDraftReset(SettingsDraftInput previous, SettingsDraftInput next)
    {
        var initial = SettingsDraftInput.CreateInitial();
        return Equals(next, initial) && !Equals(previous, initial);
    }

    private static Func<PreviewEvaluationRequest, CancellationToken, Task<CreationResult<PreviewEvaluationResult>>> WrapEvaluator(
        PreviewEvaluator evaluator)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        return (request, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(evaluator.Evaluate(request));
        };
    }

    private static PreviewSettingKey? DetectSingleChangedSetting(SettingsDraftInput previous, SettingsDraftInput next)
    {
        if (!string.Equals(previous.Unit, next.Unit, StringComparison.Ordinal))
        {
            return PreviewSettingKey.Unit;
        }

        PreviewSettingKey? changed = null;
        var changeCount = 0;

        CheckField(previous.StockLength, next.StockLength, PreviewSettingKey.StockLength, ref changed, ref changeCount);
        CheckField(previous.BladeWidth, next.BladeWidth, PreviewSettingKey.BladeWidth, ref changed, ref changeCount);
        CheckField(previous.KerfAccountingMode, next.KerfAccountingMode, PreviewSettingKey.KerfAccountingMode, ref changed, ref changeCount);
        CheckField(previous.ActualCutBoundaryPolicy, next.ActualCutBoundaryPolicy, PreviewSettingKey.ActualCutBoundaryPolicy, ref changed, ref changeCount);
        CheckField(previous.StartTrim, next.StartTrim, PreviewSettingKey.StartTrim, ref changed, ref changeCount);
        CheckField(previous.EndTrim, next.EndTrim, PreviewSettingKey.EndTrim, ref changed, ref changeCount);
        CheckField(previous.MinReusableRemnant, next.MinReusableRemnant, PreviewSettingKey.MinReusableRemnant, ref changed, ref changeCount);
        CheckField(previous.Objective, next.Objective, PreviewSettingKey.Objective, ref changed, ref changeCount);
        CheckField(
            $"{previous.RequestedCandidateEvaluations}|{previous.RequestedExecutionTime}",
            $"{next.RequestedCandidateEvaluations}|{next.RequestedExecutionTime}",
            PreviewSettingKey.RequestedLimits,
            ref changed,
            ref changeCount);

        return changeCount == 1 ? changed : null;
    }

    private static void CheckField(
        string previous,
        string next,
        PreviewSettingKey key,
        ref PreviewSettingKey? changed,
        ref int changeCount)
    {
        if (!string.Equals(previous, next, StringComparison.Ordinal))
        {
            changed = key;
            changeCount++;
        }
    }

    private static string BuildEvaluatingSummary(PreviewSamplePreset sample, long inputRevision)
    {
        return $"Evaluating illustrative preview for {sample.Label} (revision {inputRevision}).";
    }

    private static string BuildEvaluationErrorMessage(IReadOnlyList<ValidationError> errors)
    {
        if (errors.Count == 0)
        {
            return "Preview evaluation failed.";
        }

        var parts = new List<string>(errors.Count);
        foreach (var error in errors)
        {
            parts.Add($"{error.Field}: {error.Reason}");
        }

        return $"Preview evaluation failed: {string.Join("; ", parts)}";
    }

    private void RaiseStateChanged(SettingsPreviewState state)
    {
        StateChanged?.Invoke(state);
    }
}
