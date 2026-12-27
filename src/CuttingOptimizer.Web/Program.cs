using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Infrastructure.Configuration;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Web.Components;
using CuttingOptimizer.Web.Configuration;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Jobs;
using CuttingOptimizer.Web.Workers;
using Microsoft.EntityFrameworkCore;

var migrateOnly = Program.IsMigrateRequested(args);
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptimizationLimits();
builder.Services.AddApiV1Boundary();
builder.Services.AddPreviewEvaluation();
builder.Services.AddCutSheetReporting();
builder.Services.AddSingleton<IPortableSettingsSerializer, PortableSettingsJsonSerializer>();
builder.Services.AddScoped<JobControlService>();

var connectionString = Program.ResolveConnectionString(builder.Configuration);
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddCuttingOptimizerPersistence(connectionString);
    if (!migrateOnly)
    {
        builder.Services.AddDurableJobWorker();
    }
}

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (migrateOnly)
{
    Environment.ExitCode = await Program.RunMigrationsAsync(app.Services, connectionString);
    return;
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (Program.ShouldUseHttpsRedirection(app.Configuration))
{
    app.UseHttpsRedirection();
}
app.UseApiV1Boundary();

app.UseAntiforgery();

app.MapHealthEndpoints();
app.MapPreviewEndpoints();
app.MapJobEndpoints();
app.MapJobCancellationEndpoints();
app.MapReportEndpoints();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program
{
    private const string ConnectionStringFileKey = "CO_CONNECTION_STRING_FILE";
    private const string MigrateArgument = "--migrate";

    public static string? ResolveConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var secretFilePath = configuration[ConnectionStringFileKey];
        if (secretFilePath is not null)
        {
            if (string.IsNullOrWhiteSpace(secretFilePath))
            {
                throw new InvalidOperationException($"{ConnectionStringFileKey} must specify a non-empty file path.");
            }

            if (!File.Exists(secretFilePath))
            {
                throw new InvalidOperationException($"Configured {ConnectionStringFileKey} does not exist.");
            }

            var value = File.ReadAllText(secretFilePath).Trim();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Configured {ConnectionStringFileKey} is empty.");
            }

            return value;
        }

        return configuration.GetConnectionString("CuttingOptimizer");
    }

    public static bool ShouldUseHttpsRedirection(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return !configuration.GetValue<bool>("CuttingOptimizer:DisableHttpsRedirection");
    }

    internal static bool IsMigrateRequested(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], MigrateArgument, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static async Task<int> RunMigrationsAsync(IServiceProvider services, string? connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);

        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("CuttingOptimizer.Web.Migrations");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger?.LogError("Explicit migration mode requires a database connection string via {SecretFileKey} or ConnectionStrings:CuttingOptimizer.", ConnectionStringFileKey);
            return 1;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CuttingOptimizerDbContext>();
            await dbContext.Database.MigrateAsync().ConfigureAwait(false);
            logger?.LogInformation("Database migrations completed successfully.");
            return 0;
        }
        catch (Exception ex)
        {
            logger?.LogError("Database migration failed ({ExceptionType}).", ex.GetType().Name);
            return 1;
        }
    }
}
