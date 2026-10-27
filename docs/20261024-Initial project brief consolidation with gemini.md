# ARCHITECTURAL & BUSINESS SPECIFICATION: CUTTING STOCK OPTIMIZATION PLATFORM

> Historical initial brief. The [architecture decisions and revised roadmap](architecture-decisions-and-roadmap.md)
> supersedes conflicting requirements, code sketches, and phase assignments here.
> Use [1D cutting logic](1d-cutting-logic.md) for calculation rules and
> [UI design and settings preview](ui-design-and-settings-preview.md) for the
> required Carbon Design System and configuration-screen preview.
> The code sketches below are illustrative, not production implementations.

## 1. Executive Summary & Vision
The **Cutting Stock Optimization Platform** is an enterprise-grade backend and web system designed to minimize material waste across 1D (rebar, wood, piping), 2D (sheet metal, glass, tiling), and 3D (spatial bin-packing) applications. 

The strategy focuses on establishing a rock-solid, highly extensible **1D MVP engine** with server-side computation and native usage tracking. This foundation enables a bottom-up adoption strategy (targeting site engineers and fabricators for initial traction) while preparing for top-down B2B monetization (multi-tenancy, usage-based invoicing, CAD/Revit integrations, and high-level Value Engineering audits).

---

## 2. Technical Stack & Clean Architecture

* **Framework:** .NET 10 / C#
* **Architecture:** Clean Architecture & Domain-Driven Design (DDD)
* **Database:** SQLite (Local Dev & Integration Testing) $\rightarrow$ PostgreSQL (Production)
* **Frontend:** Blazor / HTML / CSS / JS (Housed in a dedicated Web project inside the solution)
* **Testing:** E2E Integration Testing Pipeline (Regression Suite) & Domain Unit Tests
* **Reporting:** Open-Source C# PDF Generation Library (Cut-Sheet Reports)
* **Compute Model:** Strict Server-Side Execution

---

## 3. Solution Structure

```text
CuttingOptimizer.Solution/
│
├── src/
│   ├── CuttingOptimizer.Domain/           # Entities, Value Objects, Aggregate Roots
│   ├── CuttingOptimizer.Application/      # Use Cases, CQRS, Optimizer & Repository Interfaces
│   ├── CuttingOptimizer.Persistence/      # DbContext, Migrations, EF Core Concrete Repositories
│   ├── CuttingOptimizer.Infrastructure/   # PDF Generation, Telemetry Adapters, External APIs
│   ├── CuttingOptimizer.Web/              # Dedicated Blazor / Web App Entry Point (Composition Root)
│   └── CuttingOptimizer.Shared/           # Shared Contracts, DTOs, Telemetry DTOs
│
└── tests/
    ├── CuttingOptimizer.UnitTests/        # Domain & Algorithm Unit Verification
    └── CuttingOptimizer.IntegrationTests/ # E2E API & Persistence Fixture Tests
```

---

## 4. Key Architectural Patterns & Abstractions

### 4.1 Extensible Dimension-Agnostic Core (Strategy Pattern)
To ensure the 1D engine naturally extends to 2D and 3D without breaking existing domain logic:

```csharp
public interface ICuttingProblem 
{ 
    int TotalItemsCount { get; } 
}

public interface ICuttingOptimizer<TInput, TResult> where TInput : ICuttingProblem
{
    string AlgorithmName { get; }
    OptimizationLevel Level { get; } // Level 1 (Fast Heuristic) vs Level 2 (Deep Optimal)
    Task<TResult> OptimizeAsync(TInput input, CancellationToken cancellationToken);
}
```

### 4.2 Application Telemetry & Metering (Decorator Pattern)
To automatically record metrics for performance auditing and future usage-based billing without polluting core math logic:

```csharp
public class TelemetryCuttingOptimizerDecorator<TInput, TResult> : ICuttingOptimizer<TInput, TResult>
    where TInput : ICuttingProblem
{
    private readonly ICuttingOptimizer<TInput, TResult> _inner;
    private readonly IUsageTrackingService _usageTracker;

    public async Task<TResult> OptimizeAsync(TInput input, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var success = false;
        try 
        {
            var result = await _inner.OptimizeAsync(input, cancellationToken);
            success = true;
            return result;
        } 
        finally 
        {
            sw.Stop();
            await _usageTracker.RecordJobMetricAsync(new JobMetricData(
                Algorithm: _inner.AlgorithmName,
                Level: _inner.Level,
                ExecutionTimeMs: sw.ElapsedMilliseconds,
                ItemCount: input.TotalItemsCount,
                IsSuccessful: success
            ));
        }
    }
}
```

---

## 5. Persistence Wiring Strategy

The standalone `CuttingOptimizer.Persistence` project encapsulates EF Core details. Service registration is managed cleanly via an extension method:

```csharp
// Inside CuttingOptimizer.Persistence/DependencyInjection.cs
public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(
        this IServiceCollection services, 
        IConfiguration configuration, 
        bool isDevelopment)
    {
        if (isDevelopment)
        {
            services.AddDbContext<CuttingOptimizerDbContext>(options =>
                options.UseSqlite(configuration.GetConnectionString("SqliteConnection")));
        }
        else
        {
            services.AddDbContext<CuttingOptimizerDbContext>(options =>
                options.UseNpgsql(configuration.GetConnectionString("PostgresConnection")));
        }

        // Register repositories
        // services.AddScoped<IJobRepository, SqlJobRepository>();

        return services;
    }
}
```

---

## 6. Phased Roadmap & Business Growth

| Phase | Development Focus | Target User | Revenue & Usage Strategy |
| :--- | :--- | :--- | :--- |
| **Phase 1: Foundation** | 1D Engine (Level 1 Heuristic), DDD Setup, E2E Integration Test Suite | Internal Development | Internal Quality Gate |
| **Phase 2: Web MVP** | Dedicated Web UI, Server-side processing, Manual/CSV import, PDF Cut Sheets | Fabricators & Site Engineers | Free Access to gain familiarity and exposure |
| **Phase 3: Metering & Tiering** | Level 2 Deep Optimization Algorithms, Usage Decorators, Rate Limiting | Individual Engineers | Freemium limits with pay-as-you-go triggers |
| **Phase 4: B2B Enterprise** | Multi-Tenancy, Team Roles, Metered Invoicing, 2D/3D Nesting, Revit/AutoCAD Plugins | General Contractors & AEC Firms | B2B Seat Licensing & Per-Usage Enterprise Billing |

---

## 7. Far Vision Horizon
* **2D & 3D Expansion:** Implement sheet nesting (glass/wood/tiles) and 3D spatial packing using `Three.js` visualization.
* **BIM / CAD Integrations:** Native Revit and AutoCAD add-ins directly consuming the .NET 10 API engine.
* **Value Engineering Reports:** Automated model audits and BOQ optimization tools for high-level cost control.