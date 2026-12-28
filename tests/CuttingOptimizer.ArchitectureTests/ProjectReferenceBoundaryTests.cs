using System.Text.Json;
using System.Xml.Linq;

namespace CuttingOptimizer.ArchitectureTests;

public class ProjectReferenceBoundaryTests
{
    private static readonly IReadOnlyDictionary<string, string[]> ApprovedReferences =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["CuttingOptimizer.Domain"] = [],
            ["CuttingOptimizer.Application"] = ["CuttingOptimizer.Domain"],
            ["CuttingOptimizer.Persistence"] =
            [
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            ],
            ["CuttingOptimizer.Infrastructure"] =
            [
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            ],
            ["CuttingOptimizer.Ui"] =
            [
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain"
            ],
            ["CuttingOptimizer.Web.Wasm"] =
            [
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Domain",
                "CuttingOptimizer.Ui"
            ],
            ["CuttingOptimizer.Web"] =
            [
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Persistence",
                "CuttingOptimizer.Infrastructure",
                "CuttingOptimizer.Shared",
                "CuttingOptimizer.Ui"
            ],
            ["CuttingOptimizer.Shared"] = [],
            ["CuttingOptimizer.UnitTests"] =
            [
                "CuttingOptimizer.Domain",
                "CuttingOptimizer.Application"
            ],
            ["CuttingOptimizer.IntegrationTests"] =
            [
                "CuttingOptimizer.Web",
                "CuttingOptimizer.Persistence",
                "CuttingOptimizer.Infrastructure",
                "CuttingOptimizer.Shared"
            ],
            ["CuttingOptimizer.ArchitectureTests"] =
            [
                "CuttingOptimizer.Domain",
                "CuttingOptimizer.Application",
                "CuttingOptimizer.Persistence",
                "CuttingOptimizer.Infrastructure",
                "CuttingOptimizer.Web",
                "CuttingOptimizer.Shared",
                "CuttingOptimizer.Ui",
                "CuttingOptimizer.Web.Wasm"
            ]
        };

    [Fact]
    public void Solution_contains_exactly_the_approved_projects()
    {
        var root = FindRepositoryRoot();
        var projectFileNames = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(
                Path.Combine(root, "tests"),
                "*.csproj",
                SearchOption.AllDirectories))
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var solutionProjectNames = File
            .ReadLines(Path.Combine(root, "CuttingOptimizer.sln"))
            .Where(line => line.StartsWith("Project(", StringComparison.Ordinal))
            .Select(line => line.Split('"'))
            .Where(project => project[5].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(project => project[3])
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ApprovedReferences.Keys.OrderBy(name => name, StringComparer.Ordinal),
            projectFileNames);
        Assert.Equal(projectFileNames, solutionProjectNames);
    }

    [Fact]
    public void Direct_project_references_match_the_approved_matrix()
    {
        var root = FindRepositoryRoot();

        foreach (var (projectName, expectedReferences) in ApprovedReferences)
        {
            var projectPath = FindProjectFile(root, projectName);
            var projectDirectory = Path.GetDirectoryName(projectPath)
                ?? throw new InvalidOperationException($"Project directory not found for {projectName}.");
            var actualReferences = LoadProjectDocument(projectPath)
                .Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Select(element => (string?)element.Attribute("Include")
                    ?? throw new InvalidOperationException(
                        $"ProjectReference in {projectName} is missing Include."))
                .Select(include =>
                {
                    var normalizedPath = include
                        .Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar);
                    return Path.GetFileNameWithoutExtension(
                        Path.GetFullPath(Path.Combine(projectDirectory, normalizedPath)));
                })
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(
                expectedReferences.OrderBy(name => name, StringComparer.Ordinal),
                actualReferences);
        }
    }

    [Fact]
    public void Domain_and_shared_have_no_external_or_framework_dependencies()
    {
        var root = FindRepositoryRoot();

        foreach (var projectName in new[] { "CuttingOptimizer.Domain", "CuttingOptimizer.Shared" })
        {
            var projectPath = FindProjectFile(root, projectName);
            var projectDirectory = Path.GetDirectoryName(projectPath)
                ?? throw new InvalidOperationException($"Project directory not found for {projectName}.");
            var project = LoadProjectDocument(projectPath).Root
                ?? throw new InvalidOperationException($"Project file is empty: {projectPath}.");
            var sdk = project.Attribute("Sdk")?.Value;
            var directExternalReferences = project
                .Descendants()
                .Where(element => element.Name.LocalName is "PackageReference"
                    or "FrameworkReference"
                    or "Reference")
                .Select(element => element.Name.LocalName)
                .ToArray();

            Assert.Equal("Microsoft.NET.Sdk", sdk);
            Assert.Empty(directExternalReferences);

            using var lockFile = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(projectDirectory, "packages.lock.json")));
            foreach (var framework in lockFile.RootElement
                .GetProperty("dependencies")
                .EnumerateObject())
            {
                Assert.Empty(framework.Value.EnumerateObject());
            }

            using var assetsFile = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(projectDirectory, "obj", "project.assets.json")));
            Assert.Empty(assetsFile.RootElement.GetProperty("libraries").EnumerateObject());

            var projectFrameworks = assetsFile.RootElement
                .GetProperty("project")
                .GetProperty("frameworks");
            foreach (var framework in projectFrameworks.EnumerateObject())
            {
                if (!framework.Value.TryGetProperty("frameworkReferences", out var frameworkReferences))
                {
                    continue;
                }

                var additionalFrameworks = frameworkReferences
                    .EnumerateObject()
                    .Select(reference => reference.Name)
                    .Where(name => name != "Microsoft.NETCore.App")
                    .ToArray();

                Assert.Empty(additionalFrameworks);
            }
        }
    }

    [Fact]
    public void Ui_and_wasm_do_not_declare_or_restore_server_or_database_dependencies()
    {
        var root = FindRepositoryRoot();

        foreach (var projectName in new[] { "CuttingOptimizer.Ui", "CuttingOptimizer.Web.Wasm" })
        {
            var projectPath = FindProjectFile(root, projectName);
            var projectDirectory = Path.GetDirectoryName(projectPath)
                ?? throw new InvalidOperationException($"Project directory not found for {projectName}.");
            var project = LoadProjectDocument(projectPath).Root
                ?? throw new InvalidOperationException($"Project file is empty: {projectPath}.");

            var declaredPackages = project
                .Descendants()
                .Where(element => element.Name.LocalName is "PackageReference" or "FrameworkReference")
                .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToArray();

            var lockPackages = ReadLockFilePackageIds(Path.Combine(projectDirectory, "packages.lock.json"));
            var assetDependencies = ReadAssetFilePackageAndFrameworkIds(
                Path.Combine(projectDirectory, "obj", "project.assets.json"));

            var violations = FindProhibitedClientGraphDependencies(
                projectName,
                declaredPackages
                    .Concat(lockPackages)
                    .Concat(assetDependencies)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray());

            Assert.True(
                violations.Count == 0,
                string.Join(Environment.NewLine, violations));
        }

        var npgsqlViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Web.Wasm",
            ["Npgsql"]);
        Assert.Single(npgsqlViolation);
        Assert.Contains("Npgsql", npgsqlViolation[0], StringComparison.Ordinal);

        var aspNetAppViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Ui",
            ["Microsoft.AspNetCore.App"]);
        Assert.Single(aspNetAppViolation);
        Assert.Contains("Microsoft.AspNetCore.App", aspNetAppViolation[0], StringComparison.Ordinal);

        var componentsServerViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Ui",
            ["Microsoft.AspNetCore.Components.Server"]);
        Assert.Single(componentsServerViolation);
        Assert.Contains("Microsoft.AspNetCore.Components.Server", componentsServerViolation[0], StringComparison.Ordinal);

        var componentsEndpointsViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Web.Wasm",
            ["Microsoft.AspNetCore.Components.Endpoints"]);
        Assert.Single(componentsEndpointsViolation);
        Assert.Contains("Microsoft.AspNetCore.Components.Endpoints", componentsEndpointsViolation[0], StringComparison.Ordinal);

        var mvcCoreViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Web.Wasm",
            ["Microsoft.AspNetCore.Mvc.Core"]);
        Assert.Single(mvcCoreViolation);
        Assert.Contains("Microsoft.AspNetCore.Mvc.Core", mvcCoreViolation[0], StringComparison.Ordinal);

        var httpAbstractionsViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Ui",
            ["Microsoft.AspNetCore.Http.Abstractions"]);
        Assert.Single(httpAbstractionsViolation);
        Assert.Contains("Microsoft.AspNetCore.Http.Abstractions", httpAbstractionsViolation[0], StringComparison.Ordinal);

        var routingViolation = FindProhibitedClientGraphDependencies(
            "CuttingOptimizer.Web.Wasm",
            ["Microsoft.AspNetCore.Routing"]);
        Assert.Single(routingViolation);
        Assert.Contains("Microsoft.AspNetCore.Routing", routingViolation[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Browser_projects_share_only_the_approved_portable_adapter_source()
    {
        var root = FindRepositoryRoot();
        var wasm = LoadProjectDocument(FindProjectFile(root, "CuttingOptimizer.Web.Wasm"));
        var ui = LoadProjectDocument(FindProjectFile(root, "CuttingOptimizer.Ui"));
        Assert.Empty(UnexpectedBrowserSources(ui));
        Assert.Empty(UnexpectedBrowserSources(wasm, "../CuttingOptimizer.Infrastructure/Configuration/PortableSettingsJsonSerializer.cs"));

        wasm.Root!.Add(new XElement("ItemGroup", new XElement("Compile",
            new XAttribute("Include", @"..\CuttingOptimizer.Infrastructure\Reporting\*.cs"))));
        Assert.Equal(["../CuttingOptimizer.Infrastructure/Reporting/*.cs"],
            UnexpectedBrowserSources(wasm, "../CuttingOptimizer.Infrastructure/Configuration/PortableSettingsJsonSerializer.cs"));
    }

    private static XDocument LoadProjectDocument(string projectPath)
    {
        using var stream = File.OpenRead(projectPath);
        return XDocument.Load(stream);
    }

    private static string[] UnexpectedBrowserSources(XDocument project, string? allowed = null)
    {
        return project.Descendants("Compile")
            .Attributes("Include")
            .Select(attribute => attribute.Value.Replace('\\', '/'))
            .Where(path => path != allowed)
            .ToArray();
    }

    private static IReadOnlyList<string> ReadLockFilePackageIds(string lockFilePath)
    {
        var ids = new List<string>();
        using var lockFile = JsonDocument.Parse(File.ReadAllText(lockFilePath));
        foreach (var framework in lockFile.RootElement
            .GetProperty("dependencies")
            .EnumerateObject())
        {
            foreach (var dependency in framework.Value.EnumerateObject())
            {
                ids.Add(dependency.Name);
            }
        }

        return ids;
    }

    private static IReadOnlyList<string> ReadAssetFilePackageAndFrameworkIds(string assetsFilePath)
    {
        var ids = new List<string>();
        using var assetsFile = JsonDocument.Parse(File.ReadAllText(assetsFilePath));

        foreach (var library in assetsFile.RootElement.GetProperty("libraries").EnumerateObject())
        {
            var slashIndex = library.Name.IndexOf('/', StringComparison.Ordinal);
            ids.Add(slashIndex > 0 ? library.Name[..slashIndex] : library.Name);
        }

        var projectFrameworks = assetsFile.RootElement
            .GetProperty("project")
            .GetProperty("frameworks");
        foreach (var framework in projectFrameworks.EnumerateObject())
        {
            if (!framework.Value.TryGetProperty("frameworkReferences", out var frameworkReferences))
            {
                continue;
            }

            foreach (var frameworkReference in frameworkReferences.EnumerateObject())
            {
                ids.Add(frameworkReference.Name);
            }
        }

        return ids;
    }

    private static IReadOnlyList<string> FindProhibitedClientGraphDependencies(
        string projectName,
        IReadOnlyList<string> dependencyIds)
    {
        var violations = new List<string>();
        foreach (var dependencyId in dependencyIds)
        {
            if (IsProhibitedClientGraphDependency(dependencyId))
            {
                violations.Add(
                    $"Boundary violation: '{projectName}' must not declare or restore '{dependencyId}' (TA-040).");
            }
        }

        return violations;
    }

    private static bool IsProhibitedClientGraphDependency(string dependencyId)
    {
        return string.Equals(dependencyId, "Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependencyId, "Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependencyId, "Microsoft.AspNetCore.Components.WebAssembly.Server", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Components.Server", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Components.Endpoints", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Server.", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Hosting", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Mvc", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Http", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Builder", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.AspNetCore.Routing", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependencyId, "Npgsql", StringComparison.OrdinalIgnoreCase)
            || dependencyId.StartsWith("Npgsql.", StringComparison.OrdinalIgnoreCase);
    }

    private static string FindProjectFile(string root, string projectName)
    {
        var projectDirectory = projectName.EndsWith("Tests", StringComparison.Ordinal)
            ? "tests"
            : "src";

        return Path.Combine(root, projectDirectory, projectName, $"{projectName}.csproj");
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CuttingOptimizer.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate CuttingOptimizer.sln from the test output path.");
    }
}
