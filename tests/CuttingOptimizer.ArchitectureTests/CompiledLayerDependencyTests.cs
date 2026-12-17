using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace CuttingOptimizer.ArchitectureTests;

public class CompiledLayerDependencyTests
{
    private const string InternalPrefix = "CuttingOptimizer.";

    private static readonly string[] ProductionAssemblies =
    [
        "CuttingOptimizer.Domain",
        "CuttingOptimizer.Application",
        "CuttingOptimizer.Persistence",
        "CuttingOptimizer.Infrastructure",
        "CuttingOptimizer.Ui",
        "CuttingOptimizer.Web.Wasm",
        "CuttingOptimizer.Web",
        "CuttingOptimizer.Shared"
    ];

    private static readonly IReadOnlyDictionary<string, HashSet<string>> AllowedInternalCompiledReferences =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["CuttingOptimizer.Domain"] = new(StringComparer.Ordinal),
            ["CuttingOptimizer.Application"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Persistence"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Infrastructure"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Ui"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Web.Wasm"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Ui",
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Web"] = new(StringComparer.Ordinal)
            {
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Persistence",
                "CuttingOptimizer.Infrastructure",
                "CuttingOptimizer.Shared",
                "CuttingOptimizer.Ui",
                "CuttingOptimizer.Domain"
            },
            ["CuttingOptimizer.Shared"] = new(StringComparer.Ordinal)
        };

    private static readonly string[] CoreAssemblies =
    [
        "CuttingOptimizer.Domain",
        "CuttingOptimizer.Application"
    ];

    private static readonly string[] ClientAssemblies =
    [
        "CuttingOptimizer.Ui",
        "CuttingOptimizer.Web.Wasm"
    ];

    [Fact]
    public void All_production_assemblies_are_present_and_readable()
    {
        foreach (var assemblyName in ProductionAssemblies)
        {
            var references = ReadAssemblyReferences(assemblyName);
            Assert.NotEmpty(references);
        }
    }

    [Fact]
    public void Production_assemblies_only_emit_permitted_internal_layer_dependencies()
    {
        foreach (var assemblyName in ProductionAssemblies)
        {
            var references = ReadAssemblyReferences(assemblyName);
            var violations = FindInternalBoundaryViolations(assemblyName, references);

            Assert.True(
                violations.Count == 0,
                string.Join(Environment.NewLine, violations));
        }
    }

    [Fact]
    public void Domain_and_application_do_not_depend_on_json_ef_core_or_aspnetcore()
    {
        foreach (var assemblyName in CoreAssemblies)
        {
            var references = ReadAssemblyReferences(assemblyName);
            var violations = FindCoreTechnologyViolations(assemblyName, references);

            Assert.True(
                violations.Count == 0,
                string.Join(Environment.NewLine, violations));
        }
    }

    [Fact]
    public void Ui_and_wasm_do_not_depend_on_ef_core_or_aspnetcore_server_hosting()
    {
        foreach (var assemblyName in ClientAssemblies)
        {
            var references = ReadAssemblyReferences(assemblyName);
            var violations = FindClientHostTechnologyViolations(assemblyName, references);

            Assert.True(
                violations.Count == 0,
                string.Join(Environment.NewLine, violations));
        }
    }

