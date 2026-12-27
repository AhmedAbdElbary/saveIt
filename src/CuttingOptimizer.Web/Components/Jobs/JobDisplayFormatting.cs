using System.Globalization;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Ui.Components.Controls;

namespace CuttingOptimizer.Web.Components.Jobs;

/// <summary>Shared display formatting helpers for read-only job status, result, and usage audit views.</summary>
public static class JobDisplayFormatting
{
    public const string UtcTimestampFormat = "yyyy-MM-dd HH:mm:ss 'UTC'";
    public const string UnknownText = "Unknown";
    public const string NotRecordedText = "Not recorded";

    public static string FormatUtc(DateTime utcTimestamp)
    {
        var normalized = utcTimestamp.Kind == DateTimeKind.Utc
            ? utcTimestamp
            : DateTime.SpecifyKind(utcTimestamp, DateTimeKind.Utc);
        return normalized.ToString(UtcTimestampFormat, CultureInfo.InvariantCulture);
    }

    public static string FormatOptionalUtc(DateTime? utcTimestamp)
    {
        if (!utcTimestamp.HasValue)
        {
            return NotRecordedText;
        }

        return FormatUtc(utcTimestamp.Value);
    }

    public static string FormatExecutionDuration(string? invariantDuration)
    {
        if (string.IsNullOrWhiteSpace(invariantDuration))
        {
            return UnknownText;
        }

        if (TimeSpan.TryParseExact(invariantDuration, "c", CultureInfo.InvariantCulture, out var parsed))
        {
            return $"{parsed.TotalMilliseconds.ToString("0.####", CultureInfo.InvariantCulture)} ms";
        }

        return invariantDuration;
    }

    public static string FormatExecutionLimitTime(string? invariantDuration)
    {
        if (string.IsNullOrWhiteSpace(invariantDuration))
        {
            return UnknownText;
        }

        if (TimeSpan.TryParseExact(invariantDuration, "c", CultureInfo.InvariantCulture, out var parsed))
        {
            return $"{parsed.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s ({invariantDuration})";
        }

        return invariantDuration;
    }

    public static string FormatOptimalityProven(bool optimalityProven)
    {
        if (optimalityProven)
        {
            return "Optimality proven: Yes";
        }

        return "Optimality proven: No (heuristic search)";
    }

    public static string FormatAlgorithm(string? algorithmName, string? algorithmVersion)
    {
        if (string.IsNullOrWhiteSpace(algorithmName) && string.IsNullOrWhiteSpace(algorithmVersion))
        {
            return NotRecordedText;
        }

        if (string.IsNullOrWhiteSpace(algorithmVersion))
        {
            return algorithmName!;
        }

        if (string.IsNullOrWhiteSpace(algorithmName))
        {
            return algorithmVersion;
        }

        return $"{algorithmName} v{algorithmVersion}";
    }

    public static CarbonIcon.CarbonIconName ResolveStatusIcon(string? status)
    {
        return status switch
        {
            nameof(JobStatus.Succeeded) => CarbonIcon.CarbonIconName.CheckmarkFilled,
            nameof(JobStatus.Failed) => CarbonIcon.CarbonIconName.ErrorFilled,
            nameof(JobStatus.Cancelled) => CarbonIcon.CarbonIconName.WarningFilled,
            nameof(JobStatus.TimedOut) => CarbonIcon.CarbonIconName.WarningFilled,
            _ => CarbonIcon.CarbonIconName.InformationFilled
        };
    }

    public static string ResolveStatusCssClass(string? status)
    {
        return status switch
        {
            nameof(JobStatus.Succeeded) => "saveit-status-badge--success",
            nameof(JobStatus.Failed) => "saveit-status-badge--error",
            nameof(JobStatus.Cancelled) => "saveit-status-badge--warning",
            nameof(JobStatus.TimedOut) => "saveit-status-badge--warning",
            nameof(JobStatus.Running) => "saveit-status-badge--running",
            _ => "saveit-status-badge--info"
        };
    }

    public static string FormatStatusDisplay(string? status, bool hasRetainedPlan)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return UnknownText;
        }

        if (IsInterruptedStatus(status) && hasRetainedPlan)
        {
            return $"{status} (retained plan)";
        }

        return status;
    }

    public static bool IsInterruptedStatus(string? status)
    {
        return string.Equals(status, nameof(JobStatus.Cancelled), StringComparison.Ordinal)
            || string.Equals(status, nameof(JobStatus.TimedOut), StringComparison.Ordinal);
    }

    public static bool IsTerminalStatus(string? status)
    {
        return string.Equals(status, nameof(JobStatus.Succeeded), StringComparison.Ordinal)
            || string.Equals(status, nameof(JobStatus.Failed), StringComparison.Ordinal)
            || string.Equals(status, nameof(JobStatus.Cancelled), StringComparison.Ordinal)
            || string.Equals(status, nameof(JobStatus.TimedOut), StringComparison.Ordinal);
    }

    public static string FormatKerfMode(string? kerfMode)
    {
        return kerfMode switch
        {
            "ActualCut" => "Actual-cut accounting",
            "ConservativePerPiece" => "Conservative per-piece",
            _ => kerfMode ?? UnknownText
        };
    }

    public static string FormatBoundaryPolicy(string? boundaryPolicy)
    {
        return boundaryPolicy switch
        {
            "RequireFullKerf" => "Require full kerf",
            "AllowPartialKerfAtStockEnd" => "Allow partial kerf at stock end",
            _ => boundaryPolicy ?? UnknownText
        };
    }

    public static string FormatObjective(string? objective)
    {
        return objective switch
        {
            "BarsThenWaste" => "Fewest bars, then least discarded material",
            "WasteThenBars" => "Least discarded material, then fewest bars",
            _ => objective ?? UnknownText
        };
    }

    public static string FormatOrNone(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "None" : value;
    }
}
