# AtlasDPI Sistem ve Yapilandirma Yoneticisi (PowerShell 5.1)
param(
    [ValidateSet('install', 'uninstall', 'start', 'stop', 'restart', 'status', 'test', 'log', 'set-mode', 'set-services', 'set-autostart', 'add-domain', 'remove-domain', 'conflicts', 'sync-dns')]
    [string]$Action = 'status',
    [string]$Mode = '',
    [string]$Services = '',
    [string]$Domain = '',
    [string]$Enabled = 'true',
    [switch]$Force,
    [switch]$NoRestartApps
)

$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $srcDir
$dataDir = Join-Path $rootDir 'data'
$configPath = Join-Path $rootDir 'config.json'
$proxyScript = Join-Path $srcDir 'AtlasProxy.ps1'
$logPath = Join-Path $dataDir 'atlasdpi.log'
$reportPath = Join-Path $dataDir 'atlasdpi-rapor.txt'
$hostsPath = "$env:SystemRoot\System32\drivers\etc\hosts"
$hostsBackup = Join-Path $dataDir 'hosts.atlasdpi.bak'
$taskName = 'AtlasDPI'
$beginMark = '# >>> ATLASDPI BASLANGIC (otomatik - elle duzenlemeyin)'
$endMark = '# <<< ATLASDPI BITIS'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

if (-not (Test-Path $dataDir)) {
    New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
}

function Ok([string]$t)   { Write-Host "[+] $t" -ForegroundColor Green }
function Info([string]$t) { Write-Host "[i] $t" -ForegroundColor Yellow }
function Bad([string]$t)  { Write-Host "[!] $t" -ForegroundColor Red }
function Step([string]$t) { Write-Host "# $t" -ForegroundColor Cyan }

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Read-Config {
    if (-not (Test-Path $configPath)) {
        return [ordered]@{
            version = '2.1.1'
            mode = 'auto'
            autoStart = $true
            httpsPort = 443
            httpPort = 80
            enableHttpRedirect = $true
            dnsIp = '127.53.53.53'
            dnsPort = 53
            apiPort = 44399
            services = [ordered]@{ Discord = $true; Roblox = $true }
            customDomains = @()
            logMaxBytes = 1048576
        }
    }
    $raw = [IO.File]::ReadAllText($configPath, [Text.Encoding]::UTF8)
    return ($raw | ConvertFrom-Json)
}

function Save-Config($cfg) {
    $json = $cfg | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText($configPath, $json + "`r`n", $utf8NoBom)
}

function Normalize-Domain([string]$raw) {
    if ([string]::IsNullOrWhiteSpace($raw)) { return '' }
    $s = $raw.Trim().ToLowerInvariant()
    if ($s.StartsWith('https://')) { $s = $s.Substring(8) }
    elseif ($s.StartsWith('http://')) { $s = $s.Substring(7) }
    $slash = $s.IndexOf('/')
    if ($slash -ge 0) { $s = $s.Substring(0, $slash) }
    $colon = $s.IndexOf(':')
    if ($colon -ge 0) { $s = $s.Substring(0, $colon) }
    $s = $s.Trim('.')
    if ($s.Length -lt 3 -or $s.IndexOf('.') -lt 0 -or $s.IndexOf(' ') -ge 0) { return '' }
    return $s
}

$DiscordCoreHosts = @(
    'discord.com', 'www.discord.com', 'canary.discord.com', 'ptb.discord.com',
    'gateway.discord.gg', 'discord.gg', 'cdn.discordapp.com', 'media.discordapp.net',
    'images-ext-1.discordapp.net', 'images-ext-2.discordapp.net', 'latency.discord.media',
    'status.discord.com', 'discord.media', 'discord.co', 'discord.new', 'discord.gift',
    'discord.dev', 'discordapp.com', 'discordapp.net', 'discordcdn.com', 'discordstatus.com'
)

$DiscordNrpt = @(
    '.discord.com', '.discord.gg', '.discord.media', '.discord.co', '.discord.new',
    '.discord.gift', '.discord.dev', '.discordapp.com', '.discordapp.net',
    '.discordcdn.com', '.discordstatus.com'
)

