using System.Text.Json;
using System.Text.RegularExpressions;

namespace CuttingOptimizer.IntegrationTests;

public class CarbonAssetIntegrityTests
{
    private static readonly Regex CssCommentPattern = new(
        @"/\*.*?\*/",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex LayoutVarReferencePattern = new(
        @"var\(\s*(--cds-layout-[a-z0-9-]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LayoutVarDefinitionPattern = new(
        @"(--cds-layout-[a-z0-9-]+)\s*:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UrlFunctionPattern = new(
        @"url\(\s*['""]?([^'"")\s]+)['""]?\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    [Fact]
    public void Ui_package_manifest_excludes_react_and_third_party_blazor_libraries()
    {
        var root = FindRepositoryRoot();
        var packageJsonPath = Path.Combine(root, "src", "CuttingOptimizer.Ui", "package.json");
        Assert.True(File.Exists(packageJsonPath), $"Missing UI package manifest: {packageJsonPath}");

        using var document = JsonDocument.Parse(File.ReadAllText(packageJsonPath));
        var rootElement = document.RootElement;

        var dependencyNames = new List<string>();
        CollectDependencyNames(rootElement, "dependencies", dependencyNames);
        CollectDependencyNames(rootElement, "devDependencies", dependencyNames);

        Assert.DoesNotContain(dependencyNames, static name => name.Equals("react", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(dependencyNames, static name => name.Equals("@carbon/react", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("@carbon/styles", dependencyNames);
        Assert.Contains("@carbon/icons", dependencyNames);
        Assert.Contains("sass", dependencyNames);
        Assert.Contains("@ibm/plex-sans", dependencyNames);
        Assert.Contains("@ibm/plex-mono", dependencyNames);

        var lockfilePath = Path.Combine(root, "src", "CuttingOptimizer.Ui", "package-lock.json");
        Assert.True(File.Exists(lockfilePath), $"Missing UI npm lockfile: {lockfilePath}");
    }

    [Fact]
    public void Compiled_carbon_css_has_no_external_urls_and_all_relative_assets_exist()
    {
        var root = FindRepositoryRoot();
        var cssPath = Path.Combine(root, "src", "CuttingOptimizer.Ui", "wwwroot", "css", "carbon.css");
        Assert.True(File.Exists(cssPath), $"Missing compiled Carbon stylesheet: {cssPath}");

        var rawCssContent = File.ReadAllText(cssPath);
        Assert.NotEmpty(rawCssContent);
        var cssContent = CssCommentPattern.Replace(rawCssContent, string.Empty);
        Assert.DoesNotContain("http://", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("//fonts.", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1.www.s81c.com", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", cssContent, StringComparison.OrdinalIgnoreCase);

        var cssDirectory = Path.GetDirectoryName(cssPath)
            ?? throw new InvalidOperationException($"Could not determine directory for {cssPath}.");
        var matches = UrlFunctionPattern.Matches(cssContent);
        Assert.NotEmpty(matches);

        foreach (Match match in matches)
        {
            var rawUrl = match.Groups[1].Value;
            if (rawUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || rawUrl.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.False(
                rawUrl.StartsWith("/", StringComparison.Ordinal),
                $"Expected relative asset URL in carbon.css for subpath compatibility, found '{rawUrl}'.");

            var cleanRelativePath = rawUrl.Split('?', '#')[0];
            var resolvedPath = Path.GetFullPath(Path.Combine(cssDirectory, cleanRelativePath));
            Assert.True(
                File.Exists(resolvedPath),
                $"Carbon CSS references missing local asset '{rawUrl}' (resolved to '{resolvedPath}').");
        }
    }

    [Fact]
    public void Bundled_ibm_plex_fonts_include_license_notice()
    {
        var root = FindRepositoryRoot();
        var fontsDirectory = Path.Combine(root, "src", "CuttingOptimizer.Ui", "wwwroot", "fonts");
        Assert.True(Directory.Exists(fontsDirectory), $"Missing bundled fonts directory: {fontsDirectory}");

        var fontFiles = Directory.GetFiles(fontsDirectory, "*.woff2", SearchOption.AllDirectories);
        Assert.NotEmpty(fontFiles);

        var licensePath = Path.Combine(fontsDirectory, "OFL-1.1.txt");
        Assert.True(File.Exists(licensePath), $"Missing IBM Plex SIL OFL-1.1 license notice: {licensePath}");
        Assert.Contains("SIL OPEN FONT LICENSE", File.ReadAllText(licensePath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Bundled_carbon_assets_include_apache_license_notice()
    {
        var root = FindRepositoryRoot();
        var licensePath = Path.Combine(root, "src", "CuttingOptimizer.Ui", "wwwroot", "licenses", "Apache-2.0.txt");
        Assert.True(File.Exists(licensePath), $"Missing Carbon Apache-2.0 license notice: {licensePath}");

        var licenseText = File.ReadAllText(licensePath);
        Assert.Contains("Apache License", licenseText, StringComparison.Ordinal);
        Assert.Contains("Version 2.0, January 2004", licenseText, StringComparison.Ordinal);
        Assert.Contains("Copyright 2015 IBM Corp.", licenseText, StringComparison.Ordinal);
    }

    [Fact]
    public void Compiled_carbon_css_defines_all_referenced_layout_variables()
    {
        var root = FindRepositoryRoot();
        var cssPath = Path.Combine(root, "src", "CuttingOptimizer.Ui", "wwwroot", "css", "carbon.css");
        var cssContent = CssCommentPattern.Replace(File.ReadAllText(cssPath), string.Empty);

        var defined = LayoutVarDefinitionPattern.Matches(cssContent)
            .Select(static match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var referenced = LayoutVarReferencePattern.Matches(cssContent)
            .Select(static match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(defined);
        var undefined = referenced.Except(defined, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(
            undefined.Length == 0,
            "Undefined Carbon layout CSS variables in carbon.css: " + string.Join(", ", undefined));
    }

    private static void CollectDependencyNames(
        JsonElement rootElement,
        string propertyName,
        List<string> destination)
    {
        if (!rootElement.TryGetProperty(propertyName, out var deps)
            || deps.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in deps.EnumerateObject())
        {
            destination.Add(property.Name);
        }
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
