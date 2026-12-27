using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public sealed class JobCutSheetReportServiceTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 27, 0, 30, 0, DateTimeKind.Utc);
    private static readonly Guid FixedJobId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void Service_has_no_dependency_on_cutting_optimizer()
    {
        var ctorParams = typeof(JobCutSheetReportService)
            .GetConstructors()
            .SelectMany(static ctor =>
            {
                return ctor.GetParameters();
            })
            .Select(static p =>
            {
                return p.ParameterType;
            })
            .ToArray();

        Assert.DoesNotContain(typeof(ICuttingOptimizer), ctorParams);
        Assert.Equal([typeof(IJobQueryPort), typeof(ICutSheetPdfRenderer)], ctorParams);

        var fields = typeof(JobCutSheetReportService)
            .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.DoesNotContain(fields, static f =>
        {
            return typeof(ICuttingOptimizer).IsAssignableFrom(f.FieldType);
        });
    }

    [Fact]
    public async Task Empty_job_id_is_rejected_without_calling_query_port_or_renderer()
    {
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.NotFound, null, null, null, null));
        var renderer = new RecordingPdfRenderer();
        var service = new JobCutSheetReportService(queryPort, renderer);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await service.GenerateAsync(Guid.Empty);
        });

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await service.LoadReportAsync(Guid.Empty);
        });

        Assert.Equal(0, queryPort.CallCount);
        Assert.Equal(0, renderer.CallCount);
    }

    [Fact]
    public async Task NotFound_returns_not_found_without_invoking_renderer()
    {
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.NotFound, null, null, null, null));
        var renderer = new RecordingPdfRenderer();
        var service = new JobCutSheetReportService(queryPort, renderer);

        var outcome = await service.GenerateAsync(FixedJobId);

        Assert.Equal(JobCutSheetReportAvailability.NotFound, outcome.Availability);
        Assert.Null(outcome.CurrentStatus);
        Assert.Null(outcome.Document);
        Assert.Equal(1, queryPort.CallCount);
        Assert.Equal(0, renderer.CallCount);
    }

    [Theory]
    [InlineData(JobStatus.Queued)]
    [InlineData(JobStatus.Running)]
    public async Task NotTerminal_returns_not_terminal_with_status_without_invoking_renderer(JobStatus status)
    {
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.NotTerminal, status, null, null, null));
        var renderer = new RecordingPdfRenderer();
        var service = new JobCutSheetReportService(queryPort, renderer);

        var outcome = await service.GenerateAsync(FixedJobId);

        Assert.Equal(JobCutSheetReportAvailability.NotTerminal, outcome.Availability);
        Assert.Equal(status, outcome.CurrentStatus);
        Assert.Null(outcome.Document);
        Assert.Equal(1, queryPort.CallCount);
        Assert.Equal(0, renderer.CallCount);
    }

    [Theory]
    [InlineData(JobStatus.Failed, JobTerminationReason.Failed)]
    [InlineData(JobStatus.Cancelled, JobTerminationReason.Cancelled)]
    [InlineData(JobStatus.TimedOut, JobTerminationReason.TimedOut)]
    public async Task TerminalWithoutPlan_returns_terminal_without_plan_without_invoking_renderer(
        JobStatus status,
        JobTerminationReason reason)
    {
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.TerminalWithoutPlan, status, reason, null, null));
        var renderer = new RecordingPdfRenderer();
        var service = new JobCutSheetReportService(queryPort, renderer);

        var outcome = await service.GenerateAsync(FixedJobId);

        Assert.Equal(JobCutSheetReportAvailability.TerminalWithoutPlan, outcome.Availability);
        Assert.Equal(status, outcome.CurrentStatus);
        Assert.Null(outcome.Document);
        Assert.Equal(1, queryPort.CallCount);
        Assert.Equal(0, renderer.CallCount);
    }

    [Theory]
    [InlineData(JobStatus.Succeeded, JobTerminationReason.Completed, false)]
    [InlineData(JobStatus.Cancelled, JobTerminationReason.Cancelled, true)]
    [InlineData(JobStatus.TimedOut, JobTerminationReason.TimedOut, true)]
    public async Task Available_projects_committed_snapshot_and_renders_once_with_cancellation_token(
        JobStatus status,
        JobTerminationReason committedReason,
        bool expectedInterrupted)
    {
        var committed = BuildCommittedResult(status, committedReason);
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.Available, status, committedReason, null, committed));
        var renderer = new RecordingPdfRenderer();
        var service = new JobCutSheetReportService(queryPort, renderer);
        using var cts = new CancellationTokenSource();

        var outcome = await service.GenerateAsync(FixedJobId, cts.Token);

        Assert.Equal(JobCutSheetReportAvailability.Available, outcome.Availability);
        Assert.Equal(status, outcome.CurrentStatus);
        Assert.NotNull(outcome.Document);
        Assert.Equal(CutSheetPdfDocument.BuildSuggestedFileName(FixedJobId), outcome.Document!.SuggestedFileName);
        Assert.Equal(1, queryPort.CallCount);
        Assert.Equal(1, renderer.CallCount);
        Assert.Equal(cts.Token, renderer.LastToken);
        Assert.NotNull(renderer.LastModel);
        Assert.Equal(FixedJobId, renderer.LastModel!.JobId);
        Assert.Equal(status, renderer.LastModel.Status);
        Assert.Equal(committedReason, renderer.LastModel.CommittedTerminationReason);
        Assert.Equal(expectedInterrupted, renderer.LastModel.IsInterrupted);
        Assert.False(renderer.LastModel.OptimalityProven);
    }

    [Fact]
    public async Task Renderer_exceptions_propagate_unchanged()
    {
        var committed = BuildCommittedResult(JobStatus.Succeeded, JobTerminationReason.Completed);
        var queryPort = new StubJobQueryPort(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.Available, JobStatus.Succeeded, JobTerminationReason.Completed, null, committed));
        var expected = new CutSheetRenderingException("Missing glyph");
        var renderer = new RecordingPdfRenderer(exceptionToThrow: expected);
        var service = new JobCutSheetReportService(queryPort, renderer);

        var actual = await Assert.ThrowsAsync<CutSheetRenderingException>(async () =>
        {
            await service.GenerateAsync(FixedJobId);
        });

        Assert.Same(expected, actual);
    }

    [Fact]
    public void Outcome_guards_enforce_consistent_availability_and_payload()
    {
        var doc = new CutSheetPdfDocument("%PDF-1.4\n"u8.ToArray(), CutSheetPdfDocument.BuildSuggestedFileName(FixedJobId), 1);
        var model = CutSheetReportModel.FromCommittedResult(BuildCommittedResult(JobStatus.Succeeded, JobTerminationReason.Completed));

        Assert.Throws<ArgumentNullException>(() =>
        {
            return new JobCutSheetReportOutcome(JobCutSheetReportAvailability.Available, JobStatus.Succeeded, null);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            return new JobCutSheetReportOutcome(JobCutSheetReportAvailability.NotFound, null, doc);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            return new JobCutSheetReportOutcome((JobCutSheetReportAvailability)99, null, null);
        });

        Assert.Throws<ArgumentNullException>(() =>
        {
            return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.Available, JobStatus.Succeeded, null);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.NotTerminal, JobStatus.Running, model);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            return new JobCutSheetReportModelOutcome((JobCutSheetReportAvailability)99, null, null);
        });
    }

    private static CommittedJobResult BuildCommittedResult(JobStatus status, JobTerminationReason committedReason)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.Parse("100", LengthUnit.Millimeter, allowZero: false),
            LengthOperations.Parse("3", LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.Parse("10", LengthUnit.Millimeter, allowZero: true));
        var problem = CuttingProblemFactory.Create(
            "Steel",
            "Tube",
            settings,
            [new RequiredPiece("A", LengthOperations.Parse("48", LengthUnit.Millimeter, allowZero: false), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new CandidateBar([new CandidatePlacement("A", 0, LengthOperations.Parse("48", LengthUnit.Millimeter, allowZero: false))])],
                "UnitTestSolver",
                "1.0.0",
                SolverTerminationReason.Completed)).Value!;
        var limits = EffectiveExecutionLimits.Create().Value!;
        return new CommittedJobResult(
            FixedJobId,
            status,
            committedReason,
            SolverTerminationReason.Completed,
            limits,
            plan,
            FixedUtc);
    }

    private sealed class StubJobQueryPort : IJobQueryPort
    {
        private readonly CommittedJobResultReadOutcome _outcome;

        public StubJobQueryPort(CommittedJobResultReadOutcome outcome)
        {
            _outcome = outcome;
        }

        public int CallCount { get; private set; }

        public Task<JobIdempotencyLookupResult?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<JobStatusSnapshot?> GetStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<JobListPage> ListJobsAsync(JobListQuery query, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<CommittedJobResultReadOutcome> GetCommittedResultAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_outcome);
        }

        public Task<JobUsageAudit?> GetUsageAuditAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class RecordingPdfRenderer : ICutSheetPdfRenderer
    {
        private readonly Exception? _exceptionToThrow;

        public RecordingPdfRenderer(Exception? exceptionToThrow = null)
        {
            _exceptionToThrow = exceptionToThrow;
        }

        public int CallCount { get; private set; }

        public CutSheetReportModel? LastModel { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastModel = report;
            LastToken = cancellationToken;

            if (_exceptionToThrow is not null)
            {
                throw _exceptionToThrow;
            }

            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }
}
