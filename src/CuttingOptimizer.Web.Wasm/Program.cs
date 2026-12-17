using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Web.Wasm;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddSingleton(
    new ServerLimits(
        DemandLimits.Default,
        maximumCandidateEvaluations: 250_000,
        maximumExecutionTime: TimeSpan.FromSeconds(10)));

await builder.Build().RunAsync();
