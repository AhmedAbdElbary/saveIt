using CuttingOptimizer.Persistence.Configurations;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CuttingOptimizer.Persistence;

/// <summary>EF Core PostgreSQL 18 context for durable cutting optimization jobs, attempts, usage records, and results.</summary>
public sealed class CuttingOptimizerDbContext : DbContext
{
    public CuttingOptimizerDbContext(DbContextOptions<CuttingOptimizerDbContext> options)
        : base(options)
    {
    }

    public DbSet<JobEntity> Jobs
    {
        get { return Set<JobEntity>(); }
    }

    public DbSet<JobAttemptEntity> JobAttempts
    {
        get { return Set<JobAttemptEntity>(); }
    }

    public DbSet<JobUsageRecordEntity> JobUsageRecords
    {
        get { return Set<JobUsageRecordEntity>(); }
    }

    public DbSet<JobResultEntity> JobResults
    {
        get { return Set<JobResultEntity>(); }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema("public");
        modelBuilder.ApplyConfiguration(new JobEntityConfiguration());
        modelBuilder.ApplyConfiguration(new JobAttemptEntityConfiguration());
        modelBuilder.ApplyConfiguration(new JobUsageRecordEntityConfiguration());
        modelBuilder.ApplyConfiguration(new JobResultEntityConfiguration());
    }
}

internal static class PersistenceValueConverters
{
    public static ValueConverter<DateTime, DateTime> UtcDateTimeConverter { get; } =
        new ValueConverter<DateTime, DateTime>(
            value => RequireUtcForWrite(value),
            value => RequireUtcFromDatabase(value));

    public static ValueConverter<DateTime?, DateTime?> NullableUtcDateTimeConverter { get; } =
        new ValueConverter<DateTime?, DateTime?>(
            value => value.HasValue ? RequireUtcForWrite(value.Value) : null,
            value => value.HasValue ? RequireUtcFromDatabase(value.Value) : null);

    public static ValueConverter<string, string> NulSafeTextConverter { get; } =
        new ValueConverter<string, string>(
            value => PostgresNulCodec.Encode(value),
            value => PostgresNulCodec.Decode(value));

    public static ValueConverter<string?, string?> NullableNulSafeTextConverter { get; } =
        new ValueConverter<string?, string?>(
            value => value == null ? null : PostgresNulCodec.Encode(value),
            value => value == null ? null : PostgresNulCodec.Decode(value));

    public static ValueConverter<TEnum, string> EnumConverter<TEnum>()
        where TEnum : struct, Enum
    {
        return new ValueConverter<TEnum, string>(
            value => SerializeEnum(value),
            value => ParseEnum<TEnum>(value));
    }

    public static ValueConverter<TEnum?, string?> NullableEnumConverter<TEnum>()
        where TEnum : struct, Enum
    {
        return new ValueConverter<TEnum?, string?>(
            value => value.HasValue ? SerializeEnum(value.Value) : null,
            value => value == null ? null : ParseEnum<TEnum>(value));
    }

    private static DateTime RequireUtcForWrite(DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Persisted timestamps must have DateTimeKind.Utc.");
        }

        return value;
    }

    private static DateTime RequireUtcFromDatabase(DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new InvalidOperationException("Database returned a non-UTC timestamp where timestamptz UTC is required.");
        }

        return value;
    }

    private static string SerializeEnum<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Undefined {typeof(TEnum).Name} value cannot be persisted.");
        }

        return value.ToString();
    }

    private static TEnum ParseEnum<TEnum>(string value)
        where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed)
            && string.Equals(parsed.ToString(), value, StringComparison.Ordinal))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Persisted {typeof(TEnum).Name} value '{value}' is invalid.");
    }
}
