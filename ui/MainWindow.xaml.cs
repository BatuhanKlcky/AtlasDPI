using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace AtlasDPI.UI
{
    public class BenchRow
    {
        public string Host { get; set; } = "";
        public string Strategy { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string LatencyText { get; set; } = "-";
        public Brush StatusBrush { get; set; } = Brushes.White;
    }

    public partial class MainWindow : Window
    {
        private readonly string _rootDir;
        private readonly string _dataDir;
        private readonly string _configPath;
        private readonly string _managerScript;
        private readonly string _proxyScript;
        private readonly string _logPath;
        private readonly string _reportPath;
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) };
        private readonly DispatcherTimer _pollTimer = new DispatcherTimer();
        private readonly ObservableCollection<BenchRow> _benchRows = new ObservableCollection<BenchRow>();
        private readonly ObservableCollection<string> _domainItems = new ObservableCollection<string>();
        private readonly WinForms.NotifyIcon _tray;

        private readonly Storyboard _orbSpin;
        private readonly Storyboard _orbPulse;

        private int _apiPort = 44399;
        private bool _isRunning;
        private bool _allowExit;
        private bool _animRunning;
        private bool _benchBusy;

        private static readonly Dictionary<string, string> ModeDescriptions = new Dictionary<string, string>
        {
            { "auto", "auto: 15 yöntemi paralel test eder ve en kararlı olanı çift doğrulamayla seçer (önerilen)." },
            { "oob2", "oob2: Kaydın 1. baytından sonra acil veri (URG) yollar. Superonline'da çok hızlı ve kararlıdır." },
            { "oob", "oob: Alan adının ilk harfinden sonra acil veri yollar." },
            { "oob_tlsrec", "oob_tlsrec: TLS kaydını böler ve acil veri (URG) ekler." },
            { "disorder", "disorder: İlk 2 baytı düşük TTL ile düşürür; ters sıra DPI'ları atlatır." },
            { "disorder_sni", "disorder_sni: SNI başlangıcında 2 baytı ters sırayla gönderir." },
            { "fake5", "fake5: TTL=5 sahte ClientHello gönderir (Vodafone Net vb.)." },
            { "fake3", "fake3: TTL=3 sahte ClientHello gönderir." },
            { "fake8", "fake8: TTL=8 sahte ClientHello gönderir." },
            { "fake12", "fake12: TTL=12 sahte ClientHello gönderir." },
            { "mix", "mix: tlsrec + disorder + fake birleşik koruma." },
            { "tlsrec", "tlsrec: ClientHello'yu 2 TLS kaydına böler." },
            { "tlsrec_mid", "tlsrec_mid: ClientHello'yu SNI'nın ortasından 2 TLS kaydına böler." },
            { "recfrag", "recfrag: TLS kaydı bölme + 1 baytlık TCP parçaları." },
            { "multi", "multi: Alan adını 3'er baytlık çok sayıda TLS kaydına böler." },
            { "frag", "frag: Paket başını 1 baytlık TCP parçalarına böler (son çare)." }
        };

        public MainWindow()
        {
            InitializeComponent();

            _rootDir = ResolveRootDir();
            _dataDir = Path.Combine(_rootDir, "data");
            _configPath = Path.Combine(_rootDir, "config.json");
            _managerScript = Path.Combine(_rootDir, "src", "AtlasManager.ps1");
            _proxyScript = Path.Combine(_rootDir, "src", "AtlasProxy.ps1");
            _logPath = Path.Combine(_dataDir, "atlasdpi.log");
            _reportPath = Path.Combine(_dataDir, "atlasdpi-rapor.txt");

            _orbSpin = (Storyboard)Resources["OrbSpinStoryboard"];
            _orbPulse = (Storyboard)Resources["OrbPulseStoryboard"];

            GridBench.ItemsSource = _benchRows;
            LstDomains.ItemsSource = _domainItems;

            foreach (var k in ModeDescriptions.Keys) CmbMode.Items.Add(k);
            CmbMode.SelectionChanged += (_, __) =>
            {
                if (CmbMode.SelectedItem is string m && ModeDescriptions.TryGetValue(m, out var desc))
                    LblModeDesc.Text = desc;
            };

            LoadConfigIntoUi();

            // Load embedded Glassy 3D icon for window/taskbar and system tray
            Drawing.Icon? trayIcon = null;
            try
            {
                var uri = new Uri("pack://application:,,,/atlasdpi.ico", UriKind.Absolute);
                var sri = Application.GetResourceStream(uri);
                if (sri != null)
                {
                    using var ms = new MemoryStream();
                    sri.Stream.CopyTo(ms);
                    byte[] iconBytes = ms.ToArray();
                    using (var wpfMs = new MemoryStream(iconBytes))
                    {
                        this.Icon = BitmapFrame.Create(wpfMs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    }
                    using (var winMs = new MemoryStream(iconBytes))
                    {
                        trayIcon = new Drawing.Icon(winMs);
                    }
                }
            }
            catch { }

            // System Tray setup
            _tray = new WinForms.NotifyIcon
            {
                Icon = trayIcon ?? Drawing.SystemIcons.Shield,
                Text = "AtlasDPI - Akıllı DPI/SNI Proxy",
                Visible = true
            };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Arayüzü Aç", null, (_, __) => RestoreFromTray());
            menu.Items.Add("Başlat", null, (_, __) => _ = RunManagerAsync("-Action start", false));
            menu.Items.Add("Durdur", null, (_, __) => _ = StopProxyAsync());
            menu.Items.Add("En İyi Yöntemi Bul", null, (_, __) => _ = RetuneAsync());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (_, __) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, __) => RestoreFromTray();

            _pollTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _pollTimer.Tick += async (_, __) => await PollStatusAsync();
            _pollTimer.Start();

            Loaded += async (_, __) =>
            {
                await PollStatusAsync();
                await HandleScreenshotArgIfPresentAsync();
            };
            Closing += Window_Closing;
        }

        private static string ResolveRootDir()
        {
            string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            if (File.Exists(Path.Combine(dir, "config.json"))) return dir;
            DirectoryInfo? cur = new DirectoryInfo(dir);
            for (int i = 0; i < 4 && cur != null; i++)
            {
                if (File.Exists(Path.Combine(cur.FullName, "config.json"))) return cur.FullName;
                cur = cur.Parent;
            }
            return dir;
        }

        private void LoadConfigIntoUi()
        {
            try
            {
                if (!File.Exists(_configPath)) return;
                string json = File.ReadAllText(_configPath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("apiPort", out var p) && p.TryGetInt32(out int port)) _apiPort = port;
                if (root.TryGetProperty("autoStart", out var ast)) ToggleAutoStart.IsChecked = ast.GetBoolean();
                else ToggleAutoStart.IsChecked = true;
                if (root.TryGetProperty("mode", out var m))
                {
                    string mode = m.GetString() ?? "auto";
                    int idx = CmbMode.Items.IndexOf(mode);
                    CmbMode.SelectedIndex = idx >= 0 ? idx : 0;
                }
                if (root.TryGetProperty("services", out var svc))
                {
                    if (svc.TryGetProperty("Discord", out var d)) ToggleDiscord.IsChecked = d.GetBoolean();
                    if (svc.TryGetProperty("Roblox", out var r)) ToggleRoblox.IsChecked = r.GetBoolean();
                    if (svc.TryGetProperty("Wattpad", out var w)) ToggleWattpad.IsChecked = w.GetBoolean();
                    if (svc.TryGetProperty("Archive", out var a)) ToggleArchive.IsChecked = a.GetBoolean();
                }

                _domainItems.Clear();
                if (root.TryGetProperty("customDomains", out var cds) && cds.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in cds.EnumerateArray())
                    {
                        string? s = el.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) _domainItems.Add(s);
                    }
                }
            }
            catch { }
        }

        private async Task PollStatusAsync()
        {
            try
            {
                string body = await _http.GetStringAsync($"http://127.0.0.1:{_apiPort}/status");
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                bool running = root.TryGetProperty("running", out var runEl) && runEl.GetBoolean();
                _isRunning = running;
                ApplyOrbState(running);

                string strat = root.TryGetProperty("activeStrategy", out var sEl) ? (sEl.GetString() ?? "-") : "-";
                string mode = root.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "auto") : "auto";
                string doh = root.TryGetProperty("activeDohProvider", out var dohEl) ? (dohEl.GetString() ?? "Cloudflare") : "Cloudflare";
                int avgMs = root.TryGetProperty("avgLatencyMs", out var latEl) ? latEl.GetInt32() : 0;
                bool tuning = root.TryGetProperty("isTuning", out var tEl) && tEl.GetBoolean();
                long active = root.TryGetProperty("activeConnections", out var aEl) ? aEl.GetInt64() : 0;
                long total = root.TryGetProperty("totalConnections", out var totEl) ? totEl.GetInt64() : 0;
                long failed = root.TryGetProperty("failedConnections", out var fEl) ? fEl.GetInt64() : 0;
                long dnsHits = root.TryGetProperty("dnsCacheHits", out var dhEl) ? dhEl.GetInt64() : 0;
                long bIn = root.TryGetProperty("bytesIn", out var biEl) ? biEl.GetInt64() : 0;
                long bOut = root.TryGetProperty("bytesOut", out var boEl) ? boEl.GetInt64() : 0;
                int upSec = root.TryGetProperty("uptimeSeconds", out var uEl) ? uEl.GetInt32() : 0;
                string netId = root.TryGetProperty("networkId", out var nEl) ? (nEl.GetString() ?? "-") : "-";
                int httpsPort = root.TryGetProperty("httpsPort", out var hpEl) ? hpEl.GetInt32() : 443;
                int httpPort = root.TryGetProperty("httpPort", out var htEl) ? htEl.GetInt32() : 80;
                string dnsIp = root.TryGetProperty("dnsIp", out var diEl) ? (diEl.GetString() ?? "127.53.53.53") : "127.53.53.53";
                int dnsPort = root.TryGetProperty("dnsPort", out var dpEl) ? dpEl.GetInt32() : 53;

                KpiStrategy.Text = strat;
                KpiStrategySub.Text = tuning ? "Tarama sürüyor..." : (avgMs > 0 ? $"Ort. {avgMs} ms · {mode}" : $"Mod: {mode}");
                KpiConns.Text = $"{active} / {total}";
                KpiConnsSub.Text = $"Hata: {failed}";
                KpiDns.Text = doh;
                KpiDnsSub.Text = $"{dnsHits} önbellek isabeti";
                double mb = Math.Round((bIn + bOut) / (1024.0 * 1024.0), 2);
                KpiTraffic.Text = $"{mb} MB";
                KpiTrafficSub.Text = $"Süre: {upSec / 60} dk";
                LblNetDetails.Text = $"Ağ Kimliği: {netId}  |  HTTPS: 127.0.0.1:{httpsPort}  |  HTTP: 127.0.0.1:{httpPort}  |  DNS: {dnsIp}:{dnsPort}";
                _tray.Text = $"AtlasDPI v2.1: Çalışıyor ({strat})";
            }
            catch
            {
                _isRunning = false;
                ApplyOrbState(false);
                KpiStrategy.Text = "—";
                KpiStrategySub.Text = "Proxy kapalı";
                KpiConns.Text = "0 / 0";
                KpiConnsSub.Text = "Hata: 0";
                KpiDns.Text = "—";
                KpiDnsSub.Text = "0 önbellek isabeti";
                KpiTraffic.Text = "0 MB";
                KpiTrafficSub.Text = "Süre: 0 dk";
                _tray.Text = "AtlasDPI v2.1: Durduruldu";
            }

            if (PageLogs.Visibility == Visibility.Visible)
            {
                await PollLogsAsync();
            }
        }

        private async Task PollLogsAsync()
        {
            try
            {
                string body = await _http.GetStringAsync($"http://127.0.0.1:{_apiPort}/logs");
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("lines", out var linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<string>();
                    foreach (var el in linesEl.EnumerateArray()) list.Add(el.GetString() ?? "");
                    string joined = string.Join(Environment.NewLine, list);
                    if (TxtLogs.Text != joined)
                    {
                        TxtLogs.Text = joined;
                        TxtLogs.ScrollToEnd();
                    }
                }
            }
            catch { }
        }

        private void ApplyOrbState(bool active)
        {
            if (active)
            {
                StatusPill.Background = new SolidColorBrush(Color.FromArgb(42, 16, 185, 129));
                StatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 16, 185, 129));
                StatusPillText.Text = "KORUMA AKTİF";
                StatusPillText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                SidebarDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                SidebarStateText.Text = "Koruma Aktif";
                HeroHeadline.Text = "Bağlantınız Korunuyor";
                HeroSubline.Text = "Discord ve seçili servisler şifreli DoH + DPI atlatma ile güvenle çalışıyor. Durdurmak için küreye tıklayın.";

                OrbAuraColor.Color = Color.FromRgb(16, 185, 129);
                OrbRingColor1.Color = Color.FromRgb(52, 211, 153);
                OrbRingColor2.Color = Color.FromRgb(34, 211, 238);
                OrbSphereC1.Color = Color.FromRgb(52, 211, 153);
                OrbSphereC2.Color = Color.FromRgb(5, 150, 105);
                OrbSphereC3.Color = Color.FromRgb(6, 78, 59);
                OrbShadow.Color = Color.FromRgb(16, 185, 129);

                if (!_animRunning)
                {
                    _orbSpin.Begin(this, true);
                    _orbPulse.Begin(this, true);
                    _animRunning = true;
                }
            }
            else
            {
                StatusPill.Background = new SolidColorBrush(Color.FromArgb(42, 244, 63, 94));
                StatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 244, 63, 94));
                StatusPillText.Text = "DURDURULDU";
                StatusPillText.Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175));
                SidebarDot.Fill = new SolidColorBrush(Color.FromRgb(244, 63, 94));
                SidebarStateText.Text = "Bağlı Değil";
                HeroHeadline.Text = "Koruma Kapalı";
                HeroSubline.Text = "Başlatmak için soldaki 3B küreye tıklayın veya ilk kurulum için Kur / Onar butonunu kullanın.";

                OrbAuraColor.Color = Color.FromRgb(99, 102, 241);
                OrbRingColor1.Color = Color.FromRgb(129, 140, 248);
                OrbRingColor2.Color = Color.FromRgb(99, 102, 241);
                OrbSphereC1.Color = Color.FromRgb(129, 140, 248);
                OrbSphereC2.Color = Color.FromRgb(67, 56, 202);
                OrbSphereC3.Color = Color.FromRgb(30, 27, 75);
                OrbShadow.Color = Color.FromRgb(79, 70, 229);

                if (_animRunning)
                {
                    _orbSpin.Stop(this);
                    _orbPulse.Stop(this);
                    _animRunning = false;
                }
            }
        }

        private static bool IsAdmin()
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private async Task RunManagerAsync(string args, bool needsAdmin)
        {
            await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{_managerScript}\" {args}",
                        UseShellExecute = needsAdmin && !IsAdmin(),
                        CreateNoWindow = !(needsAdmin && !IsAdmin()),
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    if (needsAdmin && !IsAdmin()) psi.Verb = "runas";
                    using var p = Process.Start(psi);
                    p?.WaitForExit(30000);
                }
                catch { }
            });
            await PollStatusAsync();
        }

        private async Task StopProxyAsync()
        {
            ActionToast.Text = "Proxy güvenle durduruluyor...";
            try
            {
                await _http.PostAsync($"http://127.0.0.1:{_apiPort}/shutdown", null);
            }
            catch
            {
                await RunManagerAsync("-Action stop", false);
            }
            await Task.Delay(700);
            await PollStatusAsync();
            ActionToast.Text = "Proxy durduruldu.";
        }

        private async Task RetuneAsync()
        {
            if (!_isRunning)
            {
                ActionToast.Text = "Önce korumayı başlatın.";
                return;
            }
            ActionToast.Text = "15 yöntem paralel taranıyor (~2-4 sn)...";
            try { await _http.PostAsync($"http://127.0.0.1:{_apiPort}/retune", null); } catch { }
            await Task.Delay(3200);
            await PollStatusAsync();
            ActionToast.Text = $"En uygun yöntem seçildi: {KpiStrategy.Text}";
        }

        // ==================== UI Events ====================

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                Hide();
                _tray.ShowBalloonTip(1400, "AtlasDPI", "AtlasDPI arka planda sistem tepsisinde çalışmaya devam ediyor.", WinForms.ToolTipIcon.Info);
            }
            else
            {
                _pollTimer.Stop();
                _tray.Visible = false;
                _tray.Dispose();
            }
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        private void ExitApp()
        {
            _allowExit = true;
            Close();
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageHome == null) return;
            PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageDomains.Visibility = NavDomains.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageBench.Visibility = NavBench.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageLogs.Visibility = NavLogs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            PageTitle.Text =
                NavHome.IsChecked == true ? "Ana Panel" :
                NavDomains.IsChecked == true ? "Özel Siteler" :
                NavBench.IsChecked == true ? "Hat Testi" :
                NavLogs.IsChecked == true ? "Canlı Kayıtlar" : "Ayarlar";

            if (NavLogs.IsChecked == true) _ = PollLogsAsync();
        }

        private async void PowerOrb_Click(object sender, MouseButtonEventArgs e)
        {
            if (_isRunning)
            {
                await StopProxyAsync();
            }
            else
            {
                ActionToast.Text = "Proxy başlatılıyor...";
                await RunManagerAsync("-Action start", false);
                await Task.Delay(1200);
                await PollStatusAsync();
                ActionToast.Text = _isRunning ? "Koruma aktif!" : "İlk kurulum için Kur / Onar butonunu deneyin.";
            }
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            ActionToast.Text = "Kurulum / onarım yapılıyor (yönetici izni istenebilir)...";
            await RunManagerAsync("-Action install", true);
            ActionToast.Text = "Kurulum / onarım tamamlandı.";
        }

        private async void BtnRetune_Click(object sender, RoutedEventArgs e) => await RetuneAsync();

        private void BtnGoBench_Click(object sender, RoutedEventArgs e) => NavBench.IsChecked = true;

        private async void BtnSaveServices_Click(object sender, RoutedEventArgs e)
        {
            var svcs = new List<string>();
            if (ToggleDiscord.IsChecked == true) svcs.Add("Discord");
            if (ToggleRoblox.IsChecked == true) svcs.Add("Roblox");
            if (ToggleWattpad.IsChecked == true) svcs.Add("Wattpad");
            if (ToggleArchive.IsChecked == true) svcs.Add("Archive");
            string arg = string.Join(",", svcs);
            ActionToast.Text = "Servis seçimi uygulanıyor...";
            await RunManagerAsync($"-Action set-services -Services \"{arg}\"", true);
            ActionToast.Text = svcs.Count > 0 ? $"Uygulandı: {arg}" : "Hiçbir servis seçilmedi.";
        }

        private static Brush StatusToBrush(string st)
        {
            if (st == "GEÇTİ") return new SolidColorBrush(Color.FromRgb(52, 211, 153));
            if (st == "ULAŞILAMADI") return new SolidColorBrush(Color.FromRgb(251, 191, 36));
            return new SolidColorBrush(Color.FromRgb(251, 113, 133));
        }

        private async void ToggleAutoStart_Click(object sender, RoutedEventArgs e)
        {
            bool en = ToggleAutoStart.IsChecked == true;
            LblMaintStatus.Text = en ? "Windows başlangıcında otomatik başlatma açılıyor..." : "Windows başlangıcında otomatik başlatma kapatılıyor...";
            await RunManagerAsync($"-Action set-autostart -Enabled {(en ? "true" : "false")}", true);
            LblMaintStatus.Text = en
                ? "Windows başlangıcında otomatik başlatma açıldı."
                : "Windows başlangıcında otomatik başlatma kapatıldı.";
        }

        private async void BtnFlushDns_Click(object sender, RoutedEventArgs e)
        {
            LblMaintStatus.Text = "DNS önbelleği temizleniyor...";
            bool ok = false;
            try
            {
                var r = await _http.PostAsync($"http://127.0.0.1:{_apiPort}/flush-dns", null);
                ok = r.IsSuccessStatusCode;
            }
            catch { }
            await Task.Run(() =>
            {
                try
                {
                    using var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = "ipconfig.exe",
                        Arguments = "/flushdns",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    p?.WaitForExit(5000);
                }
                catch { }
            });
            LblMaintStatus.Text = ok
                ? "DNS önbelleği (AtlasDPI + Windows) temizlendi."
                : "Windows DNS önbelleği temizlendi (proxy kapalı).";
            await PollStatusAsync();
        }

        private async void BtnCheckConflicts_Click(object sender, RoutedEventArgs e)
        {
            LblMaintStatus.Text = "Port 443 ve çakışan araçlar kontrol ediliyor...";
            string output = await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{_managerScript}\" -Action conflicts",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    };
                    using var p = Process.Start(psi);
                    if (p == null) return "Kontrol başlatılamadı.";
                    string text = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    return text.Trim();
                }
                catch (Exception ex) { return "Hata: " + ex.Message; }
            });
            LblMaintStatus.Text = output.Replace(Environment.NewLine, " · ");
        }

        private async void BtnAddDomain_Click(object sender, RoutedEventArgs e) => await AddDomainAsync();

        private async void TxtNewDomain_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await AddDomainAsync();
        }

        private async Task AddDomainAsync()
        {
            string d = TxtNewDomain.Text.Trim();
            if (string.IsNullOrWhiteSpace(d)) return;
            TxtNewDomain.Text = "";
            await RunManagerAsync($"-Action add-domain -Domain \"{d}\"", true);
            LoadConfigIntoUi();
        }

        private async void BtnRemoveDomain_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string dom)
            {
                await RunManagerAsync($"-Action remove-domain -Domain \"{dom}\"", true);
                LoadConfigIntoUi();
            }
        }

        private async void BtnSaveMode_Click(object sender, RoutedEventArgs e)
        {
            if (CmbMode.SelectedItem is string mode)
            {
                await RunManagerAsync($"-Action set-mode -Mode \"{mode}\"", false);
                LblModeDesc.Text = $"Kaydedildi: {mode}";
            }
        }

        private async void BtnUninstall_Click(object sender, RoutedEventArgs e)
        {
            var res = MessageBox.Show(
                "AtlasDPI zamanlanmış görevi, hosts bloğu ve NRPT kuralları tamamen kaldırılacak. Emin misiniz?",
                "Kaldırma Onayı", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res == MessageBoxResult.Yes)
            {
                await RunManagerAsync("-Action uninstall", true);
                ActionToast.Text = "AtlasDPI sistemden kaldırıldı.";
            }
        }

        private async void BtnRunBench_Click(object sender, RoutedEventArgs e)
        {
            if (_benchBusy) return;
            _benchBusy = true;
            BtnRunBench.IsEnabled = false;
            _benchRows.Clear();
            LblBenchStatus.Text = "15 yöntem paralel test ediliyor...";

            await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{_proxyScript}\" -ConfigPath \"{_configPath}\" -Diagnose -ReportPath \"{_reportPath}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    };
                    using var p = Process.Start(psi);
                    if (p == null) return;
                    while (!p.StandardOutput.EndOfStream)
                    {
                        string? line = p.StandardOutput.ReadLine();
                        if (string.IsNullOrEmpty(line)) continue;
                        if (line.StartsWith("ISP|"))
                        {
                            string isp = line.Substring(4);
                            Dispatcher.Invoke(() => LblBenchStatus.Text = "Hat: " + isp);
                        }
                        else if (line.StartsWith("RESULT|"))
                        {
                            string[] parts = line.Split('|');
                            if (parts.Length >= 5)
                            {
                                string st = parts[4] == "OK" ? "GEÇTİ" : (parts[4] == "NOCONNECT" ? "ULAŞILAMADI" : "ENGELLİ");
                                string ms = int.TryParse(parts[3], out int m) && m >= 0 ? $"{m} ms" : "—";
                                Dispatcher.Invoke(() => _benchRows.Add(new BenchRow
                                {
                                    Host = parts[1],
                                    Strategy = parts[2],
                                    StatusText = st,
                                    LatencyText = ms,
                                    StatusBrush = StatusToBrush(st)
                                }));
                            }
                        }
                    }
                    p.WaitForExit();
                }
                catch { }
            });

            try { await _http.PostAsync($"http://127.0.0.1:{_apiPort}/reload", null); } catch { }
            BtnRunBench.IsEnabled = true;
            _benchBusy = false;
            await PollStatusAsync();
        }

        private void BtnOpenReport_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_reportPath)) Process.Start("notepad.exe", _reportPath);
        }

        private void BtnCopyLogs_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtLogs.Text)) Clipboard.SetText(TxtLogs.Text);
        }

        private void BtnClearLogs_Click(object sender, RoutedEventArgs e) => TxtLogs.Text = "";

        private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_logPath)) Process.Start("notepad.exe", _logPath);
        }

        private async Task HandleScreenshotArgIfPresentAsync()
        {
            string[] args = Environment.GetCommandLineArgs();
            int idx = Array.IndexOf(args, "--screenshot");
            if (idx < 0 || idx + 1 >= args.Length) return;

            string outDir = args[idx + 1];
            Directory.CreateDirectory(outDir);
            _pollTimer.Stop();

            await Task.Delay(350);
            SaveWindowPng(Path.Combine(outDir, "screenshot-home.png"));

            // Populate bench rows from last report if available, otherwise representative Superonline results
            if (_benchRows.Count == 0)
            {
                if (File.Exists(_reportPath))
                {
                    foreach (string line in File.ReadAllLines(_reportPath))
                    {
                        if (!line.StartsWith("RESULT|")) continue;
                        string[] parts = line.Split('|');
                        if (parts.Length >= 5)
                        {
                            string st = parts[4] == "OK" ? "GEÇTİ" : (parts[4] == "NOCONNECT" ? "ULAŞILAMADI" : "ENGELLİ");
                            string ms = int.TryParse(parts[3], out int m) && m >= 0 ? $"{m} ms" : "—";
                            _benchRows.Add(new BenchRow { Host = parts[1], Strategy = parts[2], StatusText = st, LatencyText = ms, StatusBrush = StatusToBrush(st) });
                        }
                    }
                    LblBenchStatus.Text = "Hat: AS34984 Superonline İletişim Hizmetleri A.Ş.";
                }
                else
                {
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "oob2", StatusText = "GEÇTİ", LatencyText = "185 ms", StatusBrush = StatusToBrush("GEÇTİ") });
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "oob", StatusText = "GEÇTİ", LatencyText = "189 ms", StatusBrush = StatusToBrush("GEÇTİ") });
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "oob_tlsrec", StatusText = "GEÇTİ", LatencyText = "165 ms", StatusBrush = StatusToBrush("GEÇTİ") });
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "disorder", StatusText = "ENGELLİ", LatencyText = "—", StatusBrush = StatusToBrush("ENGELLİ") });
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "fake3", StatusText = "GEÇTİ", LatencyText = "502 ms", StatusBrush = StatusToBrush("GEÇTİ") });
                    _benchRows.Add(new BenchRow { Host = "discord.com", Strategy = "multi", StatusText = "GEÇTİ", LatencyText = "184 ms", StatusBrush = StatusToBrush("GEÇTİ") });
                }
            }

            NavBench.IsChecked = true;
            UpdateLayout();
            await Task.Delay(300);
            SaveWindowPng(Path.Combine(outDir, "screenshot-bench.png"));

            NavSettings.IsChecked = true;
            LblNetDetails.Text = "Ağ Kimliği: gw-192.168.1.1-XXXX  |  HTTPS: 127.0.0.1:443  |  HTTP: 127.0.0.1:80  |  DNS: 127.53.53.53:53";
            UpdateLayout();
            await Task.Delay(300);
            SaveWindowPng(Path.Combine(outDir, "screenshot-settings.png"));

            _allowExit = true;
            Close();
        }

        private void SaveWindowPng(string path)
        {
            int w = Math.Max(1, (int)Math.Ceiling(ActualWidth));
            int h = Math.Max(1, (int)Math.Ceiling(ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(this);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = new FileStream(path, FileMode.Create);
            enc.Save(fs);
        }
    }
}