    [Fact]
    public void Evaluator_rejects_forbidden_internal_edges_and_core_dependencies_with_actionable_details()
    {
        var siblingCoupling = FindInternalBoundaryViolations(
            "CuttingOptimizer.Persistence",
            ["System.Runtime", "CuttingOptimizer.Infrastructure"]);
        Assert.Single(siblingCoupling);
        Assert.Contains("CuttingOptimizer.Persistence", siblingCoupling[0], StringComparison.Ordinal);
        Assert.Contains("CuttingOptimizer.Infrastructure", siblingCoupling[0], StringComparison.Ordinal);

        var coreToShared = FindInternalBoundaryViolations(
            "CuttingOptimizer.Domain",
            ["System.Runtime", "CuttingOptimizer.Shared"]);
        Assert.Single(coreToShared);
        Assert.Contains("CuttingOptimizer.Domain", coreToShared[0], StringComparison.Ordinal);
        Assert.Contains("CuttingOptimizer.Shared", coreToShared[0], StringComparison.Ordinal);

        foreach (var testAssembly in new[]
        {
            "CuttingOptimizer.UnitTests",
            "CuttingOptimizer.IntegrationTests",
            "CuttingOptimizer.ArchitectureTests"
        })
        {
            var productionToTest = FindInternalBoundaryViolations(
                "CuttingOptimizer.Web",
                ["System.Runtime", testAssembly]);
            Assert.Single(productionToTest);
            Assert.Contains("CuttingOptimizer.Web", productionToTest[0], StringComparison.Ordinal);
            Assert.Contains(testAssembly, productionToTest[0], StringComparison.Ordinal);
        }

        var domainJson = FindCoreTechnologyViolations(
            "CuttingOptimizer.Domain",
            ["System.Runtime", "System.Text.Json"]);
        Assert.Single(domainJson);
        Assert.Contains("CuttingOptimizer.Domain", domainJson[0], StringComparison.Ordinal);
        Assert.Contains("System.Text.Json", domainJson[0], StringComparison.Ordinal);
        Assert.Contains("JSON serialization", domainJson[0], StringComparison.Ordinal);

        var applicationEfCore = FindCoreTechnologyViolations(
            "CuttingOptimizer.Application",
            ["System.Runtime", "Microsoft.EntityFrameworkCore"]);
        Assert.Single(applicationEfCore);
        Assert.Contains("CuttingOptimizer.Application", applicationEfCore[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore", applicationEfCore[0], StringComparison.Ordinal);

        var domainAspNetCore = FindCoreTechnologyViolations(
            "CuttingOptimizer.Domain",
            ["System.Runtime", "Microsoft.AspNetCore.Http.Abstractions"]);
        Assert.Single(domainAspNetCore);
        Assert.Contains("CuttingOptimizer.Domain", domainAspNetCore[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore.Http.Abstractions", domainAspNetCore[0], StringComparison.Ordinal);

        var permittedWebTransitive = FindInternalBoundaryViolations(
            "CuttingOptimizer.Web",
            ["System.Runtime", "CuttingOptimizer.Domain", "CuttingOptimizer.Shared", "System.Text.Json"]);
        Assert.Empty(permittedWebTransitive);

        var permittedUnusedDeclaredRefs = FindInternalBoundaryViolations(
            "CuttingOptimizer.Persistence",
            ["System.Runtime"]);
        Assert.Empty(permittedUnusedDeclaredRefs);

        var wasmToPersistence = FindInternalBoundaryViolations(
            "CuttingOptimizer.Web.Wasm",
            ["System.Runtime", "CuttingOptimizer.Persistence"]);
        Assert.Single(wasmToPersistence);
        Assert.Contains("CuttingOptimizer.Web.Wasm", wasmToPersistence[0], StringComparison.Ordinal);
        Assert.Contains("CuttingOptimizer.Persistence", wasmToPersistence[0], StringComparison.Ordinal);

        var uiToWeb = FindInternalBoundaryViolations(
            "CuttingOptimizer.Ui",
            ["System.Runtime", "CuttingOptimizer.Web"]);
        Assert.Single(uiToWeb);
        Assert.Contains("CuttingOptimizer.Ui", uiToWeb[0], StringComparison.Ordinal);
        Assert.Contains("CuttingOptimizer.Web", uiToWeb[0], StringComparison.Ordinal);

        var wasmEfCore = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Web.Wasm",
            ["System.Runtime", "Microsoft.EntityFrameworkCore"]);
        Assert.Single(wasmEfCore);
        Assert.Contains("CuttingOptimizer.Web.Wasm", wasmEfCore[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore", wasmEfCore[0], StringComparison.Ordinal);

        var uiAspNetServer = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Ui",
            ["System.Runtime", "Microsoft.AspNetCore.Server.Kestrel.Core"]);
        Assert.Single(uiAspNetServer);
        Assert.Contains("CuttingOptimizer.Ui", uiAspNetServer[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore.Server.Kestrel.Core", uiAspNetServer[0], StringComparison.Ordinal);

        var wasmAspNetCore = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Web.Wasm",
            ["System.Runtime", "Microsoft.AspNetCore"]);
        Assert.Single(wasmAspNetCore);
        Assert.Contains("CuttingOptimizer.Web.Wasm", wasmAspNetCore[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore", wasmAspNetCore[0], StringComparison.Ordinal);

        var wasmServerHost = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Web.Wasm",
            ["System.Runtime", "Microsoft.AspNetCore.Components.WebAssembly.Server"]);
        Assert.Single(wasmServerHost);
        Assert.Contains("CuttingOptimizer.Web.Wasm", wasmServerHost[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore.Components.WebAssembly.Server", wasmServerHost[0], StringComparison.Ordinal);

        var uiComponentsServer = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Ui",
            ["System.Runtime", "Microsoft.AspNetCore.Components.Server"]);
        Assert.Single(uiComponentsServer);
        Assert.Contains("CuttingOptimizer.Ui", uiComponentsServer[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore.Components.Server", uiComponentsServer[0], StringComparison.Ordinal);

        var wasmComponentsEndpoints = FindClientHostTechnologyViolations(
            "CuttingOptimizer.Web.Wasm",
            ["System.Runtime", "Microsoft.AspNetCore.Components.Endpoints"]);
        Assert.Single(wasmComponentsEndpoints);
        Assert.Contains("CuttingOptimizer.Web.Wasm", wasmComponentsEndpoints[0], StringComparison.Ordinal);
        Assert.Contains("Microsoft.AspNetCore.Components.Endpoints", wasmComponentsEndpoints[0], StringComparison.Ordinal);
    }

    private static IReadOnlyList<string> ReadAssemblyReferences(string assemblyName)
    {
        var assemblyPath = Path.Combine(AppContext.BaseDirectory, $"{assemblyName}.dll");
        Assert.True(
            File.Exists(assemblyPath),
            $"Expected compiled production assembly '{assemblyName}' at '{assemblyPath}' for the active build configuration and target framework.");

        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        var metadataReader = peReader.GetMetadataReader();

        var references = new List<string>();
        foreach (var handle in metadataReader.AssemblyReferences)
        {
            var reference = metadataReader.GetAssemblyReference(handle);
            references.Add(metadataReader.GetString(reference.Name));
        }

        return references;
    }

    private static IReadOnlyList<string> FindInternalBoundaryViolations(
        string sourceAssembly,
        IReadOnlyList<string> referencedAssemblies)
    {
        var allowed = AllowedInternalCompiledReferences[sourceAssembly];
        var violations = new List<string>();

        foreach (var target in referencedAssemblies)
        {
            if (!target.StartsWith(InternalPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (!allowed.Contains(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Allowed compiled internal dependencies for '{sourceAssembly}' are [{string.Join(", ", allowed.OrderBy(static name => name, StringComparer.Ordinal))}] (TA-003 / Architecture §7).");
            }
        }

        return violations;
    }

    private static IReadOnlyList<string> FindCoreTechnologyViolations(
        string sourceAssembly,
        IReadOnlyList<string> referencedAssemblies)
    {
        var violations = new List<string>();

        foreach (var target in referencedAssemblies)
        {
            if (IsJsonSerializerAssembly(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Core isolation forbids JSON serialization dependencies in '{sourceAssembly}'.");
            }
            else if (IsEfCoreAssembly(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Core isolation forbids EF Core / database provider dependencies in '{sourceAssembly}'.");
            }
            else if (IsAspNetCoreAssembly(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Core isolation forbids ASP.NET Core dependencies in '{sourceAssembly}'.");
            }
        }

        return violations;
    }

    private static IReadOnlyList<string> FindClientHostTechnologyViolations(
        string sourceAssembly,
        IReadOnlyList<string> referencedAssemblies)
    {
        var violations = new List<string>();

        foreach (var target in referencedAssemblies)
        {
            if (IsEfCoreAssembly(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Client browser isolation forbids EF Core / database provider dependencies in '{sourceAssembly}'.");
            }
            else if (IsAspNetCoreServerHostingAssembly(target))
            {
                violations.Add(
                    $"Boundary violation: '{sourceAssembly}' must not emit a compiled dependency on '{target}'. " +
                    $"Rule: Client browser isolation forbids ASP.NET Core server-hosting dependencies in '{sourceAssembly}'.");
            }
        }

        return violations;
    }

    private static bool IsAspNetCoreServerHostingAssembly(string assemblyName)
    {
        return string.Equals(assemblyName, "Microsoft.AspNetCore", StringComparison.Ordinal)
            || string.Equals(assemblyName, "Microsoft.AspNetCore.App", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Hosting", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Server.", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Mvc", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Http", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Builder", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Routing", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Components.Server", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.Components.Endpoints", StringComparison.Ordinal)
            || string.Equals(assemblyName, "Microsoft.AspNetCore.Components.WebAssembly.Server", StringComparison.Ordinal);
    }

    private static bool IsJsonSerializerAssembly(string assemblyName)
    {
        return string.Equals(assemblyName, "System.Text.Json", StringComparison.Ordinal)
            || assemblyName.StartsWith("System.Text.Json.", StringComparison.Ordinal)
            || string.Equals(assemblyName, "Newtonsoft.Json", StringComparison.Ordinal)
            || assemblyName.StartsWith("Newtonsoft.Json.", StringComparison.Ordinal)
            || string.Equals(assemblyName, "System.Runtime.Serialization.Json", StringComparison.Ordinal)
            || string.Equals(assemblyName, "Utf8Json", StringComparison.Ordinal);
    }

    private static bool IsEfCoreAssembly(string assemblyName)
    {
        return string.Equals(assemblyName, "Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal)
            || string.Equals(assemblyName, "Npgsql", StringComparison.Ordinal)
            || assemblyName.StartsWith("Npgsql.", StringComparison.Ordinal);
    }

    private static bool IsAspNetCoreAssembly(string assemblyName)
    {
        return string.Equals(assemblyName, "Microsoft.AspNetCore", StringComparison.Ordinal)
            || assemblyName.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal);
    }
}