$RobloxCoreHosts = @(
    'roblox.com', 'www.roblox.com', 'web.roblox.com', 'api.roblox.com', 'auth.roblox.com',
    'users.roblox.com', 'friends.roblox.com', 'games.roblox.com', 'catalog.roblox.com',
    'assetdelivery.roblox.com', 'thumbnails.roblox.com', 'presence.roblox.com',
    'chat.roblox.com', 'voice.roblox.com', 'economy.roblox.com', 'rbxcdn.com', 'blox.com'
)

$RobloxNrpt = @(
    '.roblox.com', '.rbxcdn.com', '.rbx.com', '.blox.com', '.robloxlabs.com', '.rbxinfra.net'
)

$WattpadCoreHosts = @('wattpad.com', 'www.wattpad.com', 'w.tt', 'api.wattpad.com', 'wattpad.net')
$WattpadNrpt = @('.wattpad.com', '.w.tt', '.wattpad.net')

$ArchiveCoreHosts = @('archive.org', 'www.archive.org', 'web.archive.org', 'pastebin.com', 'www.pastebin.com')
$ArchiveNrpt = @('.archive.org', '.pastebin.com')

function Get-ActiveHostsList($cfg) {
    $list = New-Object System.Collections.Generic.List[string]
    if ($cfg.services.Discord) {
        foreach ($h in $DiscordCoreHosts) { if (-not $list.Contains($h)) { $list.Add($h) } }
    }
    if ($cfg.services.Roblox) {
        foreach ($h in $RobloxCoreHosts) { if (-not $list.Contains($h)) { $list.Add($h) } }
    }
    if ($cfg.services.Wattpad) {
        foreach ($h in $WattpadCoreHosts) { if (-not $list.Contains($h)) { $list.Add($h) } }
    }
    if ($cfg.services.Archive) {
        foreach ($h in $ArchiveCoreHosts) { if (-not $list.Contains($h)) { $list.Add($h) } }
    }
    if ($cfg.customDomains) {
        foreach ($d in $cfg.customDomains) {
            $n = Normalize-Domain $d
            if ($n -and -not $list.Contains($n)) {
                $list.Add($n)
                if (-not $n.StartsWith('www.') -and -not $list.Contains("www.$n")) {
                    $list.Add("www.$n")
                }
            }
        }
    }
    return $list.ToArray()
}

function Get-ActiveNrptList($cfg) {
    $list = New-Object System.Collections.Generic.List[string]
    if ($cfg.services.Discord) {
        foreach ($n in $DiscordNrpt) { if (-not $list.Contains($n)) { $list.Add($n) } }
    }
    if ($cfg.services.Roblox) {
        foreach ($n in $RobloxNrpt) { if (-not $list.Contains($n)) { $list.Add($n) } }
    }
    if ($cfg.services.Wattpad) {
        foreach ($n in $WattpadNrpt) { if (-not $list.Contains($n)) { $list.Add($n) } }
    }
    if ($cfg.services.Archive) {
        foreach ($n in $ArchiveNrpt) { if (-not $list.Contains($n)) { $list.Add($n) } }
    }
    if ($cfg.customDomains) {
        foreach ($d in $cfg.customDomains) {
            $n = Normalize-Domain $d
            if ($n) {
                $ns = ".$n"
                if (-not $list.Contains($ns)) { $list.Add($ns) }
            }
        }
    }
    return $list.ToArray()
}

function Read-HostsText {
    if (Test-Path $hostsPath) { return [IO.File]::ReadAllText($hostsPath, [Text.Encoding]::ASCII) }
    return ''
}

function Test-HostsActive {
    return (Read-HostsText) -match [regex]::Escape($beginMark)
}

function Remove-AtlasBlock([string]$text) {
    $pattern = '(?s)\r?\n?' + [regex]::Escape($beginMark) + '.*?' + [regex]::Escape($endMark) + '\r?\n?'
    return ([regex]::Replace($text, $pattern, "`r`n")).TrimEnd() + "`r`n"
}

function Remove-ForeignEntries([string]$text, [string[]]$domains) {
    $domSet = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($d in $domains) { [void]$domSet.Add($d) }
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($line in ($text -split "`r?`n")) {
        $trim = $line.Trim()
        if (-not $trim -or $trim.StartsWith('#')) {
            $out.Add($line)
            continue
        }
        $parts = $trim -split '\s+'
        $conflict = $false
        for ($i = 1; $i -lt $parts.Length; $i++) {
            if ($parts[$i].StartsWith('#')) { break }
            if ($domSet.Contains($parts[$i])) { $conflict = $true; break }
        }
        if (-not $conflict) { $out.Add($line) }
    }
    return ($out -join "`r`n")
}

