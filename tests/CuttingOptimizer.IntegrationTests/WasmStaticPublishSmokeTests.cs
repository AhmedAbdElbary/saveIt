using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;

namespace CuttingOptimizer.IntegrationTests;

public partial class WasmStaticPublishSmokeTests
{
    private static readonly Regex AssetReferencePattern = new(
        @"(?:src|href)=""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ImportMapPattern = new(
        @"<script\s+type=""importmap""[^>]*>(.*?)</script>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    [Fact]
    public async Task Published_wasm_bundle_serves_subpath_assets_and_404_fallback()
    {
        var root = FindRepositoryRoot();
        var publishDir = CreateTempPublishDirectory();

        try
        {
            await PublishWasmAsync(root, publishDir, "/saveIt/");
            var wwwroot = Path.Combine(publishDir, "wwwroot");

            AssertBundleLayout(wwwroot, "/saveIt/");

            await using var server = await StartStaticHostAsync(wwwroot, "/saveIt");
            using var client = server.GetTestClient();

            await AssertStaticHostServesBundleAsync(client, wwwroot, "/saveIt");
        }
        finally
        {
            DeleteTempDirectory(publishDir);
        }
    }

    [Fact]
    public async Task Published_wasm_bundle_serves_root_path_without_subpath_rewrite()
    {
        var root = FindRepositoryRoot();
        var publishDir = CreateTempPublishDirectory();

        try
        {
            await PublishWasmAsync(root, publishDir, baseHref: null);
            var wwwroot = Path.Combine(publishDir, "wwwroot");

            AssertBundleLayout(wwwroot, "/");

            await using var server = await StartStaticHostAsync(wwwroot, pathBase: null);
            using var client = server.GetTestClient();

            await AssertStaticHostServesBundleAsync(client, wwwroot, pathBase: string.Empty);
        }
        finally
        {
            DeleteTempDirectory(publishDir);
        }
    }

    private static async Task AssertStaticHostServesBundleAsync(
        HttpClient client,
        string wwwroot,
        string pathBase)
    {
        var baseHref = string.IsNullOrEmpty(pathBase) ? "/" : $"{pathBase}/";
        var rootResponse = await client.GetAsync(baseHref);
        Assert.Equal(HttpStatusCode.OK, rootResponse.StatusCode);
        var indexHtml = await rootResponse.Content.ReadAsStringAsync();
        Assert.Contains($"<base href=\"{baseHref}\" />", indexHtml, StringComparison.Ordinal);

        var noJekyllResponse = await client.GetAsync($"{baseHref}.nojekyll");
        Assert.Equal(HttpStatusCode.OK, noJekyllResponse.StatusCode);

        var deepLinkResponse = await client.GetAsync($"{baseHref}nonexistent/deep-link");
        Assert.Equal(HttpStatusCode.NotFound, deepLinkResponse.StatusCode);
        var deepLinkHtml = await deepLinkResponse.Content.ReadAsStringAsync();
        Assert.Equal(indexHtml, deepLinkHtml);

        foreach (Match match in AssetReferencePattern.Matches(indexHtml))
        {
            var assetRef = match.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(assetRef) || assetRef == "." || assetRef == baseHref)
            {
                continue;
            }

            var assetUrl = assetRef.StartsWith("/", StringComparison.Ordinal)
                ? assetRef
                : $"{baseHref}{assetRef}";
            using var assetResponse = await client.GetAsync(assetUrl);
            Assert.True(
                assetResponse.StatusCode == HttpStatusCode.OK,
                $"Expected 200 OK for '{assetUrl}' but got {assetResponse.StatusCode}.");
        }

        var importMapMatch = ImportMapPattern.Match(indexHtml);
        Assert.True(importMapMatch.Success, "Expected <script type=\"importmap\"> in index.html.");
        using var importMapDoc = JsonDocument.Parse(importMapMatch.Groups[1].Value);
        var imports = importMapDoc.RootElement.GetProperty("imports");
        var dotnetModuleRelativePath = imports.GetProperty("./_framework/dotnet.js").GetString();
        Assert.False(string.IsNullOrWhiteSpace(dotnetModuleRelativePath));
        var normalizedDotnetPath = dotnetModuleRelativePath!.TrimStart('.', '/');

        var dotnetJsResponse = await client.GetAsync($"{baseHref}{normalizedDotnetPath}");
        Assert.True(
            dotnetJsResponse.StatusCode == HttpStatusCode.OK,
            $"Expected 200 OK for '{baseHref}{normalizedDotnetPath}' but got {dotnetJsResponse.StatusCode}.");
        var dotnetJsContent = await dotnetJsResponse.Content.ReadAsStringAsync();

        var manifestJson = ExtractEmbeddedBootManifestJson(dotnetJsContent);
        using var manifestDoc = JsonDocument.Parse(manifestJson);
        Assert.Equal("CuttingOptimizer.Web.Wasm", manifestDoc.RootElement.GetProperty("mainAssemblyName").GetString());

        var resources = manifestDoc.RootElement.GetProperty("resources");
        var manifestResourceNames = CollectManifestResourceNames(resources);
        Assert.NotEmpty(manifestResourceNames);

        var assemblies = resources.GetProperty("assembly");
        var assemblyVirtualPaths = assemblies
            .EnumerateArray()
            .Select(entry => entry.GetProperty("virtualPath").GetString())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("CuttingOptimizer.Domain.wasm", assemblyVirtualPaths);
        Assert.Contains("CuttingOptimizer.Application.wasm", assemblyVirtualPaths);
        Assert.Contains("CuttingOptimizer.Ui.wasm", assemblyVirtualPaths);
        Assert.Contains("CuttingOptimizer.Web.Wasm.wasm", assemblyVirtualPaths);

        foreach (var resourceName in manifestResourceNames)
        {
            var resourcePath = Path.Combine(wwwroot, "_framework", resourceName);
            Assert.True(File.Exists(resourcePath), $"Manifest resource missing on disk: {resourcePath}");

            var resourceUrl = $"{baseHref}_framework/{resourceName}";
            using var resourceResponse = await client.GetAsync(resourceUrl);
            Assert.True(
                resourceResponse.StatusCode == HttpStatusCode.OK,
                $"Expected 200 OK for manifest boot resource '{resourceUrl}' but got {resourceResponse.StatusCode}.");
            var bytes = await resourceResponse.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(bytes);
        }
    }

