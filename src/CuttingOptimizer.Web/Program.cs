using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Infrastructure.Configuration;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Web.Components;
using CuttingOptimizer.Web.Configuration;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Workers;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptimizationLimits();
builder.Services.AddApiV1Boundary();
builder.Services.AddPreviewEvaluation();
builder.Services.AddCutSheetReporting();
builder.Services.AddSingleton<IPortableSettingsSerializer, PortableSettingsJsonSerializer>();

var connectionString = builder.Configuration.GetConnectionString("CuttingOptimizer");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddCuttingOptimizerPersistence(connectionString);
    builder.Services.AddDurableJobWorker();
}

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseApiV1Boundary();

app.UseAntiforgery();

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
}