function Write-HostsSafe([string]$text) {
    if ((Test-Path $hostsPath) -and -not (Test-Path $hostsBackup)) {
        Copy-Item -Path $hostsPath -Destination $hostsBackup -Force
        Ok "Orijinal hosts yedeklendi: $hostsBackup"
    }
    $clean = $text.TrimEnd() + "`r`n"
    for ($i = 0; $i -lt 5; $i++) {
        try {
            $item = Get-Item $hostsPath -ErrorAction SilentlyContinue
            if ($item -and $item.IsReadOnly) { $item.IsReadOnly = $false }
            [IO.File]::WriteAllText($hostsPath, $clean, $utf8NoBom)
            return $true
        } catch {
            Start-Sleep -Milliseconds 300
        }
    }
    return $false
}

function Update-HostsAndNrpt($cfg) {
    if (-not (Test-Admin)) {
        Bad "hosts ve NRPT guncellemesi icin Yonetici yetkisi gerekli."
        return $false
    }
    $hostsList = Get-ActiveHostsList $cfg
    $nrptList = Get-ActiveNrptList $cfg
    $orig = Read-HostsText
    $base = Remove-AtlasBlock $orig
    $base = Remove-ForeignEntries $base $hostsList

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine($base.TrimEnd())
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine($beginMark)
    foreach ($h in $hostsList) {
        [void]$sb.AppendLine("127.0.0.1`t$h")
    }
    [void]$sb.AppendLine($endMark)

    if (-not (Write-HostsSafe $sb.ToString())) {
        Bad "hosts dosyasi yazilamadi (antivirus engelliyor olabilir)."
        return $false
    }
    Ok "hosts blogu guncellendi ($($hostsList.Count) alan adi)."

    Remove-AtlasNrptRules
    $dnsIp = if ($cfg.dnsIp) { $cfg.dnsIp } else { '127.53.53.53' }
    $okCount = 0
    foreach ($ns in $nrptList) {
        try {
            Add-DnsClientNrptRule -Namespace $ns -NameServers $dnsIp -Comment 'AtlasDPI' -ErrorAction Stop | Out-Null
            $okCount++
        } catch { }
    }
    Ok "NRPT DNS kurallari eklendi ($okCount adet -> $dnsIp)."
    try { ipconfig /flushdns | Out-Null } catch { }
    return $true
}

function Get-AtlasNrptRules {
    return @(Get-DnsClientNrptRule -ErrorAction SilentlyContinue | Where-Object { $_.Comment -eq 'AtlasDPI' })
}

function Remove-AtlasNrptRules {
    foreach ($r in (Get-AtlasNrptRules)) {
        try { Remove-DnsClientNrptRule -Name $r.Name -Force -ErrorAction SilentlyContinue } catch { }
    }
}

function Invoke-Api([string]$method, [string]$path, [int]$timeoutMs = 1500) {
    $cfg = Read-Config
    $apiPort = if ($cfg.apiPort) { [int]$cfg.apiPort } else { 44399 }
    $url = "http://127.0.0.1:$apiPort$path"
    try {
        $req = [System.Net.HttpWebRequest]::Create($url)
        $req.Method = $method
        $req.Timeout = $timeoutMs
        $req.ReadWriteTimeout = $timeoutMs
        $req.Proxy = $null
        $resp = $req.GetResponse()
        try {
            $sr = New-Object IO.StreamReader($resp.GetResponseStream(), [Text.Encoding]::UTF8)
            $body = $sr.ReadToEnd()
            $sr.Close()
            return ($body | ConvertFrom-Json)
        } finally {
            $resp.Close()
        }
    } catch {
        return $null
    }
}

function Get-ProxyProcesses {
    return @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine -like '*AtlasProxy.ps1*' })
}

