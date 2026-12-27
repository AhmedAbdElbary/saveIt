using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace CuttingOptimizer.IntegrationTests;

/// <summary>
/// Launches the real compiled <c>CuttingOptimizer.Web</c> host in an isolated child OS process
/// bound strictly to loopback on an ephemeral port against a single test database. Tracks the
/// exact spawned PID and terminates only that owned process.
/// </summary>
public sealed class OwnedWebHostProcess : IAsyncDisposable
{
    private static readonly Regex ListeningUrlPattern = new(
        @"Now listening on:\s*(http://127\.0\.0\.1:\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultExitTimeout = TimeSpan.FromSeconds(10);

    private readonly Process _process;
    private readonly HttpClient _httpClient;
    private readonly object _outputGate = new();
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly TaskCompletionSource<string> _listeningUrl =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    private OwnedWebHostProcess(Process process, object outputGate, StringBuilder stdout, StringBuilder stderr, TaskCompletionSource<string> listeningUrl)
    {
        _process = process;
        _outputGate = outputGate;
        _stdout = stdout;
        _stderr = stderr;
        _listeningUrl = listeningUrl;
        BaseAddress = string.Empty;
        _httpClient = new HttpClient();
    }

    public int ProcessId
    {
        get { return _process.Id; }
    }

    public string BaseAddress { get; private set; }

    public HttpClient HttpClient
    {
        get { return _httpClient; }
    }

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public static async Task<OwnedWebHostProcess> StartAsync(
        string connectionString,
        string ownerId = "crash-test-owner",
        IReadOnlyDictionary<string, string?>? environmentOverrides = null,
        TimeSpan? startupTimeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A non-blank PostgreSQL connection string is required.", nameof(connectionString));
        }

        var effectiveTimeout = startupTimeout ?? DefaultStartupTimeout;
        var webAssemblyPath = typeof(Program).Assembly.Location;
        if (string.IsNullOrWhiteSpace(webAssemblyPath) || !File.Exists(webAssemblyPath))
        {
            throw new FileNotFoundException("Could not locate compiled CuttingOptimizer.Web assembly.", webAssemblyPath);
        }

        var dotnetHost = ResolveDotnetHostPath();
        var workingDirectory = ResolveContentRoot(webAssemblyPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = dotnetHost,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add(webAssemblyPath);
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add("http://127.0.0.1:0");

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        startInfo.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        startInfo.Environment["ConnectionStrings__CuttingOptimizer"] = connectionString;
        startInfo.Environment["TrustedOwnership__OwnerId"] = ownerId;
        startInfo.Environment["Logging__LogLevel__Default"] = "Information";
        startInfo.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        startInfo.Environment["Logging__Console__DisableColors"] = "true";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_NOLOGO"] = "1";

        if (environmentOverrides is not null)
        {
            foreach (var pair in environmentOverrides)
            {
                if (pair.Value is null)
                {
                    startInfo.Environment.Remove(pair.Key);
                }
                else
                {
                    startInfo.Environment[pair.Key] = pair.Value;
                }
            }
        }

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        var outputGate = new object();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var listeningUrl = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is null)
            {
                return;
            }

            lock (outputGate)
            {
                stdout.AppendLine(args.Data);
            }

            var match = ListeningUrlPattern.Match(args.Data);
            if (match.Success)
            {
                listeningUrl.TrySetResult(match.Groups[1].Value);
            }
        };

        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is null)
            {
                return;
            }

            lock (outputGate)
            {
                stderr.AppendLine(args.Data);
            }
        };

        process.Exited += (_, _) =>
        {
            int? exitCode = null;
            try
            {
                exitCode = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
            }

            listeningUrl.TrySetException(new InvalidOperationException(
                $"Owned CuttingOptimizer.Web child process exited before listening (exitCode={exitCode}).\n{FormatCapturedOutput(outputGate, stdout, stderr)}"));
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start child process '{dotnetHost}' for '{webAssemblyPath}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var wrapper = new OwnedWebHostProcess(process, outputGate, stdout, stderr, listeningUrl);
        try
        {
            var baseAddress = await listeningUrl.Task.WaitAsync(effectiveTimeout, cancellationToken).ConfigureAwait(false);
            wrapper.BaseAddress = baseAddress;
            wrapper._httpClient.BaseAddress = new Uri(baseAddress, UriKind.Absolute);
            wrapper._httpClient.Timeout = TimeSpan.FromSeconds(15);
            return wrapper;
        }
        catch (Exception ex)
        {
            var diagnostics = wrapper.GetDiagnostics();
            await wrapper.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Owned CuttingOptimizer.Web child process failed to start within {effectiveTimeout}.\n{diagnostics}",
                ex);
        }
    }

    /// <summary>
    /// Simulates an abrupt process crash by forcibly terminating ONLY this owned child PID.
    /// </summary>
    public async Task KillCrashAsync(CancellationToken cancellationToken = default)
    {
        if (!HasExited)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process already exited between the check and Kill.
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultExitTimeout);
        await _process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
    }

    public string GetDiagnostics()
    {
        string status;
        try
        {
            status = _process.HasExited ? $"exited (code={_process.ExitCode})" : "running";
        }
        catch (InvalidOperationException)
        {
            status = "not-started";
        }

        int? pid = null;
        try
        {
            pid = _process.Id;
        }
        catch (InvalidOperationException)
        {
        }

        return $"PID={pid}, status={status}, baseAddress={BaseAddress}\n{FormatCapturedOutput(_outputGate, _stdout, _stderr)}";
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _httpClient.Dispose();

        try
        {
            if (!HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }

            using var timeoutCts = new CancellationTokenSource(DefaultExitTimeout);
            await _process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _process.Dispose();
        }
    }

    private static string ResolveDotnetHostPath()
    {
        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
        {
            return hostPath;
        }

        var currentProcessPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentProcessPath))
        {
            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(currentProcessPath);
            if (string.Equals(fileNameWithoutExtension, "dotnet", StringComparison.OrdinalIgnoreCase)
                && File.Exists(currentProcessPath))
            {
                return currentProcessPath;
            }
        }

        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot))
        {
            var candidateName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            var candidate = Path.Combine(dotnetRoot, candidateName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var userProfileDotnet = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".dotnet",
                "dotnet.exe");
            if (File.Exists(userProfileDotnet))
            {
                return userProfileDotnet;
            }
        }

        return "dotnet";
    }

    private static string ResolveContentRoot(string webAssemblyPath)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(webAssemblyPath)!);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CuttingOptimizer.sln")))
            {
                var webProjectDir = Path.Combine(directory.FullName, "src", "CuttingOptimizer.Web");
                if (Directory.Exists(webProjectDir))
                {
                    return webProjectDir;
                }
            }

            directory = directory.Parent;
        }

        return Path.GetDirectoryName(webAssemblyPath)!;
    }

    private static string FormatCapturedOutput(object outputGate, StringBuilder stdout, StringBuilder stderr)
    {
        lock (outputGate)
        {
            return $"--- stdout ---\n{stdout}\n--- stderr ---\n{stderr}";
        }
    }
}
