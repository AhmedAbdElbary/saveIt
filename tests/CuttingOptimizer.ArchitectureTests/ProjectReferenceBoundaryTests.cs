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
            var actualReferences = XDocument
                .Load(projectPath)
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
            var project = XDocument.Load(projectPath).Root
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
