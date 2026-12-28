using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Infrastructure.Configuration;
using CuttingOptimizer.Web.Wasm;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddSingleton<IPortableSettingsSerializer, PortableSettingsJsonSerializer>();
builder.Services.AddSingleton<PreviewEvaluator>();
builder.Services.AddSingleton<BoundedLocalSearchOptimizer>();

builder.Services.AddSingleton(
    new ServerLimits(
        DemandLimits.Default,
        maximumCandidateEvaluations: 250_000,
        maximumExecutionTime: TimeSpan.FromSeconds(10)));

await builder.Build().RunAsync();
