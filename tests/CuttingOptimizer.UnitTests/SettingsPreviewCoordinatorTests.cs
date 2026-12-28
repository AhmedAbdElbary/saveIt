using System.Reflection;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.UnitTests;

public sealed class SettingsPreviewCoordinatorTests
{
    [Fact]
    public void Coordinator_has_no_optimizer_job_usage_or_persistence_dependencies()
    {
        var type = typeof(SettingsPreviewCoordinator);
        var forbiddenTokens = new[] { "Optimizer", "Job", "Usage", "Persistence", "Repository", "DbContext", "Owner", "Http" };

        foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (var parameter in ctor.GetParameters())
            {
                var relativeName = StripRootNamespace(parameter.ParameterType.FullName);
                foreach (var token in forbiddenTokens)
                {
                    Assert.DoesNotContain(token, relativeName, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            var relativeName = StripRootNamespace(field.FieldType.FullName);
            foreach (var token in forbiddenTokens)
            {
                Assert.DoesNotContain(token, relativeName, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Initial_incomplete_draft_shows_unavailable_state_without_diagram_and_provides_reference_examples()
    {
        var draft = new SettingsDraftController();
        var evaluator = new PreviewEvaluator();
        using var coordinator = new SettingsPreviewCoordinator(draft, evaluator);

        var state = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.Incomplete, state.Status);
        Assert.Null(state.CurrentResult);
        Assert.Null(state.LastValidResult);
        Assert.False(state.IsStale);
        Assert.Equal(PreviewSamplePresets.ExactFitSequenceId, state.SelectedSample.Id);
        Assert.True(state.ObjectiveComparison.IsIllustrative);
        Assert.False(state.ObjectiveComparison.IsComputedOptimum);
        Assert.True(state.BoundaryPolicyExample.IsIllustrative);
        Assert.Equal(3, state.BoundaryPolicyExample.Cases.Count);

        foreach (var key in Enum.GetValues<PreviewSettingKey>())
        {
            draft.SetActiveSetting(key);
            Assert.NotNull(coordinator.Current.ActiveFeedback);
            Assert.Equal(key, coordinator.Current.ActiveFeedback!.SettingKey);
            Assert.False(string.IsNullOrWhiteSpace(coordinator.Current.ActiveFeedback.Summary));
        }
    }

    [Fact]
    public void Valid_draft_evaluates_presets_and_preserves_sample_physical_lengths_across_unit_changes()
    {
        var draft = new SettingsDraftController();
        var evaluator = new PreviewEvaluator();
        using var coordinator = new SettingsPreviewCoordinator(draft, evaluator);

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");

        var mmState = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.Ready, mmState.Status);
        Assert.False(mmState.IsStale);
        Assert.NotNull(mmState.CurrentResult);
        Assert.Equal(PreviewEvaluationStatus.Feasible, mmState.CurrentResult!.EvaluationStatus);
        Assert.True(mmState.CurrentResult.IsIllustrative);
        Assert.False(mmState.CurrentResult.IsOptimizationResult);
        Assert.True(mmState.CurrentResult.Bar.IsMaterialBalanced);

        var mmPieceLengths = mmState.CurrentResult.SampleDemand.Select(static p => p.Length.InternalValue).ToArray();

        draft.SetUnit("cm");
        var cmState = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.Ready, cmState.Status);
        Assert.Equal("cm", cmState.CurrentResult!.Unit.Symbol);
        Assert.Equal(mmPieceLengths, cmState.CurrentResult.SampleDemand.Select(static p => p.Length.InternalValue).ToArray());
        Assert.Equal(PreviewSettingKey.Unit, cmState.EffectiveHighlightedSetting);

        draft.SetUnit("m");
        var mState = coordinator.Current;
        Assert.Equal("m", mState.CurrentResult!.Unit.Symbol);
        Assert.Equal(mmPieceLengths, mState.CurrentResult.SampleDemand.Select(static p => p.Length.InternalValue).ToArray());
        Assert.True(mState.CurrentResult.Bar.IsMaterialBalanced);
    }

    [Fact]
    public void Invalid_draft_after_valid_preview_marks_previous_diagram_stale_and_clears_current_result()
    {
        var draft = new SettingsDraftController();
        var evaluator = new PreviewEvaluator();
        using var coordinator = new SettingsPreviewCoordinator(draft, evaluator);

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        draft.SetActualCutBoundaryPolicy("AllowPartialKerfAtStockEnd");
        var priorRevision = coordinator.Current.InputRevision;
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);
        Assert.NotNull(coordinator.Current.CurrentResult);

        // Incompatible policy: conservative + AllowPartialKerfAtStockEnd.
        draft.SetKerfAccountingMode("ConservativePerPiece");

        var invalidState = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.InvalidDraft, invalidState.Status);
        Assert.Null(invalidState.CurrentResult);
        Assert.NotNull(invalidState.LastValidResult);
        Assert.True(invalidState.IsStale);
        Assert.Equal(priorRevision, invalidState.LastValidResult!.InputRevision);
        Assert.Contains("STALE", invalidState.TextSummary, StringComparison.OrdinalIgnoreCase);

        // Recovering to valid clears stale flag and produces a fresh current result.
        draft.SetActualCutBoundaryPolicy("RequireFullKerf");
        var recovered = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.Ready, recovered.Status);
        Assert.False(recovered.IsStale);
        Assert.NotNull(recovered.CurrentResult);
        Assert.Equal(PreviewEvaluationStatus.Infeasible, recovered.CurrentResult!.EvaluationStatus);
    }