function Stop-ProxyGraceful {
    $st = Invoke-Api 'GET' '/status' 800
    if ($st) {
        Info "API uzerinden guvenli kapatma isteniyor..."
        [void](Invoke-Api 'POST' '/shutdown' 1200)
        for ($i = 0; $i -lt 15; $i++) {
            Start-Sleep -Milliseconds 200
            if ((Get-ProxyProcesses).Count -eq 0) {
                Ok "Proxy guvenli sekilde durduruldu."
                return
            }
        }
    }
    $procs = Get-ProxyProcesses
    foreach ($p in $procs) {
        try { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue } catch { }
    }
    if ($procs.Count -gt 0) {
        Ok "Proxy surecleri sonlandirildi ($($procs.Count))."
    } else {
        Info "Calisan proxy bulunamadi."
    }
}

function Start-ProxyProcess {
    if ((Get-ProxyProcesses).Count -gt 0) {
        Info "Proxy zaten calisiyor."
        return $true
    }
    $args = "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$proxyScript`" -ConfigPath `"$configPath`""
    Start-Process -FilePath 'conhost.exe' -ArgumentList $args -WindowStyle Hidden
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 250
        $st = Invoke-Api 'GET' '/status' 800
        if ($st -and $st.running) {
            Ok "Proxy baslatildi (aktif yontem: $($st.activeStrategy), port: $($st.httpsPort))."
            return $true
        }
    }
    Bad "Proxy baslatildi fakat API yanit vermedi. Loglari kontrol edin: $logPath"
    return $false
}

function Register-AtlasTask {
    if (-not (Test-Admin)) { return $false }
    try {
        $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$proxyScript`" -ConfigPath `"$configPath`"" -WorkingDirectory $rootDir
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Seconds 0)
        $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description 'AtlasDPI Yerel DPI/SNI Bypass Proxy' -Force | Out-Null
        Ok "Zamanlanmis gorev kaydedildi ($taskName - oturum acilisinda sessiz baslar)."
        return $true
    } catch {
        Bad "Zamanlanmis gorev olusturulamadi: $($_.Exception.Message)"
        return $false
    }
}

function Get-ConflictReport {
    $found = @()
    $names = @('goodbyedpi', 'winws', 'zapret', 'splitwire', 'emydpi')
    foreach ($p in (Get-Process -ErrorAction SilentlyContinue)) {
        foreach ($n in $names) {
            if ($p.ProcessName -like "*$n*") {
                $found += "Surec: $($p.ProcessName) (PID $($p.Id))"
            }
        }
    }
    foreach ($s in (Get-Service -ErrorAction SilentlyContinue)) {
        foreach ($n in $names) {
            if ($s.Name -like "*$n*" -or $s.DisplayName -like "*$n*") {
                if ($s.Status -eq 'Running') {
                    $found += "Hizmet: $($s.Name) ($($s.Status))"
                }
            }
        }
    }
    try {
        $conns = Get-NetTCPConnection -LocalPort 443 -State Listen -ErrorAction SilentlyContinue
        foreach ($c in $conns) {
            $owner = Get-Process -Id $c.OwningProcess -ErrorAction SilentlyContinue
            if ($owner -and $owner.ProcessName -notlike 'powershell*') {
                $found += "Port 443 Mesgul: $($owner.ProcessName) (PID $($owner.Id))"
            }
        }
    } catch { }
    return $found
}

function Restart-TargetApps($cfg) {
    if ($NoRestartApps) { return }
    if ($cfg.services.Discord) {
        $dp = Get-Process -Name 'Discord' -ErrorAction SilentlyContinue
        if ($dp) {
            Info "Discord yeniden baslatiliyor..."
            $dp | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 1
            $updater = Join-Path $env:LOCALAPPDATA 'Discord\Update.exe'
            if (Test-Path $updater) {
                Start-Process -FilePath $updater -ArgumentList '--processStart Discord.exe'
            }
        }
    }
}

# ==================== Actions ====================
$cfg = Read-Config

