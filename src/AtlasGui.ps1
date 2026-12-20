# AtlasDPI Modern Karanlik Tema Arayuzu (WinForms + Sistem Tepsisi)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

[System.Windows.Forms.Application]::EnableVisualStyles()

$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $srcDir
$dataDir = Join-Path $rootDir 'data'
$configPath = Join-Path $rootDir 'config.json'
$managerScript = Join-Path $srcDir 'AtlasManager.ps1'
$proxyScript = Join-Path $srcDir 'AtlasProxy.ps1'
$reportPath = Join-Path $dataDir 'atlasdpi-rapor.txt'
$logPath = Join-Path $dataDir 'atlasdpi.log'

# ---- Renk Paleti (Modern Dark) ----
$bgMain   = [Drawing.Color]::FromArgb(18, 20, 26)
$bgCard   = [Drawing.Color]::FromArgb(27, 30, 39)
$bgInput  = [Drawing.Color]::FromArgb(36, 40, 52)
$fgText   = [Drawing.Color]::FromArgb(236, 240, 248)
$fgMuted  = [Drawing.Color]::FromArgb(148, 158, 178)
$accent   = [Drawing.Color]::FromArgb(88, 101, 242)
$accentOk = [Drawing.Color]::FromArgb(52, 199, 122)
$accentErr= [Drawing.Color]::FromArgb(235, 87, 87)
$accentWrn= [Drawing.Color]::FromArgb(242, 185, 76)
$borderC  = [Drawing.Color]::FromArgb(46, 52, 68)

$fontMain = New-Object Drawing.Font('Segoe UI', 9.5)
$fontBold = New-Object Drawing.Font('Segoe UI', 9.5, [Drawing.FontStyle]::Bold)
$fontTitle= New-Object Drawing.Font('Segoe UI', 14, [Drawing.FontStyle]::Bold)
$fontKpi  = New-Object Drawing.Font('Segoe UI', 15, [Drawing.FontStyle]::Bold)
$fontMono = New-Object Drawing.Font('Consolas', 9)

function Read-GuiConfig {
    if (Test-Path $configPath) {
        return ([IO.File]::ReadAllText($configPath, [Text.Encoding]::UTF8) | ConvertFrom-Json)
    }
    return [pscustomobject]@{
        version = '1.0.0'
        mode = 'auto'
        apiPort = 44399
        services = [pscustomobject]@{ Discord = $true; Roblox = $true }
        customDomains = @()
    }
}