    [Fact]
    public async Task Out_of_order_async_responses_from_older_draft_revision_are_discarded()
    {
        var evaluator = new PreviewEvaluator();
        var pending = new List<(PreviewEvaluationRequest Request, TaskCompletionSource<CreationResult<PreviewEvaluationResult>> Tcs)>();
        var stateChanges = 0;

        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                var tcs = new TaskCompletionSource<CreationResult<PreviewEvaluationResult>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Add((request, tcs));
                return tcs.Task;
            });
        coordinator.StateChanged += _ =>
        {
            Interlocked.Increment(ref stateChanges);
        };

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        var rev1 = draft.InputRevision;
        var rev1Task = coordinator.RefreshAsync();

        draft.SetStockLength("200");
        var rev2 = draft.InputRevision;
        var rev2Task = coordinator.RefreshAsync();
        Assert.True(rev2 > rev1);

        var rev1Entry = pending.Last(p => p.Request.InputRevision == rev1);
        var rev2Entry = pending.Last(p => p.Request.InputRevision == rev2);

        // Complete newer revision (rev2) first and await the coordinator task.
        rev2Entry.Tcs.SetResult(evaluator.Evaluate(rev2Entry.Request));
        await rev2Task;
        var stateChangesAfterRev2 = Volatile.Read(ref stateChanges);
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);
        Assert.Equal(rev2, coordinator.Current.CurrentResult!.InputRevision);
        Assert.Equal(
            LengthOperations.Parse("200", LengthUnit.Millimeter, allowZero: false).InternalValue,
            coordinator.Current.CurrentResult.Bar.StockLength.InternalValue);

        // Complete older revision (rev1) afterwards and await its coordinator task — MUST be discarded without firing StateChanged.
        rev1Entry.Tcs.SetResult(evaluator.Evaluate(rev1Entry.Request));
        await rev1Task;

        Assert.Equal(stateChangesAfterRev2, Volatile.Read(ref stateChanges));
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);
        Assert.Equal(rev2, coordinator.Current.CurrentResult!.InputRevision);
        Assert.Equal(
            LengthOperations.Parse("200", LengthUnit.Millimeter, allowZero: false).InternalValue,
            coordinator.Current.CurrentResult.Bar.StockLength.InternalValue);
    }

    [Fact]
    public async Task Out_of_order_async_responses_for_sample_switches_at_same_draft_revision_are_discarded()
    {
        var evaluator = new PreviewEvaluator();
        var pending = new List<(PreviewEvaluationRequest Request, TaskCompletionSource<CreationResult<PreviewEvaluationResult>> Tcs)>();
        var stateChanges = 0;

        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                var tcs = new TaskCompletionSource<CreationResult<PreviewEvaluationResult>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Add((request, tcs));
                return tcs.Task;
            });
        coordinator.StateChanged += _ =>
        {
            Interlocked.Increment(ref stateChanges);
        };

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        var draftRevision = draft.InputRevision;
        var olderTask = coordinator.RefreshAsync();
        var olderEntry = pending[^1];

        var sampleSwitchTask = coordinator.SelectSampleAsync(PreviewSamplePresets.NearEndBoundaryId);
        var newerEntry = pending[^1];
        Assert.Equal(draftRevision, olderEntry.Request.InputRevision);
        Assert.Equal(draftRevision, newerEntry.Request.InputRevision);

        // Resolve second sample request (near-end 99 mm) first and await its coordinator task.
        newerEntry.Tcs.SetResult(evaluator.Evaluate(newerEntry.Request));
        await sampleSwitchTask;
        var stateChangesAfterNewer = Volatile.Read(ref stateChanges);
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);
        Assert.Equal(PreviewSamplePresets.NearEndBoundaryId, coordinator.Current.SelectedSample.Id);
        Assert.Single(coordinator.Current.CurrentResult!.SampleDemand);

        // Late completion of first sample request (exact-fit 48/49 mm) MUST be discarded without firing StateChanged.
        olderEntry.Tcs.SetResult(evaluator.Evaluate(olderEntry.Request));
        await olderTask;

        Assert.Equal(stateChangesAfterNewer, Volatile.Read(ref stateChanges));
        Assert.Equal(PreviewSamplePresets.NearEndBoundaryId, coordinator.Current.SelectedSample.Id);
        Assert.Single(coordinator.Current.CurrentResult!.SampleDemand);
        Assert.Equal(PreviewEvaluationStatus.Infeasible, coordinator.Current.CurrentResult.EvaluationStatus);
    }

    [Fact]
    public async Task Late_success_after_draft_becomes_invalid_cannot_clear_invalid_or_stale_state()
    {
        var evaluator = new PreviewEvaluator();
        PreviewEvaluationRequest? capturedRequest = null;
        var tcs = new TaskCompletionSource<CreationResult<PreviewEvaluationResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                capturedRequest = request;
                return tcs.Task;
            });

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        Assert.NotNull(capturedRequest);

        // Draft becomes invalid before the in-flight response arrives.
        draft.SetBladeWidth("0.001");
        Assert.Equal(SettingsPreviewStatus.InvalidDraft, coordinator.Current.Status);

        tcs.SetResult(evaluator.Evaluate(capturedRequest!));
        await Task.Delay(50);

        Assert.Equal(SettingsPreviewStatus.InvalidDraft, coordinator.Current.Status);
        Assert.Null(coordinator.Current.CurrentResult);
        Assert.Null(coordinator.Current.LastValidResult);
    }

    [Fact]
    public async Task Evaluation_failure_and_exceptions_surface_explicitly_and_mark_prior_preview_stale()
    {
        var evaluator = new PreviewEvaluator();
        var mode = 0;

        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                if (mode == 0)
                {
                    return Task.FromResult(evaluator.Evaluate(request));
                }

                if (mode == 1)
                {
                    return Task.FromResult(CreationResult<PreviewEvaluationResult>.Failure(
                        [new ValidationError("preview", "Simulated server rejection.")]));
                }

                return Task.FromException<CreationResult<PreviewEvaluationResult>>(
                    new InvalidOperationException("Simulated backend error."));
            });

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);

        mode = 1;
        await coordinator.RefreshAsync();
        Assert.Equal(SettingsPreviewStatus.EvaluationError, coordinator.Current.Status);
        Assert.Null(coordinator.Current.CurrentResult);
        Assert.True(coordinator.Current.IsStale);
        Assert.Contains("Simulated server rejection.", coordinator.Current.FailureMessage, StringComparison.Ordinal);

        mode = 2;
        await coordinator.RefreshAsync();
        Assert.Equal(SettingsPreviewStatus.EvaluationError, coordinator.Current.Status);
        Assert.Null(coordinator.Current.CurrentResult);
        Assert.True(coordinator.Current.IsStale);
        Assert.Contains("Simulated backend error.", coordinator.Current.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rejection")]
    [InlineData("exception")]
    [InlineData("revision-mismatch")]
    public async Task Focus_change_during_pending_failed_evaluation_is_preserved_in_error_state(string failureKind)
    {
        var evaluator = new PreviewEvaluator();
        PreviewEvaluationRequest? capturedRequest = null;
        var tcs = new TaskCompletionSource<CreationResult<PreviewEvaluationResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                capturedRequest = request;
                return tcs.Task;
            });

        draft.SetActiveSetting(PreviewSettingKey.StockLength);
        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        Assert.Equal(PreviewSettingKey.StockLength, capturedRequest!.ActiveSetting);

        draft.SetActiveSetting(PreviewSettingKey.Objective);

        switch (failureKind)
        {
            case "rejection":
                tcs.SetResult(CreationResult<PreviewEvaluationResult>.Failure(
                    [new ValidationError("preview", "Simulated server rejection.")]));
                break;
            case "exception":
                tcs.SetException(new InvalidOperationException("Simulated backend error."));
                break;
            default:
                var evaluated = evaluator.Evaluate(capturedRequest).Value!;
                tcs.SetResult(CreationResult<PreviewEvaluationResult>.Success(
                    evaluated with { InputRevision = capturedRequest.InputRevision + 99 }));
                break;
        }

        await WaitUntilAsync(() => coordinator.Current.Status == SettingsPreviewStatus.EvaluationError);

        var state = coordinator.Current;
        Assert.Equal(PreviewSettingKey.Objective, state.ActiveSetting);
        Assert.Equal(PreviewSettingKey.Objective, state.EffectiveHighlightedSetting);
        Assert.Equal(PreviewSettingKey.Objective, state.ActiveFeedback!.SettingKey);
    }

    [Fact]
    public async Task Mismatched_response_revision_is_rejected_as_evaluation_error()
    {
        var evaluator = new PreviewEvaluator();
        var draft = new SettingsDraftController();
        using var coordinator = new SettingsPreviewCoordinator(
            draft,
            (request, _) =>
            {
                var evaluated = evaluator.Evaluate(request).Value!;
                var mismatched = evaluated with { InputRevision = request.InputRevision + 99 };
                return Task.FromResult(CreationResult<PreviewEvaluationResult>.Success(mismatched));
            });

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        await Task.Delay(50);

        Assert.Equal(SettingsPreviewStatus.EvaluationError, coordinator.Current.Status);
        Assert.Null(coordinator.Current.CurrentResult);
        Assert.Contains("did not match", coordinator.Current.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reset_clears_current_result_and_active_setting_and_marks_prior_diagram_stale()
    {
        var draft = new SettingsDraftController();
        var evaluator = new PreviewEvaluator();
        using var coordinator = new SettingsPreviewCoordinator(draft, evaluator);

        ApplyValidMmDraft(draft, stockLength: "100", bladeWidth: "3", kerfMode: "ActualCut", minReusable: "10");
        draft.SetActiveSetting(PreviewSettingKey.BladeWidth);
        Assert.Equal(SettingsPreviewStatus.Ready, coordinator.Current.Status);

        draft.Reset();
        var resetState = coordinator.Current;
        Assert.Equal(SettingsPreviewStatus.Incomplete, resetState.Status);
        Assert.Null(resetState.CurrentResult);
        Assert.Null(resetState.ActiveSetting);
        Assert.Null(resetState.EffectiveHighlightedSetting);
        Assert.True(resetState.IsStale);
    }

    private static void ApplyValidMmDraft(
        SettingsDraftController draft,
        string stockLength,
        string bladeWidth,
        string kerfMode,
        string minReusable)
    {
        draft.ApplyDraft(new SettingsDraftInput
        {
            Unit = "mm",
            StockLength = stockLength,
            BladeWidth = bladeWidth,
            KerfAccountingMode = kerfMode,
            ActualCutBoundaryPolicy = nameof(ActualCutBoundaryPolicy.RequireFullKerf),
            StartTrim = "0",
            EndTrim = "0",
            MinReusableRemnant = minReusable,
            Objective = nameof(OptimizationObjective.BarsThenWaste)
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for coordinator state update.");
    }

    private static string StripRootNamespace(string? fullName)
    {
        if (string.IsNullOrEmpty(fullName))
        {
            return string.Empty;
        }

        return fullName.Replace("CuttingOptimizer.", string.Empty, StringComparison.Ordinal);
    }
}