switch ($Action) {
    'install' {
        Step "AtlasDPI Kurulum / Onarim"
        if (-not (Test-Admin)) {
            Bad "Kurulum icin bu betigi Yonetici olarak calistirin."
            exit 1
        }
        $conflicts = Get-ConflictReport
        if ($conflicts.Count -gt 0) {
            Info "Olasi cakisabilecek arac/port tespit edildi:"
            foreach ($c in $conflicts) { Write-Host "    - $c" -ForegroundColor Yellow }
        }
        Stop-ProxyGraceful
        [void](Update-HostsAndNrpt $cfg)
        $autoStart = if ($null -eq $cfg.autoStart) { $true } else { [bool]$cfg.autoStart }
        if ($autoStart) {
            [void](Register-AtlasTask)
        } else {
            try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue } catch { }
            Info "Otomatik baslatma kapali (istege bagli olarak Ayarlar'dan acabilirsiniz)."
        }
        [void](Start-ProxyProcess)
        Restart-TargetApps $cfg
        Ok "Kurulum tamamlandi!"
    }

    'uninstall' {
        Step "AtlasDPI Tamamen Kaldiriliyor"
        if (-not (Test-Admin)) {
            Bad "Kaldirma icin Yonetici yetkisi gerekli."
            exit 1
        }
        Stop-ProxyGraceful
        try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue; Ok "Zamanlanmis gorev silindi." } catch { }
        Remove-AtlasNrptRules
        Ok "NRPT kurallari temizlendi."
        $clean = Remove-AtlasBlock (Read-HostsText)
        if (Write-HostsSafe $clean) { Ok "hosts blogu temizlendi." }
        try { ipconfig /flushdns | Out-Null } catch { }
        Ok "AtlasDPI sistemden tamamen kaldirildi."
    }

    'start' {
        [void](Start-ProxyProcess)
    }

    'stop' {
        Stop-ProxyGraceful
    }

    'restart' {
        Stop-ProxyGraceful
        Start-Sleep -Milliseconds 400
        [void](Start-ProxyProcess)
    }

    'sync-dns' {
        if (-not (Update-HostsAndNrpt $cfg)) { exit 1 }
        [void](Invoke-Api 'POST' '/reload' 1500)
    }

    'set-mode' {
        $valid = @('auto', 'oob2', 'oob', 'oob_tlsrec', 'disorder', 'disorder_sni', 'fake5', 'fake3', 'fake8', 'fake12', 'mix', 'tlsrec', 'tlsrec_mid', 'recfrag', 'multi', 'frag')
        $m = $Mode.Trim().ToLowerInvariant()
        if ($valid -notcontains $m) {
            Bad "Gecersiz yontem: $m"
            exit 1
        }
        $cfg.mode = $m
        Save-Config $cfg
        Ok "Mod guncellendi: $m"
        $res = Invoke-Api 'POST' '/reload' 1500
        if ($res) { Ok "Calisan proxy canli yenilendi." }
    }

    'set-services' {
        $parts = @($Services -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() })
        $cfg.services | Add-Member -NotePropertyName 'Discord' -NotePropertyValue ($parts -contains 'discord') -Force
        $cfg.services | Add-Member -NotePropertyName 'Roblox'  -NotePropertyValue ($parts -contains 'roblox')  -Force
        $cfg.services | Add-Member -NotePropertyName 'Wattpad' -NotePropertyValue ($parts -contains 'wattpad') -Force
        $cfg.services | Add-Member -NotePropertyName 'Archive' -NotePropertyValue ($parts -contains 'archive') -Force
        $cfg.version = '2.1.0'
        Save-Config $cfg
        Ok "Servis secimi kaydedildi: Discord=$($cfg.services.Discord), Roblox=$($cfg.services.Roblox), Wattpad=$($cfg.services.Wattpad), Archive=$($cfg.services.Archive)"
        if (Test-Admin) { [void](Update-HostsAndNrpt $cfg) }
        [void](Invoke-Api 'POST' '/reload' 1500)
    }

    'set-autostart' {
        $en = @('true', '1', 'yes', 'on') -contains $Enabled.Trim().ToLowerInvariant()
        $cfg | Add-Member -NotePropertyName 'autoStart' -NotePropertyValue $en -Force
        Save-Config $cfg
        if (-not (Test-Admin)) {
            Bad "Otomatik baslatma ayarini degistirmek icin Yonetici yetkisi gerekli."
            exit 1
        }
        if ($en) {
            [void](Register-AtlasTask)
            Ok "Windows baslangicinda otomatik baslatma acildi."
        } else {
            try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue } catch { }
            Ok "Windows baslangicinda otomatik baslatma kapatildi."
        }
    }

    'add-domain' {
        $d = Normalize-Domain $Domain
        if (-not $d) { Bad "Gecersiz alan adi: $Domain"; exit 1 }
        $list = New-Object System.Collections.Generic.List[string]
        if ($cfg.customDomains) { foreach ($x in $cfg.customDomains) { if (-not $list.Contains($x)) { $list.Add($x) } } }
        if (-not $list.Contains($d)) {
            $list.Add($d)
            $cfg.customDomains = $list.ToArray()
            Save-Config $cfg
            Ok "Ozel alan adi eklendi: $d"
        } else {
            Info "Alan adi zaten listede: $d"
        }
        if (Test-Admin) { [void](Update-HostsAndNrpt $cfg) }
        [void](Invoke-Api 'POST' '/reload' 1500)
    }

    'remove-domain' {
        $d = Normalize-Domain $Domain
        $list = New-Object System.Collections.Generic.List[string]
        if ($cfg.customDomains) {
            foreach ($x in $cfg.customDomains) {
                if ((Normalize-Domain $x) -ne $d) { $list.Add($x) }
            }
        }
        $cfg.customDomains = $list.ToArray()
        Save-Config $cfg
        Ok "Ozel alan adi kaldirildi: $d"
        if (Test-Admin) { [void](Update-HostsAndNrpt $cfg) }
        [void](Invoke-Api 'POST' '/reload' 1500)
    }

    'conflicts' {
        Step "Cakisma ve Port 443 Kontrolu"
        $c = Get-ConflictReport
        if ($c.Count -eq 0) {
            Ok "Cakisan arac veya port 443 engeli bulunamadi."
        } else {
            foreach ($item in $c) { Bad $item }
        }
    }

    'test' {
        Step "Paralel Hat ve Yontem Testi"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $proxyScript -ConfigPath $configPath -Diagnose -ReportPath $reportPath
    }

    'log' {
        if (Test-Path $logPath) {
            Get-Content -Path $logPath -Tail 40 -Encoding UTF8
        } else {
            Info "Henuz log dosyasi olusmamis: $logPath"
        }
    }

    'status' {
        $st = Invoke-Api 'GET' '/status' 1000
        $hostsOk = Test-HostsActive
        $nrptCount = (Get-AtlasNrptRules).Count
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue

        Write-Host "  Durum          : " -NoNewline
        if ($st -and $st.running) { Write-Host "CALISIYOR (v$($st.version))" -ForegroundColor Green }
        else { Write-Host "DURDURULDU" -ForegroundColor Red }

        Write-Host "  Mod / Yontem   : " -NoNewline
        if ($st) { Write-Host "$($st.mode) / $($st.activeStrategy)" -ForegroundColor Cyan }
        else { Write-Host "$($cfg.mode)" -ForegroundColor Yellow }

        Write-Host "  Hosts / NRPT   : " -NoNewline
        Write-Host ("{0} / {1} kural" -f $(if ($hostsOk) { 'AKTIF' } else { 'YOK' }), $nrptCount)

        Write-Host "  Otomatik Basla : " -NoNewline
        Write-Host $(if ($task) { 'AKTIF' } else { 'KAPALI' })

        $wState = if ($cfg.services.Wattpad) {'ACIK'} else {'KAPALI'}
        $aState = if ($cfg.services.Archive) {'ACIK'} else {'KAPALI'}
        Write-Host "  Servisler      : Discord=$(if ($cfg.services.Discord) {'ACIK'} else {'KAPALI'}), Roblox=$(if ($cfg.services.Roblox) {'ACIK'} else {'KAPALI'}), Wattpad=$wState, Archive=$aState"
        $cd = if ($cfg.customDomains -and $cfg.customDomains.Count -gt 0) { $cfg.customDomains -join ', ' } else { '(yok)' }
        Write-Host "  Ozel Alan Adi  : $cd"

        if ($st) {
            $mbIn = [math]::Round(($st.bytesIn / 1MB), 2)
            $mbOut = [math]::Round(($st.bytesOut / 1MB), 2)
            Write-Host "  Baglanti       : $($st.activeConnections) aktif / $($st.totalConnections) toplam ($($st.failedConnections) hata)"
            Write-Host "  DNS / Gecikme  : $($st.activeDohProvider) ($($st.dnsCacheHits) isabet) / Ort. $($st.avgLatencyMs) ms"
            Write-Host "  Veri Transferi : $mbIn MB giden / $mbOut MB gelen"
            Write-Host "  Ag Kimligi     : $($st.networkId)"
        }
    }
}