    private static string ExtractEmbeddedBootManifestJson(string dotnetJsContent)
    {
        const string startMarker = "/*json-start*/";
        const string endMarker = "/*json-end*/";

        var startIndex = dotnetJsContent.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(startIndex >= 0, "Expected /*json-start*/ boot manifest marker in dotnet.js.");
        var jsonStart = startIndex + startMarker.Length;
        var endIndex = dotnetJsContent.IndexOf(endMarker, jsonStart, StringComparison.Ordinal);
        Assert.True(endIndex > jsonStart, "Expected /*json-end*/ boot manifest marker in dotnet.js.");

        return dotnetJsContent[jsonStart..endIndex];
    }

    private static IReadOnlyList<string> CollectManifestResourceNames(JsonElement resources)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        CollectResourceNamesRecursive(resources, names);
        return names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    private static void CollectResourceNamesRecursive(JsonElement element, HashSet<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("name", out var nameProperty)
                && nameProperty.ValueKind == JsonValueKind.String)
            {
                var name = nameProperty.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }

            foreach (var property in element.EnumerateObject())
            {
                CollectResourceNamesRecursive(property.Value, names);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectResourceNamesRecursive(item, names);
            }
        }
    }

    private static void AssertBundleLayout(string wwwroot, string expectedBaseHref)
    {
        var indexPath = Path.Combine(wwwroot, "index.html");
        var fallbackPath = Path.Combine(wwwroot, "404.html");
        var noJekyllPath = Path.Combine(wwwroot, ".nojekyll");
        var frameworkDir = Path.Combine(wwwroot, "_framework");

        Assert.True(File.Exists(noJekyllPath), $"Missing {noJekyllPath}");
        Assert.True(File.Exists(indexPath), $"Missing {indexPath}");
        Assert.True(File.Exists(fallbackPath), $"Missing {fallbackPath}");
        Assert.True(Directory.Exists(frameworkDir), $"Missing {frameworkDir}");

        var indexContent = File.ReadAllText(indexPath);
        var fallbackContent = File.ReadAllText(fallbackPath);

        Assert.Contains($"<base href=\"{expectedBaseHref}\" />", indexContent, StringComparison.Ordinal);
        Assert.Equal(indexContent, fallbackContent);
        Assert.NotEmpty(Directory.EnumerateFiles(frameworkDir, "blazor.webassembly*.js"));
        Assert.DoesNotContain("/api/v1", indexContent, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<WebApplication> StartStaticHostAsync(
        string wwwroot, string? pathBase, bool useKestrel = false)
    {
        var builder = WebApplication.CreateBuilder();
        if (useKestrel)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }
        else
        {
            builder.WebHost.UseTestServer();
        }

        var app = builder.Build();
        if (!string.IsNullOrEmpty(pathBase))
        {
            app.UsePathBase(pathBase);
            app.Use(async (context, next) =>
            {
                if (!context.Request.PathBase.Equals(pathBase, StringComparison.Ordinal))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                await next();
            });
        }

        var fileProvider = new PhysicalFileProvider(wwwroot, ExclusionFilters.None);
        app.Lifetime.ApplicationStopped.Register(fileProvider.Dispose);
        var contentTypeProvider = new FileExtensionContentTypeProvider();
        contentTypeProvider.Mappings[".wasm"] = "application/wasm";
        contentTypeProvider.Mappings[".dat"] = "application/octet-stream";
        contentTypeProvider.Mappings[".nojekyll"] = "text/plain";

        app.UseDefaultFiles(new DefaultFilesOptions
        {
            FileProvider = fileProvider
        });

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = fileProvider,
            ContentTypeProvider = contentTypeProvider,
            ServeUnknownFileTypes = true
        });

        app.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(Path.Combine(wwwroot, "404.html"));
        });

        await app.StartAsync();
        return app;
    }

    private static async Task PublishWasmAsync(string root, string publishDir, string? baseHref)
    {
        var projectPath = Path.Combine(root, "src", "CuttingOptimizer.Web.Wasm", "CuttingOptimizer.Web.Wasm.csproj");
        var dotnetPath = ResolveDotNetExecutable();
        var startInfo = new ProcessStartInfo
        {
            FileName = dotnetPath,
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        startInfo.ArgumentList.Add("publish");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("--no-restore");
        startInfo.ArgumentList.Add("-nodeReuse:false");
        startInfo.ArgumentList.Add("-p:UseSharedCompilation=false");
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(publishDir);
        if (!string.IsNullOrEmpty(baseHref))
        {
            startInfo.ArgumentList.Add($"-p:WasmBaseHref={baseHref}");
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start dotnet publish.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet publish failed with exit code {process.ExitCode}.{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
        }
    }

    private static string ResolveDotNetExecutable()
    {
        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
        {
            return hostPath;
        }

        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot))
        {
            var candidate = Path.Combine(
                dotnetRoot,
                OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "dotnet";
    }

    private static string CreateTempPublishDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"saveit-wasm-publish-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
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