function Invoke-GuiApi([string]$method, [string]$path, [int]$timeoutMs = 1000) {
    $cfg = Read-GuiConfig
    $apiPort = if ($cfg.apiPort) { [int]$cfg.apiPort } else { 44399 }
    try {
        $req = [System.Net.HttpWebRequest]::Create("http://127.0.0.1:$apiPort$path")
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

function Run-ManagerAction([string]$argsStr, [bool]$wait = $true) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'powershell.exe'
    $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$managerScript`" $argsStr"
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    $psi.CreateNoWindow = $true
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if ($wait) { $p.WaitForExit(15000) | Out-Null }
}

function New-DarkButton([string]$text, [int]$x, [int]$y, [int]$w, [int]$h, [Drawing.Color]$bg) {
    $b = New-Object Windows.Forms.Button
    $b.Text = $text
    $b.Location = New-Object Drawing.Point($x, $y)
    $b.Size = New-Object Drawing.Size($w, $h)
    $b.FlatStyle = 'Flat'
    $b.FlatAppearance.BorderSize = 0
    $b.BackColor = $bg
    $b.ForeColor = [Drawing.Color]::White
    $b.Font = $fontBold
    $b.Cursor = [Windows.Forms.Cursors]::Hand
    return $b
}

function New-KpiCard([int]$x, [int]$y, [int]$w, [int]$h, [string]$title) {
    $panel = New-Object Windows.Forms.Panel
    $panel.Location = New-Object Drawing.Point($x, $y)
    $panel.Size = New-Object Drawing.Size($w, $h)
    $panel.BackColor = $bgCard

    $lblTitle = New-Object Windows.Forms.Label
    $lblTitle.Text = $title
    $lblTitle.Location = New-Object Drawing.Point(14, 10)
    $lblTitle.Size = New-Object Drawing.Size(($w - 28), 20)
    $lblTitle.ForeColor = $fgMuted
    $lblTitle.Font = $fontMain
    $panel.Controls.Add($lblTitle)

    $lblVal = New-Object Windows.Forms.Label
    $lblVal.Text = '-'
    $lblVal.Location = New-Object Drawing.Point(14, 34)
    $lblVal.Size = New-Object Drawing.Size(($w - 28), 32)
    $lblVal.ForeColor = $fgText
    $lblVal.Font = $fontKpi
    $panel.Controls.Add($lblVal)

    $lblSub = New-Object Windows.Forms.Label
    $lblSub.Text = ''
    $lblSub.Location = New-Object Drawing.Point(14, 68)
    $lblSub.Size = New-Object Drawing.Size(($w - 28), 20)
    $lblSub.ForeColor = $fgMuted
    $lblSub.Font = New-Object Drawing.Font('Segoe UI', 8.5)
    $panel.Controls.Add($lblSub)

    return @{ Panel = $panel; Value = $lblVal; Sub = $lblSub }
}

# ==================== Ana Pencere ====================
$form = New-Object Windows.Forms.Form
$form.Text = 'AtlasDPI v1.0 - Gelismis Yerel DPI/SNI Atlatma'
$form.Size = New-Object Drawing.Size(800, 560)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedSingle'
$form.MaximizeBox = $false
$form.BackColor = $bgMain
$form.ForeColor = $fgText
$form.Font = $fontMain

# Ust baslik cubugu
$lblHeader = New-Object Windows.Forms.Label
$lblHeader.Text = 'AtlasDPI'
$lblHeader.Location = New-Object Drawing.Point(20, 14)
$lblHeader.Size = New-Object Drawing.Size(125, 30)
$lblHeader.Font = $fontTitle
$lblHeader.ForeColor = $fgText
$form.Controls.Add($lblHeader)

$lblSubtitle = New-Object Windows.Forms.Label
$lblSubtitle.Text = 'Surucusuz | Harici EXE yok | Asenkron SNI Proxy + Dogrudan DoH'
$lblSubtitle.Location = New-Object Drawing.Point(150, 21)
$lblSubtitle.Size = New-Object Drawing.Size(440, 20)
$lblSubtitle.ForeColor = $fgMuted
$form.Controls.Add($lblSubtitle)

$lblBadge = New-Object Windows.Forms.Label
$lblBadge.Text = 'KONTROL EDILIYOR...'
$lblBadge.Location = New-Object Drawing.Point(600, 16)
$lblBadge.Size = New-Object Drawing.Size(170, 28)
$lblBadge.TextAlign = 'MiddleCenter'
$lblBadge.BackColor = $bgCard
$lblBadge.ForeColor = $accentWrn
$lblBadge.Font = $fontBold
$form.Controls.Add($lblBadge)

# Sekmeler
$tabs = New-Object Windows.Forms.TabControl
$tabs.Location = New-Object Drawing.Point(16, 56)
$tabs.Size = New-Object Drawing.Size(754, 452)
$tabs.Font = $fontMain

$tabDash = New-Object Windows.Forms.TabPage('Genel Bakis')
$tabDash.BackColor = $bgMain
$tabDomains = New-Object Windows.Forms.TabPage('Ozel Alan Adlari')
$tabDomains.BackColor = $bgMain
$tabBench = New-Object Windows.Forms.TabPage('Hat Testi')
$tabBench.BackColor = $bgMain
$tabLogs = New-Object Windows.Forms.TabPage('Canli Loglar')
$tabLogs.BackColor = $bgMain

[void]$tabs.TabPages.Add($tabDash)
[void]$tabs.TabPages.Add($tabDomains)
[void]$tabs.TabPages.Add($tabBench)
[void]$tabs.TabPages.Add($tabLogs)
$form.Controls.Add($tabs)

# ==================== Sekme 1: Genel Bakis ====================
$cardStrategy = New-KpiCard 12 14 172 98 'AKTIF YONTEM'
$cardConns    = New-KpiCard 196 14 172 98 'BAGLANTILAR'
$cardDns      = New-KpiCard 380 14 172 98 'DNS ONBELLEK'
$cardTraffic  = New-KpiCard 564 14 172 98 'VERI AKTARIMI'

$tabDash.Controls.Add($cardStrategy.Panel)
$tabDash.Controls.Add($cardConns.Panel)
$tabDash.Controls.Add($cardDns.Panel)
$tabDash.Controls.Add($cardTraffic.Panel)

# Kontrol paneli karti
$pnlCtrl = New-Object Windows.Forms.Panel
$pnlCtrl.Location = New-Object Drawing.Point(12, 126)
$pnlCtrl.Size = New-Object Drawing.Size(724, 112)
$pnlCtrl.BackColor = $bgCard
$tabDash.Controls.Add($pnlCtrl)

$lblCtrlTitle = New-Object Windows.Forms.Label
$lblCtrlTitle.Text = 'Hizli Islemler'
$lblCtrlTitle.Location = New-Object Drawing.Point(14, 10)
$lblCtrlTitle.Size = New-Object Drawing.Size(200, 20)
$lblCtrlTitle.ForeColor = $fgMuted
$pnlCtrl.Controls.Add($lblCtrlTitle)

$btnInstall   = New-DarkButton 'Kur / Onar' 14 40 128 38 $accent
$btnStart     = New-DarkButton 'Baslat' 152 40 100 38 $accentOk
$btnStop      = New-DarkButton 'Durdur' 262 40 100 38 $accentErr
$btnRetune    = New-DarkButton 'Yeniden Ayarla' 372 40 132 38 ([Drawing.Color]::FromArgb(70, 82, 112))
$btnUninstall = New-DarkButton 'Tamamen Kaldir' 566 40 144 38 ([Drawing.Color]::FromArgb(110, 48, 54))

$pnlCtrl.Controls.Add($btnInstall)
$pnlCtrl.Controls.Add($btnStart)
$pnlCtrl.Controls.Add($btnStop)
$pnlCtrl.Controls.Add($btnRetune)
$pnlCtrl.Controls.Add($btnUninstall)

$lblActionStatus = New-Object Windows.Forms.Label
$lblActionStatus.Text = 'Hazir.'
$lblActionStatus.Location = New-Object Drawing.Point(14, 86)
$lblActionStatus.Size = New-Object Drawing.Size(696, 18)
$lblActionStatus.ForeColor = $fgMuted
$lblActionStatus.Font = New-Object Drawing.Font('Segoe UI', 8.5)
$pnlCtrl.Controls.Add($lblActionStatus)

# Ayarlar karti (Servisler + Yontem secici)
$pnlSet = New-Object Windows.Forms.Panel
$pnlSet.Location = New-Object Drawing.Point(12, 252)
$pnlSet.Size = New-Object Drawing.Size(724, 152)
$pnlSet.BackColor = $bgCard
$tabDash.Controls.Add($pnlSet)

$lblSvc = New-Object Windows.Forms.Label
$lblSvc.Text = 'Korunacak Servisler'
$lblSvc.Location = New-Object Drawing.Point(14, 12)
$lblSvc.Size = New-Object Drawing.Size(220, 20)
$lblSvc.ForeColor = $fgMuted
$pnlSet.Controls.Add($lblSvc)

$chkDiscord = New-Object Windows.Forms.CheckBox
$chkDiscord.Text = 'Discord (Ses ve Web dahil)'
$chkDiscord.Location = New-Object Drawing.Point(16, 40)
$chkDiscord.Size = New-Object Drawing.Size(220, 24)
$chkDiscord.ForeColor = $fgText
$pnlSet.Controls.Add($chkDiscord)

$chkRoblox = New-Object Windows.Forms.CheckBox
$chkRoblox.Text = 'Roblox (Oyun ve Web)'
$chkRoblox.Location = New-Object Drawing.Point(16, 68)
$chkRoblox.Size = New-Object Drawing.Size(220, 24)
$chkRoblox.ForeColor = $fgText
$pnlSet.Controls.Add($chkRoblox)

$btnSaveServices = New-DarkButton 'Servisleri Uygula' 16 102 150 32 $accent
$pnlSet.Controls.Add($btnSaveServices)

$lblMode = New-Object Windows.Forms.Label
$lblMode.Text = 'DPI Atlatma Yontemi'
$lblMode.Location = New-Object Drawing.Point(330, 12)
$lblMode.Size = New-Object Drawing.Size(220, 20)
$lblMode.ForeColor = $fgMuted
$pnlSet.Controls.Add($lblMode)

$cmbMode = New-Object Windows.Forms.ComboBox
$cmbMode.Location = New-Object Drawing.Point(330, 40)
$cmbMode.Size = New-Object Drawing.Size(210, 28)
$cmbMode.DropDownStyle = 'DropDownList'
$cmbMode.BackColor = $bgInput
$cmbMode.ForeColor = $fgText
$allModes = @('auto', 'oob2', 'oob', 'oob_tlsrec', 'disorder', 'disorder_sni', 'fake5', 'fake3', 'fake8', 'fake12', 'mix', 'tlsrec', 'tlsrec_mid', 'recfrag', 'multi', 'frag')
foreach ($m in $allModes) { [void]$cmbMode.Items.Add($m) }
$pnlSet.Controls.Add($cmbMode)

$btnSaveMode = New-DarkButton 'Yontemi Kaydet' 554 38 152 30 $accent
$pnlSet.Controls.Add($btnSaveMode)

$lblNetInfo = New-Object Windows.Forms.Label
$lblNetInfo.Text = 'Ag Kimligi: -  |  HTTP Redirect: -  |  Yerel DNS: -'
$lblNetInfo.Location = New-Object Drawing.Point(330, 108)
$lblNetInfo.Size = New-Object Drawing.Size(380, 24)
$lblNetInfo.ForeColor = $fgMuted
$lblNetInfo.Font = New-Object Drawing.Font('Segoe UI', 8.5)
$pnlSet.Controls.Add($lblNetInfo)

# Baslangic config yukle
$initCfg = Read-GuiConfig
$chkDiscord.Checked = [bool]$initCfg.services.Discord
$chkRoblox.Checked = [bool]$initCfg.services.Roblox
$idxMode = $cmbMode.Items.IndexOf([string]$initCfg.mode)
$cmbMode.SelectedIndex = if ($idxMode -ge 0) { $idxMode } else { 0 }

# ==================== Sekme 2: Ozel Alan Adlari ====================
$lblDomHint = New-Object Windows.Forms.Label
$lblDomHint.Text = 'Discord ve Roblox disinda atlatmak istediginiz alan adlarini ekleyebilirsiniz (ornek: example.org). Alt alan adlari otomatik kapsanir.'
$lblDomHint.Location = New-Object Drawing.Point(14, 14)
$lblDomHint.Size = New-Object Drawing.Size(720, 36)
$lblDomHint.ForeColor = $fgMuted
$tabDomains.Controls.Add($lblDomHint)

$txtDomain = New-Object Windows.Forms.TextBox
$txtDomain.Location = New-Object Drawing.Point(14, 58)
$txtDomain.Size = New-Object Drawing.Size(480, 28)
$txtDomain.BackColor = $bgInput
$txtDomain.ForeColor = $fgText
$txtDomain.BorderStyle = 'FixedSingle'
$tabDomains.Controls.Add($txtDomain)

$btnAddDom = New-DarkButton 'Ekle' 506 56 105 28 $accent
$btnDelDom = New-DarkButton 'Secileni Sil' 621 56 114 28 $accentErr
$tabDomains.Controls.Add($btnAddDom)
$tabDomains.Controls.Add($btnDelDom)

$lstDomains = New-Object Windows.Forms.ListBox
$lstDomains.Location = New-Object Drawing.Point(14, 98)
$lstDomains.Size = New-Object Drawing.Size(721, 300)
$lstDomains.BackColor = $bgCard
$lstDomains.ForeColor = $fgText
$lstDomains.BorderStyle = 'FixedSingle'
$tabDomains.Controls.Add($lstDomains)

function Refresh-DomainList {
    $lstDomains.Items.Clear()
    $c = Read-GuiConfig
    if ($c.customDomains) {
        foreach ($d in $c.customDomains) { [void]$lstDomains.Items.Add($d) }
    }
}
Refresh-DomainList

# ==================== Sekme 3: Hat Testi ====================
$btnRunBench = New-DarkButton 'Paralel Hat Testini Baslat (15 Yontem)' 14 14 280 34 $accent
$btnOpenReport = New-DarkButton 'Raporu Ac' 306 14 120 34 ([Drawing.Color]::FromArgb(70, 82, 112))
$tabBench.Controls.Add($btnRunBench)
$tabBench.Controls.Add($btnOpenReport)

$lblBenchInfo = New-Object Windows.Forms.Label
$lblBenchInfo.Text = 'Test henuz calistirilmadi.'
$lblBenchInfo.Location = New-Object Drawing.Point(440, 22)
$lblBenchInfo.Size = New-Object Drawing.Size(296, 20)
$lblBenchInfo.ForeColor = $fgMuted
$tabBench.Controls.Add($lblBenchInfo)

$gridBench = New-Object Windows.Forms.DataGridView
$gridBench.Location = New-Object Drawing.Point(14, 60)
$gridBench.Size = New-Object Drawing.Size(721, 344)
$gridBench.BackgroundColor = $bgCard
$gridBench.ForeColor = $fgText
$gridBench.GridColor = $borderC
$gridBench.BorderStyle = 'None'
$gridBench.AllowUserToAddRows = $false
$gridBench.AllowUserToDeleteRows = $false
$gridBench.ReadOnly = $true
$gridBench.RowHeadersVisible = $false
$gridBench.AutoSizeColumnsMode = 'Fill'
$gridBench.EnableHeadersVisualStyles = $false
$gridBench.ColumnHeadersDefaultCellStyle.BackColor = $bgInput
$gridBench.ColumnHeadersDefaultCellStyle.ForeColor = $fgText
$gridBench.DefaultCellStyle.BackColor = $bgCard
$gridBench.DefaultCellStyle.ForeColor = $fgText
$gridBench.DefaultCellStyle.SelectionBackColor = $accent
[void]$gridBench.Columns.Add('Host', 'Hedef')
[void]$gridBench.Columns.Add('Strategy', 'Yontem')
[void]$gridBench.Columns.Add('Status', 'Durum')
[void]$gridBench.Columns.Add('Latency', 'Gecikme (ms)')
$tabBench.Controls.Add($gridBench)

# ==================== Sekme 4: Canli Loglar ====================
$txtLogs = New-Object Windows.Forms.TextBox
$txtLogs.Location = New-Object Drawing.Point(14, 14)
$txtLogs.Size = New-Object Drawing.Size(721, 352)
$txtLogs.Multiline = $true
$txtLogs.ScrollBars = 'Vertical'
$txtLogs.ReadOnly = $true
$txtLogs.BackColor = [Drawing.Color]::FromArgb(14, 16, 21)
$txtLogs.ForeColor = [Drawing.Color]::FromArgb(204, 214, 232)
$txtLogs.Font = $fontMono
$txtLogs.BorderStyle = 'FixedSingle'
$tabLogs.Controls.Add($txtLogs)

$btnCopyLogs = New-DarkButton 'Kopyala' 14 374 110 30 $accent
$btnClearLogs = New-DarkButton 'Ekrani Temizle' 134 374 130 30 ([Drawing.Color]::FromArgb(70, 82, 112))
$btnOpenLogFile = New-DarkButton 'Log Dosyasini Ac' 274 374 140 30 ([Drawing.Color]::FromArgb(70, 82, 112))
$tabLogs.Controls.Add($btnCopyLogs)
$tabLogs.Controls.Add($btnClearLogs)
$tabLogs.Controls.Add($btnOpenLogFile)

# ==================== Sistem Tepsisi (NotifyIcon) ====================
$tray = New-Object Windows.Forms.NotifyIcon
$tray.Icon = [System.Drawing.SystemIcons]::Shield
$tray.Text = 'AtlasDPI - Yerel DPI/SNI Atlatma'
$tray.Visible = $true

$trayMenu = New-Object Windows.Forms.ContextMenuStrip
$miShow = $trayMenu.Items.Add('Arayuzu Goster')
$miStart = $trayMenu.Items.Add('Proxy Baslat')
$miStop = $trayMenu.Items.Add('Proxy Durdur')
$miRetune = $trayMenu.Items.Add('Yeniden Ayarla')
[void]$trayMenu.Items.Add('-')
$miExit = $trayMenu.Items.Add('Cikis')
$tray.ContextMenuStrip = $trayMenu

$script:allowExit = $false

$miShow.Add_Click({
    $form.Show()
    $form.WindowState = 'Normal'
    $form.Activate()
})
$tray.Add_DoubleClick({
    $form.Show()
    $form.WindowState = 'Normal'
    $form.Activate()
})
$miStart.Add_Click({ Run-ManagerAction '-Action start' $false })
$miStop.Add_Click({ Run-ManagerAction '-Action stop' $false })
$miRetune.Add_Click({ [void](Invoke-GuiApi 'POST' '/retune' 1000) })
$miExit.Add_Click({
    $script:allowExit = $true
    $tray.Visible = $false
    $form.Close()
})

$form.Add_FormClosing({
    param($s, $e)
    if (-not $script:allowExit) {
        $e.Cancel = $true
        $form.Hide()
        $tray.ShowBalloonTip(1500, 'AtlasDPI', 'AtlasDPI arka planda sistem tepsisinde calismaya devam ediyor.', [Windows.Forms.ToolTipIcon]::Info)
    } else {
        $tray.Visible = $false
    }
})

# ==================== Buton Olaylari ====================
$btnInstall.Add_Click({
    $lblActionStatus.Text = 'Kurulum / onarim yapiliyor...'
    Run-ManagerAction '-Action install' $true
    $lblActionStatus.Text = 'Kurulum / onarim tamamlandi.'
})

$btnStart.Add_Click({
    $lblActionStatus.Text = 'Proxy baslatiliyor...'
    Run-ManagerAction '-Action start' $false
    $lblActionStatus.Text = 'Baslatma komutu gonderildi.'
})

$btnStop.Add_Click({
    $lblActionStatus.Text = 'Proxy guvenli kapatiliyor...'
    Run-ManagerAction '-Action stop' $true
    $lblActionStatus.Text = 'Proxy durduruldu.'
})

$btnRetune.Add_Click({
    $r = Invoke-GuiApi 'POST' '/retune' 1200
    if ($r) { $lblActionStatus.Text = 'Paralel yontem taramasi baslatildi (~2-4 sn)...' }
    else { $lblActionStatus.Text = 'Proxy calismiyor; once baslatin.' }
})

$btnUninstall.Add_Click({
    $res = [Windows.Forms.MessageBox]::Show('AtlasDPI gorevi, hosts ve NRPT kurallari tamamen kaldirilacak. Emin misiniz?', 'Onay', 'YesNo', 'Warning')
    if ($res -eq 'Yes') {
        $lblActionStatus.Text = 'Kaldiriliyor...'
        Run-ManagerAction '-Action uninstall' $true
        $lblActionStatus.Text = 'AtlasDPI sistemden kaldirildi.'
    }
})

$btnSaveServices.Add_Click({
    $list = @()
    if ($chkDiscord.Checked) { $list += 'Discord' }
    if ($chkRoblox.Checked) { $list += 'Roblox' }
    $svcStr = $list -join ','
    Run-ManagerAction "-Action set-services -Services `"$svcStr`"" $true
    $lblActionStatus.Text = "Servis secimi uygulandi: $svcStr"
})

