namespace CuttingOptimizer.Web.Configuration;

/// <summary>Startup-validated resource bounds for saved-result PDF rendering (TA-030), separate from OptimizationLimits.</summary>
internal sealed class ReportRenderingOptions
{
    public const string SectionName = "ReportRendering";
    public const int DefaultMaxConcurrentRenders = 2;
    public const int DefaultMaxPdfBytes = 26_214_400; // 25 MiB
    public static readonly TimeSpan DefaultAcquireWaitTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultRenderTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Maximum number of PDF renders executing concurrently in this host process.</summary>
    public int MaxConcurrentRenders { get; set; } = DefaultMaxConcurrentRenders;

    /// <summary>Maximum time a request waits for a free render slot before returning 503 report_renderer_busy.</summary>
    public TimeSpan AcquireWaitTimeout { get; set; } = DefaultAcquireWaitTimeout;

    /// <summary>Cooperative timeout budget applied to PDF rendering before returning 504 report_render_timeout.</summary>
    public TimeSpan RenderTimeout { get; set; } = DefaultRenderTimeout;

    /// <summary>Maximum permitted rendered PDF payload size in bytes.</summary>
    public int MaxPdfBytes { get; set; } = DefaultMaxPdfBytes;
}

/// <summary>Immutable validated snapshot of <see cref="ReportRenderingOptions"/> captured at host startup.</summary>
internal sealed class ReportRenderingSettings
{
    public static readonly TimeSpan MaxAcquireWaitTimeout = TimeSpan.FromMilliseconds(int.MaxValue);
    public static readonly TimeSpan MaxRenderTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    public ReportRenderingSettings(
        int maxConcurrentRenders,
        TimeSpan acquireWaitTimeout,
        TimeSpan renderTimeout,
        int maxPdfBytes)
    {
        if (maxConcurrentRenders <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConcurrentRenders),
                maxConcurrentRenders,
                "ReportRendering:MaxConcurrentRenders must be a positive integer.");
        }

        if (acquireWaitTimeout <= TimeSpan.Zero || acquireWaitTimeout > MaxAcquireWaitTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(acquireWaitTimeout),
                acquireWaitTimeout,
                $"ReportRendering:AcquireWaitTimeout must be greater than zero and at most {MaxAcquireWaitTimeout.TotalMilliseconds} ms.");
        }

        if (renderTimeout <= TimeSpan.Zero || renderTimeout > MaxRenderTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(renderTimeout),
                renderTimeout,
                $"ReportRendering:RenderTimeout must be greater than zero and at most {MaxRenderTimeout.TotalMilliseconds} ms.");
        }

        if (maxPdfBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPdfBytes),
                maxPdfBytes,
                "ReportRendering:MaxPdfBytes must be a positive integer.");
        }

        MaxConcurrentRenders = maxConcurrentRenders;
        AcquireWaitTimeout = acquireWaitTimeout;
        RenderTimeout = renderTimeout;
        MaxPdfBytes = maxPdfBytes;
    }

    public int MaxConcurrentRenders { get; }

    public TimeSpan AcquireWaitTimeout { get; }

    public TimeSpan RenderTimeout { get; }

    public int MaxPdfBytes { get; }
}

internal static class ReportRenderingOptionsServiceExtensions
{
    public static IServiceCollection AddReportRenderingOptions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(static provider =>
        {
            var section = provider.GetRequiredService<IConfiguration>().GetSection(ReportRenderingOptions.SectionName);
            if (section.Value is not null)
            {
                throw new InvalidOperationException($"{ReportRenderingOptions.SectionName} must be a configuration object.");
            }

            foreach (var child in section.GetChildren())
            {
                if (string.IsNullOrWhiteSpace(child.Value) || child.GetChildren().Any())
                {
                    throw new InvalidOperationException($"{child.Path} must be a nonblank scalar value.");
                }
            }

            var options = new ReportRenderingOptions();
            section.Bind(options, static binding =>
            {
                binding.ErrorOnUnknownConfiguration = true;
            });

            return new ReportRenderingSettings(
                options.MaxConcurrentRenders,
                options.AcquireWaitTimeout,
                options.RenderTimeout,
                options.MaxPdfBytes);
        });

        services.AddHostedService<ReportRenderingStartupValidation>();
        return services;
    }

    private sealed class ReportRenderingStartupValidation(ReportRenderingSettings settings) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = settings;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
