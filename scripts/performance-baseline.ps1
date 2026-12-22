# ============================================================================
# SCDMS - isolated performance baseline.
# Starts the built app on a free loopback port with temporary data, measures
# startup, homepage latency/size, capabilities latency and working set.
# ============================================================================
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateRange(3, 50)]
    [int]$Samples = 7
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$applicationDll = Join-Path $repositoryRoot "src/SCDMS/bin/$Configuration/net11.0/scdms.dll"
if (-not (Test-Path -LiteralPath $applicationDll)) {
    throw "SCDMS application not found at '$applicationDll'. Build in $Configuration first."
}

function Get-FreeTcpPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try {
        return ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }
}

function Get-Percentile([double[]]$Values, [double]$Percentile) {
    $ordered = @($Values | Sort-Object)
    $index = [Math]::Min($ordered.Count - 1, [Math]::Ceiling($Percentile * $ordered.Count) - 1)
    return $ordered[[Math]::Max(0, $index)]
}

$port = Get-FreeTcpPort
$baseUrl = "http://127.0.0.1:$port"
$dataDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("scdms-perf-" + [guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($dataDirectory) | Out-Null

$startInfo = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
$startInfo.WorkingDirectory = Split-Path -Parent $applicationDll
$startInfo.UseShellExecute = $false
$startInfo.CreateNoWindow = $true
$startInfo.RedirectStandardOutput = $true
$startInfo.RedirectStandardError = $true
$startInfo.ArgumentList.Add($applicationDll)
$startInfo.Environment['ASPNETCORE_ENVIRONMENT'] = 'Production'
$startInfo.Environment['SCDMS__EnableHttps'] = 'false'
$startInfo.Environment['SCDMS__BindAddress'] = '127.0.0.1'
$startInfo.Environment['SCDMS__HttpPort'] = "$port"
$startInfo.Environment['SCDMS__DataDirectory'] = $dataDirectory
$startInfo.Environment['SCDMS__UpdateCheckEnabled'] = 'false'
$startInfo.Environment['SCDMS__DefaultServerHost'] = ''

$process = [System.Diagnostics.Process]::Start($startInfo)
$standardOutput = $process.StandardOutput.ReadToEndAsync()
$standardError = $process.StandardError.ReadToEndAsync()
$cookies = [System.Net.CookieContainer]::new()
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.CookieContainer = $cookies
$handler.UseCookies = $true
$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(30)

try {
    $startup = [System.Diagnostics.Stopwatch]::StartNew()
    $ready = $false
    for ($attempt = 0; $attempt -lt 150 -and -not $ready; $attempt++) {
        if ($process.HasExited) {
            throw "SCDMS exited before becoming ready.`n$($standardOutput.Result)`n$($standardError.Result)"
        }

        try {
            $health = $client.GetAsync("$baseUrl/health").GetAwaiter().GetResult()
            $ready = $health.IsSuccessStatusCode
            $health.Dispose()
        }
        catch [System.Net.Http.HttpRequestException] {
            Write-Verbose "Health endpoint is not ready yet: $($_.Exception.Message)"
        }
        catch [System.Threading.Tasks.TaskCanceledException] {
            Write-Verbose 'Health probe timed out; retrying.'
        }

        if (-not $ready) {
            Start-Sleep -Milliseconds 200
        }
    }

    if (-not $ready) {
        throw "SCDMS did not become ready within 30 seconds.`n$($standardOutput.Result)`n$($standardError.Result)"
    }

    $startup.Stop()

    # Establish the browser-like session/cookie and default local connection through the classic
    # bootstrap page; "/" redirects to the Studio shell, so the classic page is measured at /classic.
    $warmup = $client.GetByteArrayAsync("$baseUrl/classic").GetAwaiter().GetResult()

    $latencies = [System.Collections.Generic.List[double]]::new()
    $homepageBytes = 0
    for ($sample = 0; $sample -lt $Samples; $sample++) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        $bytes = $client.GetByteArrayAsync("$baseUrl/classic").GetAwaiter().GetResult()
        $watch.Stop()
        $latencies.Add($watch.Elapsed.TotalMilliseconds)
        $homepageBytes = $bytes.Length
    }

    $studioLatencies = [System.Collections.Generic.List[double]]::new()
    $studioBytes = 0
    for ($sample = 0; $sample -lt $Samples; $sample++) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        $bytes = $client.GetByteArrayAsync("$baseUrl/studio").GetAwaiter().GetResult()
        $watch.Stop()
        $studioLatencies.Add($watch.Elapsed.TotalMilliseconds)
        $studioBytes = $bytes.Length
    }

    $capabilityWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $capabilityJson = $client.GetStringAsync("$baseUrl/api/session/capabilities").GetAwaiter().GetResult()
    $capabilityWatch.Stop()
    if ($capabilityJson -notmatch '"connected"\s*:\s*true') {
        throw 'Capability endpoint did not report an active connection.'
    }

    $process.Refresh()
    $result = [ordered]@{
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
        configuration = $Configuration
        platform = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        samples = $Samples
        coldStartMs = [Math]::Round($startup.Elapsed.TotalMilliseconds, 1)
        homepageP50Ms = [Math]::Round((Get-Percentile $latencies.ToArray() 0.50), 1)
        homepageP95Ms = [Math]::Round((Get-Percentile $latencies.ToArray() 0.95), 1)
        homepageBytes = $homepageBytes
        studioP50Ms = [Math]::Round((Get-Percentile $studioLatencies.ToArray() 0.50), 1)
        studioP95Ms = [Math]::Round((Get-Percentile $studioLatencies.ToArray() 0.95), 1)
        studioBytes = $studioBytes
        capabilitiesMs = [Math]::Round($capabilityWatch.Elapsed.TotalMilliseconds, 1)
        workingSetMb = [Math]::Round($process.WorkingSet64 / 1MB, 1)
        warmupBytes = $warmup.Length
    }

    $result | ConvertTo-Json -Depth 4
}
finally {
    if (-not $process.HasExited) {
        $process.Kill($true)
    }
    $process.WaitForExit()
    $process.Dispose()
    $client.Dispose()
    Remove-Item -LiteralPath $dataDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
