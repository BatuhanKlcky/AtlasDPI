# AtlasDPI Proxy Baslatici
# src\AtlasProxy.cs dosyasini bellege derleyip (diske .exe yazmadan) calistirir.
param(
    [string]$ConfigPath = '',
    [switch]$Diagnose,
    [string]$ReportPath = ''
)

$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $srcDir

if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
    $ConfigPath = Join-Path $rootDir 'config.json'
}
if (-not (Test-Path $ConfigPath)) {
    Write-Error "Config dosyasi bulunamadi: $ConfigPath"
    exit 1
}

try { $host.UI.RawUI.WindowTitle = 'AtlasDPI Proxy' } catch { }

$csPath = Join-Path $srcDir 'AtlasProxy.cs'
Add-Type -Path $csPath -ReferencedAssemblies @('System.dll', 'System.Core.dll', 'System.Web.Extensions.dll')

if ($Diagnose) {
    if ([string]::IsNullOrWhiteSpace($ReportPath)) {
        $dataDir = Join-Path $rootDir 'data'
        if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }
        $ReportPath = Join-Path $dataDir 'atlasdpi-rapor.txt'
    }
    $code = [AtlasDPI.ProxyEngine]::Diagnose($ConfigPath, $ReportPath)
    exit $code
}

# Gecici port mesguliyeti (ornegin uykudan donus) durumunda yeniden dene
$maxAttempts = 15
for ($i = 0; $i -lt $maxAttempts; $i++) {
    try {
        $rc = [AtlasDPI.ProxyEngine]::Run($ConfigPath)
        if ($rc -eq 0) {
            exit 0
        }
    } catch {
        Write-Warning "Proxy calisma hatasi: $($_.Exception.Message)"
    }
    Start-Sleep -Seconds 3
}

exit 1
