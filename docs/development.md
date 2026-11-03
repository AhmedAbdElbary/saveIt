# Developer setup and verification

## Toolchain

Install the exact .NET SDK version in `global.json` (10.0.403). The SDK is
deliberately pinned without roll-forward. Package versions are centralized in
`Directory.Packages.props`, and NuGet lockfiles are committed for locked restore.

## Build and test

Run these commands from the repository root:

```powershell
dotnet restore CuttingOptimizer.sln --locked-mode
dotnet build CuttingOptimizer.sln --configuration Release --no-restore
dotnet test CuttingOptimizer.sln --configuration Release --no-build --no-restore
```

The unit tests verify the exact approved project-reference matrix. The
integration tests start the real Blazor Web host with ASP.NET Core's test host;
they do not provide fake application services or stand in for PostgreSQL.
PostgreSQL-backed integration fixtures belong to their owning follow-up ticket.

## Project and registration ownership

- `CuttingOptimizer.Domain` owns domain types and invariants and has no project
  references.
- `CuttingOptimizer.Application` owns use cases and ports; it depends on Domain.
- `CuttingOptimizer.Persistence` owns EF Core mappings, PostgreSQL migrations,
  and the `AddPersistence` registration extension when persistence is added.
- `CuttingOptimizer.Infrastructure` owns external adapters and its
  `AddInfrastructure` registration extension when adapters are added.
- `CuttingOptimizer.Web` is the composition root. It owns host, endpoint, and
  worker wiring and calls adapter registration extensions; it does not own
  persistence or infrastructure implementations.
- `CuttingOptimizer.Shared` is reserved for external contracts and has no
  project references.

The approved direct-reference graph is also enforced by
`CuttingOptimizer.UnitTests`. Do not add a reference to make a local change
convenient; update the approved contract first.