$btnSaveMode.Add_Click({
    $m = [string]$cmbMode.SelectedItem
    Run-ManagerAction "-Action set-mode -Mode `"$m`"" $true
    $lblActionStatus.Text = "Yontem kaydedildi: $m"
})

$btnAddDom.Add_Click({
    $d = $txtDomain.Text.Trim()
    if (-not $d) { return }
    Run-ManagerAction "-Action add-domain -Domain `"$d`"" $true
    $txtDomain.Text = ''
    Refresh-DomainList
})

$btnDelDom.Add_Click({
    if ($lstDomains.SelectedItem -eq $null) { return }
    $d = [string]$lstDomains.SelectedItem
    Run-ManagerAction "-Action remove-domain -Domain `"$d`"" $true
    Refresh-DomainList
})

$btnCopyLogs.Add_Click({
    if ($txtLogs.Text) { [Windows.Forms.Clipboard]::SetText($txtLogs.Text) }
})
$btnClearLogs.Add_Click({ $txtLogs.Text = '' })
$btnOpenLogFile.Add_Click({
    if (Test-Path $logPath) { Start-Process notepad.exe $logPath }
})
$btnOpenReport.Add_Click({
    if (Test-Path $reportPath) { Start-Process notepad.exe $reportPath }
})

# Arka plan hat testi
$script:benchProc = $null
$script:benchTmpOut = Join-Path $dataDir 'bench-live.tmp'

$btnRunBench.Add_Click({
    if ($script:benchProc -and -not $script:benchProc.HasExited) { return }
    $gridBench.Rows.Clear()
    $lblBenchInfo.Text = 'Test calisiyor, lutfen bekleyin...'
    $btnRunBench.Enabled = $false
    if (Test-Path $script:benchTmpOut) { Remove-Item $script:benchTmpOut -Force -ErrorAction SilentlyContinue }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'cmd.exe'
    $psi.Arguments = "/c powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$proxyScript`" -ConfigPath `"$configPath`" -Diagnose -ReportPath `"$reportPath`" > `"$($script:benchTmpOut)`" 2>&1"
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    $psi.CreateNoWindow = $true
    $psi.UseShellExecute = $false
    $script:benchProc = [System.Diagnostics.Process]::Start($psi)
})

