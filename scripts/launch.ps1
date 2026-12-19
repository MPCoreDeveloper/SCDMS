# ============================================================================
# SCDMS — Cross-platform dev launcher (Windows PowerShell)
# Builds (if needed) and starts SCDMS, then opens the browser.
# Usage:
#   .\launch.ps1                      # build + run + open browser
#   .\launch.ps1 -NoBuild             # run existing build
#   .\launch.ps1 -Port 5443           # custom port
#   .\launch.ps1 -TrustCertificate    # also trust the self-signed localhost certificate (current user)
# ============================================================================
[CmdletBinding()]
param(
    [switch]$NoBuild,
    [switch]$TrustCertificate,
    [int]$Port = 5443,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$Project = Join-Path $PSScriptRoot '..\src\SCDMS\SCDMS.csproj'

Write-Host '=== SCDMS — Sharp Core Database Management System ===' -ForegroundColor Cyan

if (-not $NoBuild) {
    Write-Host "[1/3] Building SCDMS ($Configuration)..."
    dotnet build $Project -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}

Write-Host "[2/3] Starting SCDMS on https://localhost:$Port ..."
$env:SCDMS__HttpsPort = "$Port"

$job = Start-Job -ScriptBlock {
    param($proj, $config)
    dotnet run --project $proj --no-build -c $config
} -ArgumentList $Project, $Configuration

Write-Host '[3/3] Opening browser...'
$url = "https://localhost:$Port"
$deadline = (Get-Date).AddSeconds(30)
$ready = $false
$hasCurl = $null -ne (Get-Command curl.exe -ErrorAction SilentlyContinue)
while ((Get-Date) -lt $deadline) {
    try {
        if ($hasCurl) {
            # curl.exe ships with Windows 10+ and works with the self-signed certificate in both
            # Windows PowerShell 5.1 and PowerShell 7 (-SkipCertificateCheck is PowerShell 7 only).
            $code = & curl.exe -k -s -o NUL --max-time 2 -w '%{http_code}' $url
            if ($code -eq '200') { $ready = $true; break }
        } else {
            $resp = Invoke-WebRequest -Uri $url -SkipCertificateCheck -TimeoutSec 2 -UseBasicParsing
            if ($resp.StatusCode -eq 200) { $ready = $true; break }
        }
    } catch { }
    Start-Sleep -Milliseconds 500
}

if ($ready) {
    if ($TrustCertificate) {
        $dataRoot = if ($env:SCDMS__DataDirectory) { $env:SCDMS__DataDirectory } else { Join-Path $env:LOCALAPPDATA 'SCDMS' }
        $pfx = Join-Path $dataRoot 'certs\localhost.pfx'
        $keyFile = Join-Path $dataRoot 'certs\localhost.pfx.key'
        if ((Test-Path -LiteralPath $pfx) -and (Test-Path -LiteralPath $keyFile)) {
            $password = (Get-Content -LiteralPath $keyFile -Raw).Trim()
            $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($pfx, $password)
            $cer = Join-Path $dataRoot 'certs\localhost.cer'
            [System.IO.File]::WriteAllBytes($cer, $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
            & certutil.exe -user -addstore Root $cer | Out-Null
            Write-Host "Trusted SCDMS certificate CN=localhost (thumbprint $($certificate.Thumbprint)) for the current user." -ForegroundColor Green
        } else {
            Write-Warning "No SCDMS certificate found at $pfx - start SCDMS once without -TrustCertificate first."
        }
    }

    Start-Process $url
    Write-Host "SCDMS running at $url" -ForegroundColor Green
} else {
    Write-Warning 'SCDMS did not respond in time. Check console output above.'
}

# Stream the server output and block until it exits. Ctrl+C now stops the server
# instead of leaving an orphaned job behind.
try {
    while ($job.State -eq 'Running') {
        Receive-Job $job -Keep
        Start-Sleep -Milliseconds 500
    }
    Receive-Job $job -Keep
}
finally {
    Stop-Job $job -ErrorAction SilentlyContinue
    Remove-Job $job -Force -ErrorAction SilentlyContinue
}
