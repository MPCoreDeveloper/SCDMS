using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SCDMS.E2E;

/// <summary>
/// Starts the built SCDMS application on an isolated HTTP port and temporary data root.
/// </summary>
internal sealed class ScdmsTestServer : IAsyncDisposable
{
    private readonly Process _process;
    private readonly HttpClient _client;
    private readonly Task<string> _standardOutput;
    private readonly Task<string> _standardError;
    private readonly string _dataDirectory;

    private ScdmsTestServer(
        Process process,
        HttpClient client,
        Task<string> standardOutput,
        Task<string> standardError,
        string baseUrl,
        string dataDirectory)
    {
        _process = process;
        _client = client;
        _standardOutput = standardOutput;
        _standardError = standardError;
        _dataDirectory = dataDirectory;
        BaseUrl = baseUrl;
    }

    public string BaseUrl { get; }

    public static async Task<ScdmsTestServer> StartAsync()
    {
        int port = FindFreePort();
        string repositoryRoot = FindRepositoryRoot();
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";
        string applicationDll = Path.Combine(
            repositoryRoot,
            "src",
            "SCDMS",
            "bin",
            configuration,
            "net11.0",
            "scdms.dll");

        if (!File.Exists(applicationDll))
        {
            throw new InvalidOperationException(
                $"SCDMS application not found at '{applicationDll}'. Build the solution in {configuration} first.");
        }

        string dataDirectory = Path.Combine(
            Path.GetTempPath(),
            "scdms-e2e",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);

        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(applicationDll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(applicationDll);
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["SCDMS__EnableHttps"] = "true";
        startInfo.Environment["SCDMS__BindAddress"] = "127.0.0.1";
        startInfo.Environment["SCDMS__HttpsPort"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["SCDMS__DataDirectory"] = dataDirectory;
        startInfo.Environment["SCDMS__UpdateCheckEnabled"] = "false";
        startInfo.Environment["SCDMS__DefaultServerHost"] = string.Empty;

        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the SCDMS process.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        string baseUrl = $"https://127.0.0.1:{port}";
        HttpClientHandler handler = new()
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        HttpClient client = new(handler)
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromSeconds(2)
        };

        try
        {
            for (int attempt = 0; attempt < 150; attempt++)
            {
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"SCDMS exited before becoming ready.{Environment.NewLine}{await ReadLogsAsync(standardOutput, standardError)}");
                }

                try
                {
                    using HttpResponseMessage response = await client.GetAsync("/health");
                    if (response.IsSuccessStatusCode)
                    {
                        return new ScdmsTestServer(
                            process,
                            client,
                            standardOutput,
                            standardError,
                            baseUrl,
                            dataDirectory);
                    }
                }
                catch (HttpRequestException)
                {
                    // The listener is not ready yet.
                }
                catch (TaskCanceledException)
                {
                    // Per-request timeout while Kestrel is still starting.
                }

                await Task.Delay(200);
            }

            throw new TimeoutException(
                $"SCDMS did not become ready on {baseUrl}.{Environment.NewLine}{await ReadLogsAsync(standardOutput, standardError)}");
        }
        catch
        {
            await StopProcessAsync(process);
            client.Dispose();
            TryDeleteDirectory(dataDirectory);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopProcessAsync(_process);
        _client.Dispose();
        await ReadLogsAsync(_standardOutput, _standardError);
        TryDeleteDirectory(_dataDirectory);
    }

    private static async Task StopProcessAsync(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        await process.WaitForExitAsync();
        process.Dispose();
    }

    private static async Task<string> ReadLogsAsync(Task<string> standardOutput, Task<string> standardError)
    {
        string output = await standardOutput;
        string error = await standardError;
        return $"stdout:{Environment.NewLine}{output}{Environment.NewLine}stderr:{Environment.NewLine}{error}";
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SCDMS.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the SCDMS repository root.");
    }

    private static int FindFreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; the directory is unique to this test run.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup; the directory is unique to this test run.
        }
    }
}