# ==================== Canli Guncelleme Zamanlayicisi ====================
$timer = New-Object Windows.Forms.Timer
$timer.Interval = 1500
$timer.Add_Tick({
    $st = Invoke-GuiApi 'GET' '/status' 700
    if ($st -and $st.running) {
        $lblBadge.Text = 'CALISIYOR'
        $lblBadge.ForeColor = $accentOk
        $tray.Text = "AtlasDPI: Calisiyor ($($st.activeStrategy))"

        $cardStrategy.Value.Text = [string]$st.activeStrategy
        $cardStrategy.Sub.Text = "Mod: $($st.mode)" + $(if ($st.isTuning) { ' (taraniyor)' } else { '' })

        $cardConns.Value.Text = "$($st.activeConnections) / $($st.totalConnections)"
        $cardConns.Sub.Text = "Hata: $($st.failedConnections)"

        $cardDns.Value.Text = "$($st.dnsCacheHits)"
        $cardDns.Sub.Text = "Toplam sorgu: $($st.dnsQueries)"

        $mbTotal = [math]::Round((($st.bytesIn + $st.bytesOut) / 1MB), 2)
        $cardTraffic.Value.Text = "$mbTotal MB"
        $upMin = [math]::Floor($st.uptimeSeconds / 60)
        $cardTraffic.Sub.Text = "Calisma: ${upMin} dk"

        $httpSt = if ($st.httpRunning) { 'Acik' } else { 'Kapali' }
        $dnsSt = if ($st.dnsRunning) { 'Acik' } else { 'Kapali' }
        $lblNetInfo.Text = "Ag: $($st.networkId)  |  HTTP: $httpSt  |  DNS: $dnsSt"
    } else {
        $lblBadge.Text = 'DURDURULDU'
        $lblBadge.ForeColor = $accentErr
        $tray.Text = 'AtlasDPI: Durduruldu'
        $cardStrategy.Value.Text = '-'
        $cardStrategy.Sub.Text = 'Proxy kapali'
        $cardConns.Value.Text = '0 / 0'
        $cardConns.Sub.Text = ''
        $cardDns.Value.Text = '-'
        $cardDns.Sub.Text = ''
        $cardTraffic.Value.Text = '-'
        $cardTraffic.Sub.Text = ''
        $lblNetInfo.Text = 'Ag Kimligi: -  |  HTTP: -  |  DNS: -'
    }

    # Log sekmesi aciksa yenile
    if ($tabs.SelectedTab -eq $tabLogs) {
        $lg = Invoke-GuiApi 'GET' '/logs' 700
        if ($lg -and $lg.lines) {
            $newText = ($lg.lines -join "`r`n")
            if ($txtLogs.Text -ne $newText) {
                $txtLogs.Text = $newText
                $txtLogs.SelectionStart = $txtLogs.Text.Length
                $txtLogs.ScrollToCaret()
            }
        }
    }

    # Hat testi bittiyse tabloyu doldur
    if ($script:benchProc -and $script:benchProc.HasExited) {
        $script:benchProc = $null
        $btnRunBench.Enabled = $true
        $lblBenchInfo.Text = 'Test tamamlandi.'
        [void](Invoke-GuiApi 'POST' '/reload' 1000)
        if (Test-Path $script:benchTmpOut) {
            $lines = Get-Content -Path $script:benchTmpOut -Encoding UTF8 -ErrorAction SilentlyContinue
            foreach ($line in $lines) {
                if ($line -like 'RESULT|*') {
                    $p = $line -split '\|'
                    if ($p.Length -ge 5) {
                        $rowIdx = $gridBench.Rows.Add($p[1], $p[2], $p[4], $(if ([int]$p[3] -ge 0) { $p[3] } else { '-' }))
                        $row = $gridBench.Rows[$rowIdx]
                        if ($p[4] -eq 'OK') { $row.Cells[2].Style.ForeColor = $accentOk }
                        elseif ($p[4] -eq 'NOCONNECT') { $row.Cells[2].Style.ForeColor = $accentWrn }
                        else { $row.Cells[2].Style.ForeColor = $accentErr }
                    }
                } elseif ($line -like 'ISP|*') {
                    $lblBenchInfo.Text = 'ISP: ' + $line.Substring(4)
                }
            }
        }
    }
})
$timer.Start()

[void][Windows.Forms.Application]::Run($form)
$timer.Stop()
$tray.Dispose()
