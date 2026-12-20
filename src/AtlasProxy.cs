// AtlasDPI - Async Local DPI/SNI Bypass Engine (C# 5.0 / .NET Framework 4.x)
// Zero drivers, zero external executables, zero TLS decryption.
// Compiled in-memory by Windows PowerShell 5.1 via Add-Type.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AtlasDPI
{
    public class ProxyConfig
    {
        public string Version;
        public string Mode;
        public int HttpsPort;
        public int HttpPort;
        public bool EnableHttpRedirect;
        public string DnsIp;
        public int DnsPort;
        public int ApiPort;
        public bool DiscordEnabled;
        public bool RobloxEnabled;
        public bool WattpadEnabled;
        public bool ArchiveEnabled;
        public List<string> CustomDomains;
        public int LogMaxBytes;

        public ProxyConfig()
        {
            Version = "2.1.0";
            Mode = "auto";
            HttpsPort = 443;
            HttpPort = 80;
            EnableHttpRedirect = true;
            DnsIp = "127.53.53.53";
            DnsPort = 53;
            ApiPort = 44399;
            DiscordEnabled = true;
            RobloxEnabled = true;
            WattpadEnabled = false;
            ArchiveEnabled = false;
            CustomDomains = new List<string>();
            LogMaxBytes = 1048576;
        }
    }

    internal sealed class BufferPool
    {
        private readonly ConcurrentBag<byte[]> _pool = new ConcurrentBag<byte[]>();
        private readonly int _bufferSize;
        private readonly int _maxBuffers;
        private int _count;

        public BufferPool(int bufferSize, int maxBuffers)
        {
            _bufferSize = bufferSize;
            _maxBuffers = maxBuffers;
        }

        public byte[] Rent()
        {
            byte[] buf;
            if (_pool.TryTake(out buf))
            {
                Interlocked.Decrement(ref _count);
                return buf;
            }
            return new byte[_bufferSize];
        }

        public void Return(byte[] buf)
        {
            if (buf == null || buf.Length != _bufferSize) return;
            if (Interlocked.Increment(ref _count) <= _maxBuffers)
            {
                _pool.Add(buf);
            }
            else
            {
                Interlocked.Decrement(ref _count);
            }
        }
    }

    internal sealed class DnsCacheEntry
    {
        public string[] Ips;
        public DateTime ExpiresUtc;
        public DateTime StaleUntilUtc;
        public int Refreshing;
    }

    internal sealed class DoHProvider
    {
        public string Name;
        public string Ip;
        public string SniHost;
        public string Path;

        public DoHProvider(string name, string ip, string sniHost, string path)
        {
            Name = name;
            Ip = ip;
            SniHost = sniHost;
            Path = path;
        }
    }

    internal enum TryResult
    {
        Ok,
        NoConnect,
        Blocked
    }

    internal sealed class HelloStream : Stream
    {
        private readonly Socket _socket;
        private readonly NetworkStream _inner;
        private readonly string _strategy;
        private bool _sentHello;

        public HelloStream(Socket socket, string strategy)
        {
            _socket = socket;
            _strategy = strategy;
            _inner = new NetworkStream(socket, false);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_sentHello && count > 5 && buffer[offset] == 0x16)
            {
                _sentHello = true;
                int recLen = (buffer[offset + 3] << 8) | buffer[offset + 4];
                if (recLen > 0 && 5 + recLen <= count)
                {
                    byte[] hdr = new byte[5];
                    byte[] body = new byte[recLen];
                    Buffer.BlockCopy(buffer, offset, hdr, 0, 5);
                    Buffer.BlockCopy(buffer, offset + 5, body, 0, recLen);
                    int nameOff;
                    int nameLen;
                    string sni = ProxyEngine.ParseSni(body, out nameOff, out nameLen);
                    if (sni != null)
                    {
                        ProxyEngine.SendHello(_socket, _strategy, hdr, body, nameOff, nameLen);
                        int rem = count - (5 + recLen);
                        if (rem > 0)
                        {
                            ProxyEngine.SendAll(_socket, buffer, offset + 5 + recLen, rem);
                        }
                        return;
                    }
                }
            }
            _inner.Write(buffer, offset, count);
        }

        public override int Read(byte[] buffer, int offset, int count) { return _inner.Read(buffer, offset, count); }
        public override void Flush() { _inner.Flush(); }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _inner.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    public static class ProxyEngine
    {
        public const string EngineVersion = "2.1.0";

        // 15 DPI bypass strategies ordered from fastest/most compatible to strongest fallback
        public static readonly string[] Strategies = new string[]
        {
            "oob2", "oob", "oob_tlsrec", "disorder", "disorder_sni",
            "fake5", "fake3", "fake8", "fake12", "mix",
            "tlsrec", "tlsrec_mid", "recfrag", "multi", "frag"
        };

        private static readonly string[] DiscordSuffixes = new string[]
        {
            "discord.com", "discord.gg", "discord.media", "discord.co", "discord.new",
            "discord.gift", "discord.dev", "discordapp.com", "discordapp.net",
            "discordcdn.com", "discordstatus.com",
            "discord-attachments-uploads-prd.storage.googleapis.com"
        };

        private static readonly string[] RobloxSuffixes = new string[]
        {
            "roblox.com", "rbxcdn.com", "rbx.com", "blox.com", "robloxlabs.com", "rbxinfra.net"
        };

        private static readonly string[] WattpadSuffixes = new string[]
        {
            "wattpad.com", "w.tt", "wattpad.net"
        };

        private static readonly string[] ArchiveSuffixes = new string[]
        {
            "archive.org", "pastebin.com"
        };

        private static readonly DoHProvider[] DoHProviders = new DoHProvider[]
        {
            new DoHProvider("Cloudflare", "1.1.1.1", "cloudflare-dns.com", "/dns-query"),
            new DoHProvider("Google", "8.8.8.8", "dns.google", "/dns-query"),
            new DoHProvider("Quad9", "9.9.9.9", "dns.quad9.net", "/dns-query"),
            new DoHProvider("AdGuard", "94.140.14.14", "dns.adguard-dns.com", "/dns-query")
        };

        private const int ConnectTimeoutMs = 3000;
        private const int ReplyTimeoutMs = 3000;
        private const int MaxLogRingEntries = 200;

        private static readonly BufferPool Pool = new BufferPool(65536, 128);
        private static readonly SemaphoreSlim FakeSlots = new SemaphoreSlim(2, 2);
        private static readonly SemaphoreSlim TuneLock = new SemaphoreSlim(1, 1);

        private static readonly object ConfigLock = new object();
        private static readonly object LogLock = new object();
        private static readonly object StrategyLock = new object();
        private static readonly object DnsFileLock = new object();

        private static readonly Queue<string> LogRing = new Queue<string>(MaxLogRingEntries);
        private static readonly ConcurrentDictionary<string, DateTime> LogThrottle = new ConcurrentDictionary<string, DateTime>();
        private static readonly ConcurrentDictionary<string, DnsCacheEntry> DnsCache = new ConcurrentDictionary<string, DnsCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> NetworkLearned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> HostLearned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly int[] FailStreak = new int[Strategies.Length];

        private static ProxyConfig _config = new ProxyConfig();
        private static HashSet<string> _allowedSuffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static string _configPath;
        private static string _baseDir;
        private static string _dataDir;
        private static string _logPath;
        private static string _strategyPath;
        private static string _dnsCachePath;

        private static volatile int _learnedIndex = 0;
        private static volatile string _networkId = "default";
        private static volatile bool _httpsRunning;
        private static volatile bool _httpRunning;
        private static volatile bool _dnsRunning;
        private static volatile string _lastError = "";
        private static volatile bool _isTuning;
        private static volatile string _activeDohProvider = "Cloudflare";
        private static volatile int _activeDohIdx = 0;

        private static long _activeConnections;
        private static long _totalConnections;
        private static long _failedConnections;
        private static long _dnsQueries;
        private static long _dnsCacheHits;
        private static long _bytesIn;
        private static long _bytesOut;
        private static long _latencySumMs;
        private static long _latencyCount;
        private static int _softFailStreak;
        private static int _dnsTxId = new Random().Next(1, 60000);
        private static DateTime _startedUtc;
        private static long _lastNetEventTicks;

        private static CancellationTokenSource _cts;
        private static TcpListener _httpsListener;
        private static TcpListener _httpListener;
        private static TcpListener _apiListener;
        private static UdpClient _dnsListener;

        // ==================== P/Invoke for TransmitFile (Fake TTL packets) ====================
        [DllImport("mswsock.dll", SetLastError = true)]
        private static extern bool TransmitFile(IntPtr socket, IntPtr file, int bytesToWrite, int bytesPerSend, IntPtr overlapped, IntPtr transmitBuffers, int flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, int nNumberOfBytesToWrite, out int lpNumberOfBytesWritten, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SetFilePointer(IntPtr hFile, int lDistanceToMove, IntPtr lpDistanceToMoveHigh, uint dwMoveMethod);

        // ==================== Public Entry Points ====================

        public static int Run(string configPath)
        {
            InitPathsAndConfig(configPath);
            _startedUtc = DateTime.UtcNow;
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;

            _httpsRunning = false;
            _httpRunning = false;
            _dnsRunning = false;
            _lastError = "";

            LoadDnsCache();
            RefreshNetworkId();
            LoadStrategies();

            ConsoleCancelEventHandler cancelHandler = delegate(object s, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                Log("[i] Kapatma sinyali alindi, servisler durduruluyor...");
                SafeCancel();
            };
            Console.CancelKeyPress += cancelHandler;

            NetworkChange.NetworkAddressChanged += OnNetworkEvent;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityEvent;
            try { SystemEvents.PowerModeChanged += OnPowerModeChanged; } catch { }

            try
            {
                // Start HTTPS Proxy listener (mandatory)
                try
                {
                    _httpsListener = new TcpListener(IPAddress.Loopback, _config.HttpsPort);
                    _httpsListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
                    _httpsListener.Start(256);
                    _httpsRunning = true;
                    Log(string.Format("[+] HTTPS proxy baslatildi: 127.0.0.1:{0} (mod: {1})", _config.HttpsPort, _config.Mode));
                }
                catch (Exception ex)
                {
                    _lastError = "HTTPS port " + _config.HttpsPort + " acilamadi: " + ex.Message;
                    Log("[!] " + _lastError);
                    return 1;
                }

                // Start optional HTTP -> HTTPS redirector
                if (_config.EnableHttpRedirect && _config.HttpPort > 0)
                {
                    try
                    {
                        _httpListener = new TcpListener(IPAddress.Loopback, _config.HttpPort);
                        _httpListener.Start(64);
                        _httpRunning = true;
                        Log(string.Format("[+] HTTP yonlendirici baslatildi: 127.0.0.1:{0} -> https://", _config.HttpPort));
                    }
                    catch (Exception ex)
                    {
                        _httpRunning = false;
                        Log(string.Format("[i] HTTP port {0} acilamadi ({1}). HTTPS proxy calismaya devam ediyor.", _config.HttpPort, ex.Message));
                    }
                }

                // Start Local DNS server (A, AAAA NODATA, HTTPS/SVCB NODATA)
                try
                {
                    IPEndPoint dnsEp = new IPEndPoint(IPAddress.Parse(_config.DnsIp), _config.DnsPort);
                    _dnsListener = new UdpClient(dnsEp);
                    try
                    {
                        // SIO_UDP_CONNRESET = false
                        _dnsListener.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null);
                    }
                    catch { }
                    _dnsRunning = true;
                    Log(string.Format("[+] Yerel DNS baslatildi: {0}:{1} (AAAA/HTTPS engelli)", _config.DnsIp, _config.DnsPort));
                }
                catch (Exception ex)
                {
                    _dnsRunning = false;
                    Log(string.Format("[i] Yerel DNS {0}:{1} acilamadi ({2}). hosts kayitlari kullanilir.", _config.DnsIp, _config.DnsPort, ex.Message));
                }

                // Start Localhost JSON status/control API (no admin/urlacl needed)
                if (_config.ApiPort > 0)
                {
                    try
                    {
                        _apiListener = new TcpListener(IPAddress.Loopback, _config.ApiPort);
                        _apiListener.Start(32);
                        Log(string.Format("[+] Durum/Kontrol API baslatildi: http://127.0.0.1:{0}/status", _config.ApiPort));
                    }
                    catch (Exception ex)
                    {
                        Log(string.Format("[i] API port {0} acilamadi ({1}).", _config.ApiPort, ex.Message));
                    }
                }

                List<Task> loops = new List<Task>();
                loops.Add(Task.Run(delegate { return AcceptHttpsLoopAsync(ct); }));
                if (_httpRunning && _httpListener != null)
                {
                    loops.Add(Task.Run(delegate { return AcceptHttpLoopAsync(ct); }));
                }
                if (_dnsRunning && _dnsListener != null)
                {
                    loops.Add(Task.Run(delegate { return DnsLoopAsync(ct); }));
                }
                if (_apiListener != null)
                {
                    loops.Add(Task.Run(delegate { return AcceptApiLoopAsync(ct); }));
                }

                // Background initial auto-tune if mode == auto
                if (string.Equals(_config.Mode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    Task.Run(delegate { return TuneAsync(false); });
                }
                else
                {
                    int fixedIdx = FindStrategyIndex(_config.Mode);
                    if (fixedIdx >= 0) _learnedIndex = fixedIdx;
                }

                // Block until shutdown signal
                ct.WaitHandle.WaitOne();

                Log("[i] Dinleyiciler kapatiliyor...");
                StopListeners();
                try { Task.WhenAll(loops.ToArray()).Wait(2000); } catch { }
                SaveDnsCache();
                Log("[+] AtlasDPI guvenli sekilde durduruldu.");
                return 0;
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
                NetworkChange.NetworkAddressChanged -= OnNetworkEvent;
                NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityEvent;
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                StopListeners();
                _httpsRunning = false;
                _httpRunning = false;
                _dnsRunning = false;
            }
        }

        public static string[] ResolveForTest(string host)
        {
            return Resolve(host, true);
        }

        public static int Diagnose(string configPath, string reportPath)
        {
            InitPathsAndConfig(configPath);
            LoadDnsCache();
            RefreshNetworkId();

            StringBuilder report = new StringBuilder();
            Action<string> emit = delegate(string line)
            {
                Console.WriteLine(line);
                Console.Out.Flush();
                report.AppendLine(line);
            };

            emit("====================================================");
            emit("  AtlasDPI v" + EngineVersion + " - Baglanti ve Yontem Testi");
            emit("  Tarih: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            emit("  Ag Kimligi: " + _networkId);
            emit("====================================================");
            emit("");

            // 1. ISP Check
            string isp = DetectIsp();
            emit("ISP|" + isp);
            emit("[i] Tahmini Hat/ISP: " + isp);
            emit("");

            // 2. DoH Provider Check
            emit("[i] Sifreli DNS (DoH) saglayicilari test ediliyor...");
            string testDomain = GetPrimaryTestHost();
            foreach (DoHProvider p in DoHProviders)
            {
                Stopwatch sw = Stopwatch.StartNew();
                int ttl;
                string[] ips = QueryDoHProvider(p, testDomain, out ttl);
                sw.Stop();
                if (ips != null && ips.Length > 0)
                {
                    emit(string.Format("DOH|{0}|OK|{1}|{2}", p.Name, sw.ElapsedMilliseconds, ips[0]));
                    emit(string.Format("  [+] {0,-12} {1,4} ms  -> {2}", p.Name, sw.ElapsedMilliseconds, ips[0]));
                }
                else
                {
                    emit(string.Format("DOH|{0}|FAIL|{1}|-", p.Name, sw.ElapsedMilliseconds));
                    emit(string.Format("  [!] {0,-12} {1,4} ms  -> basarisiz", p.Name, sw.ElapsedMilliseconds));
                }
            }
            emit("");

            // 3. Resolve targets
            List<string> targets = new List<string>();
            lock (ConfigLock)
            {
                if (_config.DiscordEnabled) targets.Add("discord.com");
                if (_config.RobloxEnabled) targets.Add("www.roblox.com");
                if (targets.Count == 0 && _config.CustomDomains.Count > 0) targets.Add(_config.CustomDomains[0]);
                if (targets.Count == 0) targets.Add("discord.com");
            }

            foreach (string host in targets)
            {
                string[] ips = Resolve(host, true);
                if (ips == null || ips.Length == 0)
                {
                    emit(string.Format("[!] {0} icin gercek IP bulunamadi (DoH basarisiz).", host));
                    continue;
                }
                string ip = ips[0];
                emit(string.Format("[i] Hedef: {0} ({1}) - {2} yontem paralel deneniyor...", host, ip, Strategies.Length));

                int[] results = ProbeAllParallel(host, ip, Strategies);
                for (int i = 0; i < Strategies.Length; i++)
                {
                    int ms = results[i];
                    string st = ms >= 0 ? "OK" : (ms == -2 ? "NOCONNECT" : "BLOCKED");
                    string label = ms >= 0 ? (ms + " ms") : (ms == -2 ? "sunucuya ulasilamadi" : "gecemedi");
                    emit(string.Format("RESULT|{0}|{1}|{2}|{3}", host, Strategies[i], ms, st));
                    emit(string.Format("  {0} {1,-14} {2}", ms >= 0 ? "[+]" : "[-]", Strategies[i], label));
                }
                int bestMs;
                int bestIdx = PickBestStrategy(results, host, ip, false, out bestMs);
                if (bestIdx >= 0)
                {
                    emit(string.Format("BEST|{0}|{1}|{2}", host, Strategies[bestIdx], bestMs));
                    emit(string.Format("[+] {0} icin en iyi yontem: {1} ({2} ms)", host, Strategies[bestIdx], bestMs));
                    if (host == targets[0])
                    {
                        SaveStrategyForNetwork(_networkId, bestIdx);
                    }
                }
                else
                {
                    emit(string.Format("BEST|{0}|NONE|-1", host));
                    emit(string.Format("[!] {0} icin calisan yontem bulunamadi.", host));
                }
                emit("");
            }

            if (!string.IsNullOrEmpty(reportPath))
            {
                try
                {
                    string rDir = Path.GetDirectoryName(reportPath);
                    if (!string.IsNullOrEmpty(rDir) && !Directory.Exists(rDir)) Directory.CreateDirectory(rDir);
                    File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(true));
                    emit("[+] Rapor kaydedildi: " + reportPath);
                }
                catch (Exception ex)
                {
                    emit("[!] Rapor yazilamadi: " + ex.Message);
                }
            }

            return 0;
        }

        // ==================== Configuration & Allowlist ====================

        private static void InitPathsAndConfig(string configPath)
        {
            _configPath = Path.GetFullPath(configPath);
            _baseDir = Path.GetDirectoryName(_configPath);
            if (string.IsNullOrEmpty(_baseDir)) _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _dataDir = Path.Combine(_baseDir, "data");
            if (!Directory.Exists(_dataDir)) Directory.CreateDirectory(_dataDir);

            _logPath = Path.Combine(_dataDir, "atlasdpi.log");
            _strategyPath = Path.Combine(_dataDir, "strategies.txt");
            _dnsCachePath = Path.Combine(_dataDir, "dns-cache.txt");

            ReloadConfig();
        }

        private static bool ReloadConfig()
        {
            try
            {
                ProxyConfig cfg = new ProxyConfig();
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                    if (dict != null)
                    {
                        cfg.Version = GetStr(dict, "version", cfg.Version);
                        cfg.Mode = GetStr(dict, "mode", cfg.Mode).ToLowerInvariant();
                        cfg.HttpsPort = GetInt(dict, "httpsPort", cfg.HttpsPort);
                        cfg.HttpPort = GetInt(dict, "httpPort", cfg.HttpPort);
                        cfg.EnableHttpRedirect = GetBool(dict, "enableHttpRedirect", cfg.EnableHttpRedirect);
                        cfg.DnsIp = GetStr(dict, "dnsIp", cfg.DnsIp);
                        cfg.DnsPort = GetInt(dict, "dnsPort", cfg.DnsPort);
                        cfg.ApiPort = GetInt(dict, "apiPort", cfg.ApiPort);
                        cfg.LogMaxBytes = GetInt(dict, "logMaxBytes", cfg.LogMaxBytes);

                        if (dict.ContainsKey("services") && dict["services"] is Dictionary<string, object>)
                        {
                            Dictionary<string, object> svc = (Dictionary<string, object>)dict["services"];
                            cfg.DiscordEnabled = GetBool(svc, "Discord", true);
                            cfg.RobloxEnabled = GetBool(svc, "Roblox", true);
                            cfg.WattpadEnabled = GetBool(svc, "Wattpad", false);
                            cfg.ArchiveEnabled = GetBool(svc, "Archive", false);
                        }

                        if (dict.ContainsKey("customDomains") && dict["customDomains"] is System.Collections.ArrayList)
                        {
                            System.Collections.ArrayList arr = (System.Collections.ArrayList)dict["customDomains"];
                            foreach (object item in arr)
                            {
                                string norm = NormalizeDomain(item != null ? item.ToString() : "");
                                if (!string.IsNullOrEmpty(norm) && !cfg.CustomDomains.Contains(norm))
                                {
                                    cfg.CustomDomains.Add(norm);
                                }
                            }
                        }
                    }
                }

                HashSet<string> suffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (cfg.DiscordEnabled)
                {
                    foreach (string s in DiscordSuffixes) suffixes.Add(s);
                }
                if (cfg.RobloxEnabled)
                {
                    foreach (string s in RobloxSuffixes) suffixes.Add(s);
                }
                if (cfg.WattpadEnabled)
                {
                    foreach (string s in WattpadSuffixes) suffixes.Add(s);
                }
                if (cfg.ArchiveEnabled)
                {
                    foreach (string s in ArchiveSuffixes) suffixes.Add(s);
                }
                foreach (string d in cfg.CustomDomains) suffixes.Add(d);

                lock (ConfigLock)
                {
                    _config = cfg;
                    _allowedSuffixes = suffixes;
                }

                if (!string.Equals(cfg.Mode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    int idx = FindStrategyIndex(cfg.Mode);
                    if (idx >= 0) _learnedIndex = idx;
                }

                return true;
            }
            catch (Exception ex)
            {
                Log("[!] Config okunamadi: " + ex.Message);
                return false;
            }
        }

        private static string GetStr(Dictionary<string, object> d, string key, string def)
        {
            if (d.ContainsKey(key) && d[key] != null) return d[key].ToString();
            return def;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            if (d.ContainsKey(key) && d[key] != null)
            {
                int val;
                if (int.TryParse(d[key].ToString(), out val)) return val;
            }
            return def;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            if (d.ContainsKey(key) && d[key] != null)
            {
                bool val;
                if (bool.TryParse(d[key].ToString(), out val)) return val;
            }
            return def;
        }

        private static string NormalizeDomain(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().ToLowerInvariant();
            if (s.StartsWith("https://")) s = s.Substring(8);
            else if (s.StartsWith("http://")) s = s.Substring(7);
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            int colon = s.IndexOf(':');
            if (colon >= 0) s = s.Substring(0, colon);
            while (s.StartsWith(".")) s = s.Substring(1);
            while (s.EndsWith(".")) s = s.Substring(0, s.Length - 1);
            if (s.Length < 3 || s.IndexOf('.') < 0 || s.IndexOf(' ') >= 0) return "";
            return s;
        }

        private static bool IsAllowed(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant().TrimEnd('.');
            HashSet<string> suffixes;
            lock (ConfigLock) { suffixes = _allowedSuffixes; }
            if (suffixes.Contains(h)) return true;
            foreach (string s in suffixes)
            {
                if (h.Length > s.Length && h.EndsWith("." + s, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsVoicePassthrough(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant().TrimEnd('.');
            return h.EndsWith(".discord.media", StringComparison.OrdinalIgnoreCase) && h != "latency.discord.media";
        }

        private static string ServiceOf(string host)
        {
            string h = host.ToLowerInvariant();
            if (h.EndsWith("discord.com") || h.EndsWith("discord.gg") || h.EndsWith("discord.media") ||
                h.EndsWith("discordapp.com") || h.EndsWith("discordapp.net") || h.EndsWith("discordcdn.com") ||
                h.EndsWith("discordstatus.com") || h.EndsWith("discord.co") || h.EndsWith("discord.gift") ||
                h.EndsWith("discord.new") || h.EndsWith("discord.dev"))
            {
                return "Discord";
            }
            if (h.EndsWith("roblox.com") || h.EndsWith("rbxcdn.com") || h.EndsWith("rbx.com") ||
                h.EndsWith("blox.com") || h.EndsWith("robloxlabs.com") || h.EndsWith("rbxinfra.net"))
            {
                return "Roblox";
            }
            if (h.EndsWith("wattpad.com") || h.EndsWith("w.tt") || h.EndsWith("wattpad.net"))
            {
                return "Wattpad";
            }
            if (h.EndsWith("archive.org") || h.EndsWith("pastebin.com"))
            {
                return "Archive";
            }
            return "Ozel";
        }

        private static string GetPrimaryTestHost()
        {
            lock (ConfigLock)
            {
                if (_config.DiscordEnabled) return "discord.com";
                if (_config.RobloxEnabled) return "www.roblox.com";
                if (_config.CustomDomains.Count > 0) return _config.CustomDomains[0];
            }
            return "discord.com";
        }

        // ==================== Async Listeners & Shutdown ====================

        private static void SafeCancel()
        {
            try
            {
                if (_cts != null && !_cts.IsCancellationRequested) _cts.Cancel();
            }
            catch { }
        }

        private static void StopListeners()
        {
            try { if (_httpsListener != null) _httpsListener.Stop(); } catch { }
            try { if (_httpListener != null) _httpListener.Stop(); } catch { }
            try { if (_apiListener != null) _apiListener.Stop(); } catch { }
            try { if (_dnsListener != null) _dnsListener.Close(); } catch { }
        }

        private static async Task AcceptHttpsLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = null;
                bool failed = false;
                try
                {
                    client = await _httpsListener.AcceptTcpClientAsync();
                }
                catch
                {
                    failed = true;
                }
                if (failed)
                {
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(25);
                    continue;
                }
                TcpClient accepted = client;
                Task ignored = Task.Run(delegate { return HandleHttpsClientAsync(accepted, ct); });
            }
        }

        private static async Task HandleHttpsClientAsync(TcpClient client, CancellationToken ct)
        {
            Interlocked.Increment(ref _activeConnections);
            Interlocked.Increment(ref _totalConnections);
            Socket server = null;
            string host = "?";
            try
            {
                client.NoDelay = true;
                NetworkStream cs = client.GetStream();

                // Read 5-byte TLS record header with 10s timeout
                byte[] hdr = new byte[5];
                if (!await ReadExactAsync(cs, hdr, 0, 5, 10000, ct) || hdr[0] != 0x16)
                {
                    return;
                }

                int recLen = (hdr[3] << 8) | hdr[4];
                if (recLen < 40 || recLen > 18432) return;

                byte[] body = new byte[recLen];
                if (!await ReadExactAsync(cs, body, 0, recLen, 10000, ct))
                {
                    return;
                }

                int nameOff;
                int nameLen;
                host = ParseSni(body, out nameOff, out nameLen);
                if (string.IsNullOrEmpty(host)) return;

                if (!IsAllowed(host))
                {
                    LogOnce("deny:" + host, 300, "[i] Izin disi alan adi reddedildi: " + host);
                    return;
                }

                string svc = ServiceOf(host);
                Stopwatch sw = Stopwatch.StartNew();

                string[] ips = Resolve(host, false);
                if (ips == null || ips.Length == 0)
                {
                    Interlocked.Increment(ref _failedConnections);
                    LogOnce("dns:" + host, 30, string.Format("[!] {0}: {1} DNS cozumlenemedi.", svc, host));
                    return;
                }

                List<int> order = BuildStrategyOrder(host);
                byte[] firstReply = null;
                int firstLen = 0;
                int usedIdx = -1;
                int ipIdx = 0;
                int noConnect = 0;
                bool relooked = false;
                bool tuned = false;
                List<int> blocked = new List<int>();

                string currentMode;
                lock (ConfigLock) { currentMode = _config.Mode; }

                for (int k = 0; server == null && !ct.IsCancellationRequested; )
                {
                    if (k >= order.Count)
                    {
                        if (!string.Equals(currentMode, "auto", StringComparison.OrdinalIgnoreCase)) break;
                        if (!tuned)
                        {
                            tuned = true;
                            await TuneAsync(true);
                            int best = _learnedIndex;
                            if (!order.Contains(best)) { order.Add(best); continue; }
                        }
                        int nextIdx = -1;
                        for (int i = 0; i < Strategies.Length; i++)
                        {
                            if (!order.Contains(i)) { nextIdx = i; break; }
                        }
                        if (nextIdx < 0 || sw.ElapsedMilliseconds > 20000) break;
                        order.Add(nextIdx);
                    }

                    if (noConnect >= Math.Min(ips.Length, 3))
                    {
                        if (relooked) break;
                        relooked = true;
                        string[] fresh = Resolve(host, true);
                        if (fresh == null || fresh.Length == 0 || string.Join(",", fresh) == string.Join(",", ips)) break;
                        ips = fresh;
                        ipIdx = 0;
                        noConnect = 0;
                    }

                    string targetIp = ips[ipIdx % ips.Length];
                    int stratIdx = order[k];
                    string stratName = Strategies[stratIdx];

                    TryResult res = TryStrategy(targetIp, stratName, hdr, body, nameOff, nameLen, out server, out firstReply, out firstLen);
                    if (res == TryResult.Ok)
                    {
                        usedIdx = stratIdx;
                        break;
                    }
                    ipIdx++;
                    if (res == TryResult.NoConnect)
                    {
                        noConnect++;
                        continue;
                    }
                    blocked.Add(stratIdx);
                    k++;
                }

                if (server == null)
                {
                    Interlocked.Increment(ref _failedConnections);
                    if (blocked.Count == 0)
                        LogOnce("down:" + host, 30, string.Format("[!] {0}: {1} sunucusuna ulasilamiyor.", svc, host));
                    else
                        LogOnce("blk:" + host, 30, string.Format("[!] {0}: {1} engeli asilamadi ({2} yontem denendi).", svc, host, blocked.Count));
                    return;
                }

                if (string.Equals(currentMode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    bool switchGlobal = false;
                    lock (StrategyLock)
                    {
                        HostLearned[host] = usedIdx;
                        FailStreak[usedIdx] = 0;
                        foreach (int b in blocked) FailStreak[b]++;
                        if (blocked.Contains(_learnedIndex) && FailStreak[_learnedIndex] >= 2)
                        {
                            switchGlobal = true;
                        }
                    }
                    if (switchGlobal) SaveStrategyForNetwork(_networkId, usedIdx);
                }

                long hsMs = sw.ElapsedMilliseconds;
                Interlocked.Add(ref _latencySumMs, hsMs);
                Interlocked.Increment(ref _latencyCount);
                Log(string.Format("[+] {0}: {1} baglandi | {2} | {3} ms", svc, host, Strategies[usedIdx], hsMs));

                server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

                using (NetworkStream ss = new NetworkStream(server, false))
                {
                    await cs.WriteAsync(firstReply, 0, firstLen, ct);
                    Interlocked.Add(ref _bytesOut, firstLen);

                    // TLS 1.3 HelloRetryRequest handling (e.g. Electron/BoringSSL + Cloudflare PQ key share):
                    // Re-apply DPI bypass on ClientHello #2 so ISP DPI cannot inspect its plaintext SNI.
                    if (IsHelloRetryRequest(firstReply, firstLen))
                    {
                        for (int rec = 0; rec < 2 && !ct.IsCancellationRequested; rec++)
                        {
                            byte[] hdr2 = new byte[5];
                            if (!await ReadExactAsync(cs, hdr2, 0, 5, 5000, ct)) break;
                            int len2 = (hdr2[3] << 8) | hdr2[4];
                            if (len2 <= 0 || len2 > 18432) break;
                            byte[] body2 = new byte[len2];
                            if (!await ReadExactAsync(cs, body2, 0, len2, 5000, ct)) break;
                            Interlocked.Add(ref _bytesIn, 5 + len2);

                            if (hdr2[0] == 0x14)
                            {
                                // ChangeCipherSpec - forward directly and continue to ClientHello #2
                                byte[] ccs = JoinBytes(hdr2, body2);
                                SendAll(server, ccs, 0, ccs.Length);
                                continue;
                            }
                            if (hdr2[0] == 0x16 && body2.Length > 40 && body2[0] == 0x01)
                            {
                                int nameOff2;
                                int nameLen2;
                                string sni2 = ParseSni(body2, out nameOff2, out nameLen2);
                                if (!string.IsNullOrEmpty(sni2))
                                {
                                    SendHello(server, Strategies[usedIdx], hdr2, body2, nameOff2, nameLen2);
                                    LogOnce("hrr:" + host, 60, string.Format("[i] {0}: {1} TLS 1.3 HRR ikinci ClientHello korundu ({2}).", svc, host, Strategies[usedIdx]));
                                }
                                else
                                {
                                    byte[] raw2 = JoinBytes(hdr2, body2);
                                    SendAll(server, raw2, 0, raw2.Length);
                                }
                                break;
                            }
                            byte[] other = JoinBytes(hdr2, body2);
                            SendAll(server, other, 0, other.Length);
                            break;
                        }
                    }

                    long[] downCounter = new long[1];
                    DateTime pumpStart = DateTime.UtcNow;
                    Task up = PumpAsync(cs, ss, server, client.Client, true, null, ct);
                    Task down = PumpAsync(ss, cs, client.Client, server, false, downCounter, ct);
                    await Task.WhenAll(up, down);

                    // Post-handshake self-healing watchdog: detect early silent RST/drops right after ClientHello
                    long totalDown = firstLen + Interlocked.Read(ref downCounter[0]);
                    double lifeMs = (DateTime.UtcNow - pumpStart).TotalMilliseconds;
                    if (totalDown > 300)
                    {
                        Interlocked.Exchange(ref _softFailStreak, 0);
                    }
                    else if (string.Equals(currentMode, "auto", StringComparison.OrdinalIgnoreCase) && totalDown <= 150 && lifeMs < 2000)
                    {
                        int streak = Interlocked.Increment(ref _softFailStreak);
                        if (streak >= 4)
                        {
                            Interlocked.Exchange(ref _softFailStreak, 0);
                            Log(string.Format("[!] Ardisik {0} erken baglanti dususu algilandi ({1}). Otomatik yeniden ayar baslatiliyor...", streak, host));
                            Task ignoredTune = Task.Run(delegate { return TuneAsync(true); });
                        }
                    }
                }
            }
            catch { }
            finally
            {
                Interlocked.Decrement(ref _activeConnections);
                try { client.Close(); } catch { }
                try { if (server != null) server.Close(); } catch { }
            }
        }

        private static async Task PumpAsync(NetworkStream from, NetworkStream to, Socket toSock, Socket fromSock, bool isUpload, long[] localCounter, CancellationToken ct)
        {
            byte[] buf = Pool.Rent();
            bool clean = false;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int n = await from.ReadAsync(buf, 0, buf.Length, ct);
                    if (n <= 0)
                    {
                        clean = true;
                        break;
                    }
                    await to.WriteAsync(buf, 0, n, ct);
                    if (isUpload) Interlocked.Add(ref _bytesIn, n);
                    else Interlocked.Add(ref _bytesOut, n);
                    if (localCounter != null) Interlocked.Add(ref localCounter[0], n);
                }
            }
            catch { }
            finally
            {
                Pool.Return(buf);
                if (clean)
                {
                    try { toSock.Shutdown(SocketShutdown.Send); } catch { }
                }
                else
                {
                    try { toSock.Close(); } catch { }
                    try { fromSock.Close(); } catch { }
                }
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream s, byte[] buf, int offset, int count, int timeoutMs, CancellationToken ct)
        {
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linked.CancelAfter(timeoutMs);
                int read = 0;
                while (read < count)
                {
                    int n;
                    try
                    {
                        n = await s.ReadAsync(buf, offset + read, count - read, linked.Token);
                    }
                    catch
                    {
                        return false;
                    }
                    if (n <= 0) return false;
                    read += n;
                }
                return true;
            }
        }

        // ==================== Async HTTP -> HTTPS Redirector ====================

        private static async Task AcceptHttpLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = null;
                bool failed = false;
                try
                {
                    client = await _httpListener.AcceptTcpClientAsync();
                }
                catch
                {
                    failed = true;
                }
                if (failed)
                {
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(25);
                    continue;
                }
                TcpClient accepted = client;
                Task ignored = Task.Run(delegate { return HandleHttpRedirectAsync(accepted, ct); });
            }
        }

        private static async Task HandleHttpRedirectAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    linked.CancelAfter(5000);
                    byte[] buf = new byte[8192];
                    int total = 0;
                    string req = "";
                    while (total < buf.Length)
                    {
                        int n = await ns.ReadAsync(buf, total, buf.Length - total, linked.Token);
                        if (n <= 0) return;
                        total += n;
                        req = Encoding.ASCII.GetString(buf, 0, total);
                        if (req.Contains("\r\n\r\n") || req.Contains("\n\n")) break;
                    }

                    string[] lines = req.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] parts = lines[0].Split(' ');
                    string path = parts.Length >= 2 ? parts[1] : "/";
                    if (!path.StartsWith("/")) path = "/";

                    string host = "";
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                        {
                            host = lines[i].Substring(5).Trim();
                            int colon = host.IndexOf(':');
                            if (colon >= 0) host = host.Substring(0, colon);
                            break;
                        }
                    }

                    byte[] resp;
                    if (!string.IsNullOrEmpty(host) && IsAllowed(host))
                    {
                        string headers = string.Format(
                            "HTTP/1.1 301 Moved Permanently\r\nLocation: https://{0}{1}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                            host, path);
                        resp = Encoding.ASCII.GetBytes(headers);
                    }
                    else
                    {
                        resp = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    }
                    await ns.WriteAsync(resp, 0, resp.Length, linked.Token);
                }
            }
            catch { }
        }

        // ==================== Local DNS Server (A + AAAA/HTTPS/SVCB NODATA) ====================

        private static async Task DnsLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult req = default(UdpReceiveResult);
                bool failed = false;
                try
                {
                    req = await _dnsListener.ReceiveAsync();
                }
                catch
                {
                    failed = true;
                }
                if (failed)
                {
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(25);
                    continue;
                }

                UdpReceiveResult captured = req;
                Task ignored = Task.Run(delegate
                {
                    try
                    {
                        byte[] answer = AnswerDnsQuery(captured.Buffer, captured.Buffer.Length);
                        if (answer != null && _dnsListener != null)
                        {
                            _dnsListener.Send(answer, answer.Length, captured.RemoteEndPoint);
                        }
                    }
                    catch { }
                });
            }
        }

        private static byte[] AnswerDnsQuery(byte[] q, int n)
        {
            if (n < 17 || (q[2] & 0x80) != 0) return null;
            StringBuilder sb = new StringBuilder();
            int p = 12;
            while (p < n && q[p] != 0)
            {
                int l = q[p];
                if (l > 63 || p + 1 + l >= n) return null;
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(q, p + 1, l));
                p += 1 + l;
            }
            int qEnd = p + 5;
            if (qEnd > n) return null;

            int qType = (q[p + 1] << 8) | q[p + 2];
            string host = sb.ToString().ToLowerInvariant();
            Interlocked.Increment(ref _dnsQueries);

            byte rcode = 0;
            string[] ips = new string[0];

            if (!IsAllowed(host))
            {
                // REFUSED for non-allowlisted domains
                rcode = 5;
            }
            else if (qType == 1)
            {
                // A record
                if (IsVoicePassthrough(host))
                {
                    string[] resolved = Resolve(host, false);
                    if (resolved == null) { rcode = 2; ips = new string[0]; }
                    else if (resolved.Length == 0) { rcode = 3; ips = new string[0]; }
                    else { ips = resolved; }
                }
                else
                {
                    ips = new string[] { "127.0.0.1" };
                }
            }
            else if (qType == 28 || qType == 64 || qType == 65)
            {
                // AAAA (IPv6), SVCB, HTTPS (QUIC/HTTP3) -> NOERROR with 0 answers (NODATA)
                rcode = 0;
                ips = new string[0];
            }
            else
            {
                rcode = 0;
                ips = new string[0];
            }

            List<byte> ans = new List<byte>(qEnd + 16 * ips.Length);
            for (int i = 0; i < qEnd; i++) ans.Add(q[i]);
            ans[2] = (byte)(0x80 | (q[2] & 0x01));
            ans[3] = (byte)(0x80 | rcode);
            ans[4] = 0; ans[5] = 1;
            ans[6] = 0; ans[7] = (byte)ips.Length;
            ans[8] = 0; ans[9] = 0;
            ans[10] = 0; ans[11] = 0;

            foreach (string ip in ips)
            {
                IPAddress parsed;
                if (!IPAddress.TryParse(ip, out parsed)) continue;
                byte[] addrBytes = parsed.GetAddressBytes();
                if (addrBytes.Length != 4) continue;
                ans.AddRange(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4 });
                ans.AddRange(addrBytes);
            }
            return ans.ToArray();
        }

        // ==================== Localhost JSON API (TcpListener) ====================

        private static async Task AcceptApiLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = null;
                bool failed = false;
                try
                {
                    client = await _apiListener.AcceptTcpClientAsync();
                }
                catch
                {
                    failed = true;
                }
                if (failed)
                {
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(25);
                    continue;
                }
                TcpClient accepted = client;
                Task ignored = Task.Run(delegate { return HandleApiClientAsync(accepted, ct); });
            }
        }

        private static async Task HandleApiClientAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    linked.CancelAfter(4000);
                    byte[] buf = new byte[4096];
                    int n = await ns.ReadAsync(buf, 0, buf.Length, linked.Token);
                    if (n <= 0) return;
                    string req = Encoding.ASCII.GetString(buf, 0, n);
                    string firstLine = req.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None)[0];
                    string[] parts = firstLine.Split(' ');
                    if (parts.Length < 2) return;

                    string method = parts[0].ToUpperInvariant();
                    string path = parts[1];
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);

                    string statusCode = "200 OK";
                    string jsonBody = "{}";
                    bool shouldShutdown = false;

                    if (method == "GET" && path == "/status")
                    {
                        jsonBody = BuildStatusJson();
                    }
                    else if (method == "GET" && path == "/logs")
                    {
                        jsonBody = BuildLogsJson();
                    }
                    else if (method == "POST" && path == "/retune")
                    {
                        Task ignored = Task.Run(delegate { return TuneAsync(true); });
                        jsonBody = "{\"ok\":true,\"message\":\"Paralel yontem taramasi baslatildi.\"}";
                    }
                    else if (method == "POST" && path == "/reload")
                    {
                        bool ok = ReloadConfig();
                        int cdCount;
                        string mode;
                        lock (ConfigLock)
                        {
                            cdCount = _config.CustomDomains.Count;
                            mode = _config.Mode;
                        }
                        if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
                        {
                            LoadStrategies();
                        }
                        Log(string.Format("[i] Config canli yenilendi (mod: {0}, aktif yontem: {1}, ozel alan adi: {2})", mode, Strategies[_learnedIndex], cdCount));
                        jsonBody = new JavaScriptSerializer().Serialize(new Dictionary<string, object>
                        {
                            { "ok", ok },
                            { "mode", mode },
                            { "activeStrategy", Strategies[_learnedIndex] },
                            { "customDomainsCount", cdCount }
                        });
                    }
                    else if (method == "POST" && path == "/flush-dns")
                    {
                        DnsCache.Clear();
                        try
                        {
                            lock (DnsFileLock)
                            {
                                if (!string.IsNullOrEmpty(_dnsCachePath) && File.Exists(_dnsCachePath))
                                {
                                    File.Delete(_dnsCachePath);
                                }
                            }
                        }
                        catch { }
                        Log("[i] DNS onbellegi temizlendi.");
                        jsonBody = "{\"ok\":true,\"message\":\"DNS onbellegi temizlendi.\"}";
                    }
                    else if (method == "POST" && path == "/shutdown")
                    {
                        jsonBody = "{\"ok\":true,\"message\":\"Kapatiliyor.\"}";
                        shouldShutdown = true;
                    }
                    else
                    {
                        statusCode = "404 Not Found";
                        jsonBody = "{\"error\":\"not_found\"}";
                    }

                    byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                    string header = string.Format(
                        "HTTP/1.1 {0}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {1}\r\nConnection: close\r\n\r\n",
                        statusCode, bodyBytes.Length);
                    byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                    await ns.WriteAsync(headerBytes, 0, headerBytes.Length, linked.Token);
                    await ns.WriteAsync(bodyBytes, 0, bodyBytes.Length, linked.Token);
                    await ns.FlushAsync(linked.Token);

                    if (shouldShutdown)
                    {
                        Task ignored = Task.Run(delegate
                        {
                            Thread.Sleep(150);
                            SafeCancel();
                        });
                    }
                }
            }
            catch { }
        }

        private static string BuildStatusJson()
        {
            ProxyConfig cfg;
            lock (ConfigLock) { cfg = _config; }
            List<string> enabledServices = new List<string>();
            if (cfg.DiscordEnabled) enabledServices.Add("Discord");
            if (cfg.RobloxEnabled) enabledServices.Add("Roblox");
            if (cfg.WattpadEnabled) enabledServices.Add("Wattpad");
            if (cfg.ArchiveEnabled) enabledServices.Add("Archive");

            long lCount = Interlocked.Read(ref _latencyCount);
            long lSum = Interlocked.Read(ref _latencySumMs);
            int avgLatency = lCount > 0 ? (int)(lSum / lCount) : 0;

            int uptime = (int)(DateTime.UtcNow - _startedUtc).TotalSeconds;
            if (uptime < 0) uptime = 0;

            Dictionary<string, object> data = new Dictionary<string, object>();
            data["running"] = _httpsRunning;
            data["version"] = EngineVersion;
            data["mode"] = cfg.Mode;
            data["activeStrategy"] = Strategies[_learnedIndex];
            data["activeDohProvider"] = _activeDohProvider;
            data["avgLatencyMs"] = avgLatency;
            data["isTuning"] = _isTuning;
            data["networkId"] = _networkId;
            data["uptimeSeconds"] = uptime;
            data["httpsRunning"] = _httpsRunning;
            data["httpRunning"] = _httpRunning;
            data["dnsRunning"] = _dnsRunning;
            data["httpsPort"] = cfg.HttpsPort;
            data["httpPort"] = cfg.HttpPort;
            data["dnsIp"] = cfg.DnsIp;
            data["dnsPort"] = cfg.DnsPort;
            data["apiPort"] = cfg.ApiPort;
            data["activeConnections"] = Interlocked.Read(ref _activeConnections);
            data["totalConnections"] = Interlocked.Read(ref _totalConnections);
            data["failedConnections"] = Interlocked.Read(ref _failedConnections);
            data["dnsQueries"] = Interlocked.Read(ref _dnsQueries);
            data["dnsCacheHits"] = Interlocked.Read(ref _dnsCacheHits);
            data["bytesIn"] = Interlocked.Read(ref _bytesIn);
            data["bytesOut"] = Interlocked.Read(ref _bytesOut);
            data["enabledServices"] = enabledServices;
            data["customDomains"] = cfg.CustomDomains;
            data["lastError"] = _lastError ?? "";

            return new JavaScriptSerializer().Serialize(data);
        }

        private static string BuildLogsJson()
        {
            string[] lines;
            lock (LogLock) { lines = LogRing.ToArray(); }
            Dictionary<string, object> data = new Dictionary<string, object>();
            data["lines"] = lines;
            return new JavaScriptSerializer().Serialize(data);
        }

        // ==================== Direct-IP DoH Resolver & SWR Cache ====================

        private static string[] Resolve(string host, bool forceFresh)
        {
            string key = host.ToLowerInvariant();
            DateTime now = DateTime.UtcNow;

            if (!forceFresh)
            {
                DnsCacheEntry entry;
                if (DnsCache.TryGetValue(key, out entry) && entry.Ips != null && entry.Ips.Length > 0)
                {
                    if (now < entry.ExpiresUtc)
                    {
                        Interlocked.Increment(ref _dnsCacheHits);
                        return entry.Ips;
                    }
                    if (now < entry.StaleUntilUtc)
                    {
                        // Stale-while-revalidate: serve cached IP immediately, refresh asynchronously
                        Interlocked.Increment(ref _dnsCacheHits);
                        if (Interlocked.CompareExchange(ref entry.Refreshing, 1, 0) == 0)
                        {
                            Task.Run(delegate
                            {
                                try
                                {
                                    int ttl;
                                    string[] fresh = QueryAllDoH(key, out ttl);
                                    if (fresh != null && fresh.Length > 0) UpdateDnsCache(key, fresh, ttl);
                                }
                                finally
                                {
                                    entry.Refreshing = 0;
                                }
                            });
                        }
                        return entry.Ips;
                    }
                }
            }

            int freshTtl;
            string[] ips = QueryAllDoH(key, out freshTtl);
            if (ips != null && ips.Length > 0)
            {
                UpdateDnsCache(key, ips, freshTtl);
                return ips;
            }

            // Last-resort stale fallback
            DnsCacheEntry fallback;
            if (DnsCache.TryGetValue(key, out fallback) && fallback.Ips != null && fallback.Ips.Length > 0)
            {
                return fallback.Ips;
            }
            return null;
        }

        private static void UpdateDnsCache(string host, string[] ips, int ttlSeconds)
        {
            if (ttlSeconds < 60) ttlSeconds = 60;
            if (ttlSeconds > 3600) ttlSeconds = 3600;
            DateTime now = DateTime.UtcNow;
            DnsCacheEntry entry = new DnsCacheEntry
            {
                Ips = ips,
                ExpiresUtc = now.AddSeconds(ttlSeconds),
                StaleUntilUtc = now.AddHours(24),
                Refreshing = 0
            };
            DnsCache[host] = entry;
            SaveDnsCache();
        }

        private static string[] QueryAllDoH(string host, out int ttl)
        {
            ttl = 300;
            int start = _activeDohIdx;
            if (start < 0 || start >= DoHProviders.Length) start = 0;
            for (int offset = 0; offset < DoHProviders.Length; offset++)
            {
                int idx = (start + offset) % DoHProviders.Length;
                DoHProvider p = DoHProviders[idx];
                string[] ips = QueryDoHProvider(p, host, out ttl);
                if (ips != null && ips.Length > 0)
                {
                    if (_activeDohIdx != idx)
                    {
                        _activeDohIdx = idx;
                        _activeDohProvider = p.Name;
                        Log("[i] DoH saglayici guncellendi: " + p.Name);
                    }
                    return ips;
                }
            }
            return null;
        }

        private static string[] QueryDoHProvider(DoHProvider provider, string host, out int ttl)
        {
            ttl = 300;
            Socket sock = null;
            try
            {
                byte[] query = BuildDnsQuery(host, 1, Interlocked.Increment(ref _dnsTxId) & 0xFFFF);
                sock = ConnectWithTimeout(provider.Ip, 3000);
                if (sock == null) return null;
                sock.ReceiveTimeout = 3500;
                sock.SendTimeout = 3500;

                using (NetworkStream ns = new NetworkStream(sock, false))
                using (SslStream ssl = new SslStream(ns, false, delegate { return true; }))
                {
                    ssl.AuthenticateAsClient(provider.SniHost, null, SslProtocols.Tls12, false);
                    string reqHeaders = string.Format(
                        "POST {0} HTTP/1.1\r\nHost: {1}\r\nContent-Type: application/dns-message\r\nAccept: application/dns-message\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                        provider.Path, provider.SniHost, query.Length);
                    byte[] hBytes = Encoding.ASCII.GetBytes(reqHeaders);
                    ssl.Write(hBytes, 0, hBytes.Length);
                    ssl.Write(query, 0, query.Length);
                    ssl.Flush();

                    byte[] rawResp = ReadAllStream(ssl, 16384);
                    if (rawResp == null || rawResp.Length < 16) return null;
                    byte[] body = ExtractHttpBody(rawResp);
                    if (body == null || body.Length < 12) return null;
                    return ParseDnsAnswer(body, 1, out ttl);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                try { if (sock != null) sock.Close(); } catch { }
            }
        }

        private static byte[] ReadAllStream(Stream s, int maxBytes)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[4096];
                while (ms.Length < maxBytes)
                {
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        private static byte[] ExtractHttpBody(byte[] raw)
        {
            int sep = -1;
            for (int i = 0; i <= raw.Length - 4; i++)
            {
                if (raw[i] == 13 && raw[i + 1] == 10 && raw[i + 2] == 13 && raw[i + 3] == 10)
                {
                    sep = i + 4;
                    break;
                }
            }
            if (sep < 0) return null;
            string headers = Encoding.ASCII.GetString(raw, 0, sep);
            if (headers.IndexOf(" 200 ", StringComparison.OrdinalIgnoreCase) < 0) return null;

            bool chunked = headers.IndexOf("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!chunked)
            {
                byte[] body = new byte[raw.Length - sep];
                Buffer.BlockCopy(raw, sep, body, 0, body.Length);
                return body;
            }

            // Decode chunked transfer encoding
            using (MemoryStream outMs = new MemoryStream())
            {
                int pos = sep;
                while (pos < raw.Length)
                {
                    int lineEnd = -1;
                    for (int i = pos; i < raw.Length - 1; i++)
                    {
                        if (raw[i] == 13 && raw[i + 1] == 10) { lineEnd = i; break; }
                    }
                    if (lineEnd < 0) break;
                    string hexLen = Encoding.ASCII.GetString(raw, pos, lineEnd - pos).Trim();
                    int semi = hexLen.IndexOf(';');
                    if (semi >= 0) hexLen = hexLen.Substring(0, semi).Trim();
                    int chunkLen;
                    if (!int.TryParse(hexLen, System.Globalization.NumberStyles.HexNumber, null, out chunkLen)) break;
                    if (chunkLen <= 0) break;
                    pos = lineEnd + 2;
                    if (pos + chunkLen > raw.Length) break;
                    outMs.Write(raw, pos, chunkLen);
                    pos += chunkLen + 2;
                }
                return outMs.ToArray();
            }
        }

        private static byte[] BuildDnsQuery(string host, int qType, int txId)
        {
            List<byte> m = new List<byte>(64);
            m.Add((byte)(txId >> 8)); m.Add((byte)(txId & 0xFF));
            m.Add(1); m.Add(0); // RD = 1
            m.Add(0); m.Add(1); // QDCOUNT = 1
            m.Add(0); m.Add(0); // ANCOUNT
            m.Add(0); m.Add(0); // NSCOUNT
            m.Add(0); m.Add(0); // ARCOUNT
            foreach (string label in host.TrimEnd('.').Split('.'))
            {
                byte[] lb = Encoding.ASCII.GetBytes(label);
                m.Add((byte)lb.Length);
                m.AddRange(lb);
            }
            m.Add(0);
            m.Add((byte)(qType >> 8)); m.Add((byte)(qType & 0xFF));
            m.Add(0); m.Add(1); // IN
            return m.ToArray();
        }

        private static int SkipDnsName(byte[] m, int p)
        {
            while (p < m.Length)
            {
                byte c = m[p];
                if (c == 0) return p + 1;
                if ((c & 0xC0) == 0xC0) return p + 2;
                p += 1 + c;
            }
            return m.Length;
        }

        private static bool IsPublicIpv4(byte a, byte b, byte c)
        {
            if (a == 0 || a == 10 || a == 127 || a >= 224) return false;
            if (a == 100 && b >= 64 && b <= 127) return false;
            if (a == 169 && b == 254) return false;
            if (a == 172 && b >= 16 && b <= 31) return false;
            if (a == 192 && b == 168) return false;
            if (a == 195 && b == 175 && c == 254) return false; // Known TR ISP sinkhole
            return true;
        }

        private static string[] ParseDnsAnswer(byte[] m, int wantType, out int ttl)
        {
            ttl = 300;
            if (m.Length < 12) return null;
            int rcode = m[3] & 0x0F;
            if (rcode != 0) return new string[0];

            int qd = (m[4] << 8) | m[5];
            int an = (m[6] << 8) | m[7];
            int p = 12;
            for (int i = 0; i < qd; i++) p = SkipDnsName(m, p) + 4;

            List<string> ips = new List<string>();
            int minTtl = int.MaxValue;
            for (int i = 0; i < an && p + 10 <= m.Length; i++)
            {
                p = SkipDnsName(m, p);
                if (p + 10 > m.Length) break;
                int type = (m[p] << 8) | m[p + 1];
                int rTtl = (m[p + 4] << 24) | (m[p + 5] << 16) | (m[p + 6] << 8) | m[p + 7];
                int rdLen = (m[p + 8] << 8) | m[p + 9];
                p += 10;
                if (p + rdLen > m.Length) break;
                if (type == wantType && wantType == 1 && rdLen == 4)
                {
                    if (IsPublicIpv4(m[p], m[p + 1], m[p + 2]))
                    {
                        ips.Add(string.Format("{0}.{1}.{2}.{3}", m[p], m[p + 1], m[p + 2], m[p + 3]));
                        if (rTtl > 0 && rTtl < minTtl) minTtl = rTtl;
                    }
                }
                p += rdLen;
            }
            if (minTtl != int.MaxValue) ttl = minTtl;
            return ips.ToArray();
        }

        private static void SaveDnsCache()
        {
            if (string.IsNullOrEmpty(_dnsCachePath)) return;
            lock (DnsFileLock)
            {
                try
                {
                    StringBuilder sb = new StringBuilder();
                    DateTime now = DateTime.UtcNow;
                    foreach (KeyValuePair<string, DnsCacheEntry> kv in DnsCache)
                    {
                        if (kv.Value != null && kv.Value.Ips != null && kv.Value.Ips.Length > 0 && kv.Value.StaleUntilUtc > now)
                        {
                            sb.AppendLine(kv.Key + "=" + string.Join(",", kv.Value.Ips));
                        }
                    }
                    File.WriteAllText(_dnsCachePath, sb.ToString(), Encoding.UTF8);
                }
                catch { }
            }
        }

        private static void LoadDnsCache()
        {
            if (string.IsNullOrEmpty(_dnsCachePath) || !File.Exists(_dnsCachePath)) return;
            try
            {
                DateTime now = DateTime.UtcNow;
                string[] lines = File.ReadAllLines(_dnsCachePath, Encoding.UTF8);
                foreach (string line in lines)
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string host = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string[] ips = line.Substring(eq + 1).Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    if (ips.Length > 0)
                    {
                        DnsCache[host] = new DnsCacheEntry
                        {
                            Ips = ips,
                            ExpiresUtc = now.AddMinutes(5),
                            StaleUntilUtc = now.AddHours(24),
                            Refreshing = 0
                        };
                    }
                }
            }
            catch { }
        }

        // ==================== TLS ClientHello SNI Parser ====================

        internal static string ParseSni(byte[] body, out int nameOffset, out int nameLen)
        {
            nameOffset = -1;
            nameLen = 0;
            try
            {
                if (body.Length < 42 || body[0] != 0x01) return null; // Handshake: ClientHello
                int p = 4 + 2 + 32; // header + version + random
                if (p >= body.Length) return null;
                int sessLen = body[p];
                p += 1 + sessLen;
                if (p + 2 > body.Length) return null;
                int csLen = (body[p] << 8) | body[p + 1];
                p += 2 + csLen;
                if (p + 1 > body.Length) return null;
                int compLen = body[p];
                p += 1 + compLen;
                if (p + 2 > body.Length) return null;
                int extTotal = (body[p] << 8) | body[p + 1];
                p += 2;
                int extEnd = Math.Min(body.Length, p + extTotal);
                while (p + 4 <= extEnd)
                {
                    int extType = (body[p] << 8) | body[p + 1];
                    int extLen = (body[p + 2] << 8) | body[p + 3];
                    p += 4;
                    if (p + extLen > extEnd) break;
                    if (extType == 0 && extLen >= 5)
                    {
                        int listLen = (body[p] << 8) | body[p + 1];
                        int sp = p + 2;
                        int listEnd = Math.Min(p + extLen, sp + listLen);
                        while (sp + 3 <= listEnd)
                        {
                            byte nt = body[sp];
                            int nl = (body[sp + 1] << 8) | body[sp + 2];
                            sp += 3;
                            if (sp + nl > listEnd) break;
                            if (nt == 0)
                            {
                                nameOffset = sp;
                                nameLen = nl;
                                return Encoding.ASCII.GetString(body, sp, nl).ToLowerInvariant();
                            }
                            sp += nl;
                        }
                    }
                    p += extLen;
                }
            }
            catch { }
            return null;
        }

        // RFC 8446 TLS 1.3 HelloRetryRequest magic ServerRandom bytes
        private static readonly byte[] HelloRetryRandom = new byte[]
        {
            0xCF, 0x21, 0xAD, 0x74, 0xE5, 0x9A, 0x61, 0x11,
            0xBE, 0x1D, 0x8C, 0x02, 0x1E, 0x65, 0xB8, 0x91,
            0xC2, 0xA2, 0x11, 0x16, 0x7A, 0xBB, 0x8C, 0x5E,
            0x07, 0x9E, 0x09, 0xE2, 0xC8, 0xA8, 0x33, 0x9C
        };

        private static bool IsHelloRetryRequest(byte[] buf, int len)
        {
            if (buf == null || len < 38 || buf[0] != 0x16) return false;
            int limit = len - HelloRetryRandom.Length;
            for (int i = 0; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < HelloRetryRandom.Length; j++)
                {
                    if (buf[i + j] != HelloRetryRandom[j]) { match = false; break; }
                }
                if (match) return true;
            }
            return false;
        }

        // ==================== 15 DPI Bypass Strategies ====================

        private static byte[] MakeRecord(byte[] hdr, byte[] body, int off, int len)
        {
            byte[] r = new byte[5 + len];
            r[0] = hdr[0];
            r[1] = hdr[1];
            r[2] = hdr[2];
            r[3] = (byte)(len >> 8);
            r[4] = (byte)(len & 0xFF);
            Buffer.BlockCopy(body, off, r, 5, len);
            return r;
        }

        private static byte[] JoinBytes(byte[] a, byte[] b)
        {
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        internal static void SendAll(Socket s, byte[] buf, int off, int len)
        {
            int sent = 0;
            while (sent < len)
            {
                int n = s.Send(buf, off + sent, len - sent, SocketFlags.None);
                if (n <= 0) throw new IOException("Socket closed during send.");
                sent += n;
            }
        }

        private static void SendChunked(Socket s, byte[] buf, int until, int chunk, int delayMs)
        {
            int end = Math.Min(until, buf.Length);
            int p = 0;
            while (p < end)
            {
                int n = Math.Min(chunk, end - p);
                SendAll(s, buf, p, n);
                p += n;
                if (delayMs > 0) Thread.Sleep(delayMs);
            }
            if (p < buf.Length) SendAll(s, buf, p, buf.Length - p);
        }

        private static void SendLost(Socket s, byte[] buf, int off, int len)
        {
            int origTtl = 128;
            try { origTtl = (int)s.GetSocketOption(SocketOptionLevel.IP, SocketOptionName.IpTimeToLive); } catch { }
            try
            {
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.IpTimeToLive, 1);
                SendAll(s, buf, off, len);
            }
            finally
            {
                try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.IpTimeToLive, origTtl); } catch { }
            }
        }

        private static byte[] MakeFakePayload(byte[] data, int nameAt, int nameLen)
        {
            byte[] fake = (byte[])data.Clone();
            string decoy = "www.microsoft.com";
            for (int i = 0; i < nameLen && (nameAt + i) < fake.Length; i++)
            {
                fake[nameAt + i] = (byte)decoy[i % decoy.Length];
            }
            return fake;
        }

        private static void PutFile(IntPtr hFile, byte[] data, int off, int len)
        {
            SetFilePointer(hFile, 0, IntPtr.Zero, 0);
            byte[] slice;
            if (off == 0 && len == data.Length) slice = data;
            else
            {
                slice = new byte[len];
                Buffer.BlockCopy(data, off, slice, 0, len);
            }
            int written;
            WriteFile(hFile, slice, len, out written, IntPtr.Zero);
        }

        private static void SendFake(Socket s, byte[] real, byte[] fake, int off, int len, short fakeTtl)
        {
            if (!FakeSlots.Wait(3000)) throw new IOException("Sahte paket sirasi dolu");
            string tempFile = Path.Combine(Path.GetTempPath(), "atlasdpi-" + Guid.NewGuid().ToString("N") + ".tmp");
            IntPtr fh = new IntPtr(-1);
            IntPtr ov = IntPtr.Zero;
            IntPtr ev = IntPtr.Zero;
            short origTtl = s.Ttl;
            bool started = false;
            try
            {
                // GENERIC_READ | GENERIC_WRITE (0xC0000000), share=7, CREATE_NEW (1), DELETE_ON_CLOSE | TEMPORARY (0x04000100)
                fh = CreateFile(tempFile, 0xC0000000, 7, IntPtr.Zero, 1, 0x04000100, IntPtr.Zero);
                if (fh == new IntPtr(-1)) throw new IOException("Gecici dosya acilamadi");
                PutFile(fh, fake, off, len);
                SetFilePointer(fh, 0, IntPtr.Zero, 0);

                int ovSize = Marshal.SizeOf(typeof(NativeOverlapped));
                ov = Marshal.AllocHGlobal(ovSize);
                for (int i = 0; i < ovSize; i++) Marshal.WriteByte(ov, i, 0);
                ev = CreateEvent(IntPtr.Zero, true, false, null);
                NativeOverlapped no = new NativeOverlapped();
                no.EventHandle = ev;
                Marshal.StructureToPtr(no, ov, false);

                s.Ttl = fakeTtl;
                // TF_USE_KERNEL_APC (0x20) | TF_WRITE_BEHIND (0x04)
                if (!TransmitFile(s.Handle, fh, len, len, ov, IntPtr.Zero, 0x20 | 0x04))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 997) throw new IOException("TransmitFile " + err); // 997 = ERROR_IO_PENDING
                }
                started = true;
                Thread.Sleep(4);
                PutFile(fh, real, off, len);
            }
            finally
            {
                try { s.Ttl = origTtl; } catch { }
                IntPtr f = fh;
                IntPtr o = ov;
                IntPtr e = ev;
                bool st = started;
                Task.Run(delegate
                {
                    bool done = !st || (e != IntPtr.Zero && WaitForSingleObject(e, 15000) == 0);
                    FakeSlots.Release();
                    if (!done) return;
                    if (f != new IntPtr(-1)) CloseHandle(f);
                    if (o != IntPtr.Zero) Marshal.FreeHGlobal(o);
                    if (e != IntPtr.Zero) CloseHandle(e);
                });
            }
        }

        internal static void SendHello(Socket ss, string strategy, byte[] hdr, byte[] body, int nameOff, int nameLen)
        {
            int recLen = body.Length;
            int a = nameOff + 1;
            int mid = nameOff + Math.Max(1, nameLen / 2);
            byte[] all = new byte[5 + recLen];
            Buffer.BlockCopy(hdr, 0, all, 0, 5);
            Buffer.BlockCopy(body, 0, all, 5, recLen);

            switch (strategy)
            {
                case "plain":
                    SendAll(ss, all, 0, all.Length);
                    break;
                case "oob2":
                case "oob":
                    {
                        int cut = strategy == "oob" ? (5 + a) : 1;
                        SendAll(ss, all, 0, cut);
                        if (strategy == "oob2") Thread.Sleep(5);
                        ss.Send(new byte[] { 0 }, 0, 1, SocketFlags.OutOfBand);
                        if (strategy == "oob2") Thread.Sleep(5);
                        SendAll(ss, all, cut, all.Length - cut);
                        break;
                    }
                case "oob_tlsrec":
                    {
                        byte[] two = JoinBytes(MakeRecord(hdr, body, 0, a), MakeRecord(hdr, body, a, recLen - a));
                        SendAll(ss, two, 0, 1);
                        Thread.Sleep(3);
                        ss.Send(new byte[] { 0 }, 0, 1, SocketFlags.OutOfBand);
                        Thread.Sleep(3);
                        SendAll(ss, two, 1, two.Length - 1);
                        break;
                    }
                case "disorder":
                    SendLost(ss, all, 0, 2);
                    SendAll(ss, all, 2, all.Length - 2);
                    break;
                case "disorder_sni":
                    {
                        int sniPos = 5 + a;
                        SendAll(ss, all, 0, sniPos);
                        SendLost(ss, all, sniPos, 2);
                        SendAll(ss, all, sniPos + 2, all.Length - (sniPos + 2));
                        break;
                    }
                case "fake3":
                case "fake5":
                case "fake8":
                case "fake12":
                    {
                        short t = (short)(strategy == "fake3" ? 3 : (strategy == "fake5" ? 5 : (strategy == "fake8" ? 8 : 12)));
                        byte[] fk = MakeFakePayload(all, 5 + nameOff, nameLen);
                        SendAll(ss, all, 0, 2);
                        SendFake(ss, all, fk, 2, all.Length - 3, t);
                        SendAll(ss, all, all.Length - 1, 1);
                        break;
                    }
                case "mix":
                    {
                        byte[] fb = MakeFakePayload(body, nameOff, nameLen);
                        byte[] two = JoinBytes(MakeRecord(hdr, body, 0, a), MakeRecord(hdr, body, a, recLen - a));
                        byte[] fk = JoinBytes(MakeRecord(hdr, fb, 0, a), MakeRecord(hdr, fb, a, recLen - a));
                        SendLost(ss, two, 0, 2);
                        SendFake(ss, two, fk, 2, two.Length - 3, 5);
                        SendAll(ss, two, two.Length - 1, 1);
                        break;
                    }
                case "tlsrec":
                    SendAll(ss, MakeRecord(hdr, body, 0, a), 0, 5 + a);
                    Thread.Sleep(5);
                    SendAll(ss, MakeRecord(hdr, body, a, recLen - a), 0, 5 + recLen - a);
                    break;
                case "tlsrec_mid":
                    SendAll(ss, MakeRecord(hdr, body, 0, mid), 0, 5 + mid);
                    Thread.Sleep(5);
                    SendAll(ss, MakeRecord(hdr, body, mid, recLen - mid), 0, 5 + recLen - mid);
                    break;
                case "recfrag":
                    {
                        byte[] two = JoinBytes(MakeRecord(hdr, body, 0, a), MakeRecord(hdr, body, a, recLen - a));
                        int from = Math.Max(0, 5 + a - 8);
                        SendAll(ss, two, 0, from);
                        Thread.Sleep(2);
                        byte[] rest = new byte[two.Length - from];
                        Buffer.BlockCopy(two, from, rest, 0, rest.Length);
                        SendChunked(ss, rest, (5 + nameOff + nameLen + 5) - from + 4, 1, 1);
                        break;
                    }
                case "multi":
                    {
                        List<int> cuts = new List<int>();
                        for (int c = a; c < nameOff + nameLen; c += 3) cuts.Add(c);
                        cuts.Add(nameOff + nameLen);
                        cuts.Add(recLen);
                        int prev = 0;
                        foreach (int c in cuts)
                        {
                            if (c <= prev) continue;
                            SendAll(ss, MakeRecord(hdr, body, prev, c - prev), 0, 5 + c - prev);
                            Thread.Sleep(2);
                            prev = c;
                        }
                        break;
                    }
                default: // frag
                    SendChunked(ss, all, 5 + nameOff + nameLen + 4, 1, 2);
                    break;
            }
        }

        private static Socket ConnectWithTimeout(string ip, int timeoutMs)
        {
            Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s.NoDelay = true;
            try
            {
                IAsyncResult ar = s.BeginConnect(IPAddress.Parse(ip), 443, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
                {
                    s.Close();
                    return null;
                }
                s.EndConnect(ar);
                return s;
            }
            catch
            {
                try { s.Close(); } catch { }
                return null;
            }
        }

        private static TryResult TryStrategy(string ip, string strategy, byte[] hdr, byte[] body, int nameOff, int nameLen,
            out Socket serverOut, out byte[] firstReply, out int firstLen)
        {
            serverOut = null;
            firstReply = null;
            firstLen = 0;
            Socket s = ConnectWithTimeout(ip, ConnectTimeoutMs);
            if (s == null) return TryResult.NoConnect;

            try
            {
                s.SendTimeout = ReplyTimeoutMs;
                s.ReceiveTimeout = ReplyTimeoutMs;
                SendHello(s, strategy, hdr, body, nameOff, nameLen);

                byte[] buf = new byte[16384];
                int n = s.Receive(buf, 0, buf.Length, SocketFlags.None);
                if (n <= 0)
                {
                    s.Close();
                    return TryResult.Blocked;
                }
                // Expect TLS ServerHello (0x16) or Alert (0x15)
                if (buf[0] != 0x16)
                {
                    s.Close();
                    return TryResult.Blocked;
                }
                s.SendTimeout = 0;
                s.ReceiveTimeout = 0;
                serverOut = s;
                firstReply = buf;
                firstLen = n;
                return TryResult.Ok;
            }
            catch
            {
                try { s.Close(); } catch { }
                return TryResult.Blocked;
            }
        }

        // ==================== Parallel Probing & Per-Network Learning ====================

        private static int ProbeStrategy(string host, string ip, string strategy)
        {
            Stopwatch sw = Stopwatch.StartNew();
            Socket s = ConnectWithTimeout(ip, ConnectTimeoutMs);
            if (s == null) return -2; // NoConnect
            try
            {
                s.SendTimeout = ReplyTimeoutMs;
                s.ReceiveTimeout = ReplyTimeoutMs;
                using (HelloStream hs = new HelloStream(s, strategy))
                using (SslStream ssl = new SslStream(hs, false))
                {
                    ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
                    sw.Stop();
                    return (int)sw.ElapsedMilliseconds;
                }
            }
            catch
            {
                return -1; // Blocked
            }
            finally
            {
                try { s.Close(); } catch { }
            }
        }

        private static int[] ProbeAllParallel(string host, string ip, string[] strategies)
        {
            int[] results = new int[strategies.Length];
            Task[] tasks = new Task[strategies.Length];
            for (int i = 0; i < strategies.Length; i++)
            {
                int idx = i;
                tasks[i] = Task.Run(delegate { results[idx] = ProbeStrategy(host, ip, strategies[idx]); });
            }
            try { Task.WaitAll(tasks, 12000); } catch { }
            return results;
        }

        private static int PickBestStrategy(int[] results, string host, string ip, bool doubleVerify, out int bestMs)
        {
            bestMs = -1;
            int minMs = int.MaxValue;
            int fastestIdx = -1;
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] >= 0 && results[i] < minMs)
                {
                    minMs = results[i];
                    fastestIdx = i;
                }
            }
            if (fastestIdx < 0) return -1;

            // Prefer highest-priority reliable strategy (oob2, oob, oob_tlsrec...) within 200 ms of fastest (< 1500 ms)
            int limitMs = Math.Min(1500, minMs + 200);
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] < 0 || results[i] > limitMs) continue;
                if (!doubleVerify)
                {
                    bestMs = results[i];
                    return i;
                }
                int verifyMs = ProbeStrategy(host, ip, Strategies[i]);
                if (verifyMs >= 0)
                {
                    bestMs = (results[i] + verifyMs) / 2;
                    return i;
                }
                Log(string.Format("[i] {0} ilk testte gecti ama dogrulama testinde kaldi, siradaki deneniyor.", Strategies[i]));
            }

            // Fallback: double-verify any remaining passing strategy ordered by priority
            if (doubleVerify)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i] < 0 || results[i] <= limitMs) continue;
                    int verifyMs = ProbeStrategy(host, ip, Strategies[i]);
                    if (verifyMs >= 0)
                    {
                        bestMs = (results[i] + verifyMs) / 2;
                        return i;
                    }
                }
            }

            bestMs = minMs;
            return fastestIdx;
        }

        private static async Task TuneAsync(bool force)
        {
            if (!await TuneLock.WaitAsync(0)) return;
            _isTuning = true;
            try
            {
                if (!force)
                {
                    lock (StrategyLock)
                    {
                        if (NetworkLearned.ContainsKey(_networkId))
                        {
                            _learnedIndex = NetworkLearned[_networkId];
                            Log(string.Format("[i] Kayitli ag yontemi yuklendi ({0}): {1}", _networkId, Strategies[_learnedIndex]));
                            return;
                        }
                    }
                }

                string host = GetPrimaryTestHost();
                string[] ips = Resolve(host, force);
                if (ips == null || ips.Length == 0)
                {
                    Log("[!] Otomatik ayar: DoH ile IP bulunamadi.");
                    return;
                }

                Log(string.Format("[i] Otomatik ayar baslatildi ({0}, {1} yontem paralel)...", host, Strategies.Length));
                int[] results = await Task.Run(delegate { return ProbeAllParallel(host, ips[0], Strategies); });
                int bestMs = -1;
                int bestIdx = await Task.Run(delegate { return PickBestStrategy(results, host, ips[0], true, out bestMs); });

                if (bestIdx >= 0)
                {
                    SaveStrategyForNetwork(_networkId, bestIdx);
                    lock (StrategyLock)
                    {
                        HostLearned.Clear();
                        for (int i = 0; i < FailStreak.Length; i++) FailStreak[i] = 0;
                    }
                    Log(string.Format("[+] En hizli yontem secildi: {0} ({1} ms, ag: {2})", Strategies[bestIdx], bestMs, _networkId));
                }
                else
                {
                    Log("[!] Otomatik ayar: calisan yontem bulunamadi.");
                }
            }
            catch (Exception ex)
            {
                Log("[!] Otomatik ayar hatasi: " + ex.Message);
            }
            finally
            {
                _isTuning = false;
                TuneLock.Release();
            }
        }

        private static List<int> BuildStrategyOrder(string host)
        {
            List<int> order = new List<int>();
            string mode;
            lock (ConfigLock) { mode = _config.Mode; }

            if (!string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
            {
                int fixedIdx = FindStrategyIndex(mode);
                order.Add(fixedIdx >= 0 ? fixedIdx : 0);
                return order;
            }

            lock (StrategyLock)
            {
                int hIdx;
                if (HostLearned.TryGetValue(host, out hIdx) && !order.Contains(hIdx)) order.Add(hIdx);
                if (!order.Contains(_learnedIndex)) order.Add(_learnedIndex);
                // Add quick defaults
                for (int i = 0; i < Math.Min(3, Strategies.Length); i++)
                {
                    if (!order.Contains(i)) order.Add(i);
                }
            }
            return order;
        }

        private static int FindStrategyIndex(string name)
        {
            for (int i = 0; i < Strategies.Length; i++)
            {
                if (string.Equals(Strategies[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static void RefreshNetworkId()
        {
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props.GatewayAddresses == null) continue;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.Any.Equals(gw.Address))
                        {
                            string mac = nic.GetPhysicalAddress().ToString();
                            _networkId = "gw-" + gw.Address.ToString() + (string.IsNullOrEmpty(mac) ? "" : "-" + mac);
                            return;
                        }
                    }
                }
            }
            catch { }
            _networkId = "default";
        }

        private static void LoadStrategies()
        {
            if (string.IsNullOrEmpty(_strategyPath) || !File.Exists(_strategyPath)) return;
            lock (StrategyLock)
            {
                try
                {
                    NetworkLearned.Clear();
                    string[] lines = File.ReadAllLines(_strategyPath, Encoding.UTF8);
                    foreach (string line in lines)
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string nid = line.Substring(0, eq).Trim();
                        string sName = line.Substring(eq + 1).Trim();
                        int idx = FindStrategyIndex(sName);
                        if (idx >= 0) NetworkLearned[nid] = idx;
                    }
                    int cur;
                    if (NetworkLearned.TryGetValue(_networkId, out cur)) _learnedIndex = cur;
                }
                catch { }
            }
        }

        private static void SaveStrategyForNetwork(string netId, int idx)
        {
            if (idx < 0 || idx >= Strategies.Length) return;
            _learnedIndex = idx;
            lock (StrategyLock)
            {
                NetworkLearned[netId] = idx;
                try
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, int> kv in NetworkLearned)
                    {
                        sb.AppendLine(kv.Key + "=" + Strategies[kv.Value]);
                    }
                    File.WriteAllText(_strategyPath, sb.ToString(), Encoding.UTF8);
                }
                catch { }
            }
        }

        // ==================== Network & Power Self-Healing ====================

        private static void OnNetworkEvent(object sender, EventArgs e)
        {
            ScheduleNetworkRefresh("Ag degisikligi algilandi");
        }

        private static void OnNetworkAvailabilityEvent(object sender, NetworkAvailabilityEventArgs e)
        {
            if (e.IsAvailable) ScheduleNetworkRefresh("Ag baglantisi geri geldi");
        }

        private static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                ScheduleNetworkRefresh("Uykudan uyanma algilandi");
            }
        }

        private static void ScheduleNetworkRefresh(string reason)
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            long prev = Interlocked.Exchange(ref _lastNetEventTicks, nowTicks);
            if (nowTicks - prev < TimeSpan.FromSeconds(2).Ticks) return;

            Task.Run(delegate
            {
                Thread.Sleep(2500);
                string oldNet = _networkId;
                RefreshNetworkId();
                if (!string.Equals(oldNet, _networkId, StringComparison.OrdinalIgnoreCase))
                {
                    Log(string.Format("[i] {0} ({1} -> {2}). Yontem yeniden kontrol ediliyor...", reason, oldNet, _networkId));
                    Task ignored = TuneAsync(true);
                }
                else
                {
                    Log(string.Format("[i] {0}. DNS onbellegi tazeleniyor.", reason));
                    DnsCache.Clear();
                }
            });
        }

        private static string DetectIsp()
        {
            try
            {
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "AtlasDPI/" + EngineVersion);
                    string json = wc.DownloadString("https://ipinfo.io/json");
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                    if (d != null)
                    {
                        string org = GetStr(d, "org", "");
                        string country = GetStr(d, "country", "");
                        if (!string.IsNullOrEmpty(org)) return org + (string.IsNullOrEmpty(country) ? "" : " (" + country + ")");
                    }
                }
            }
            catch { }
            return "Bilinmiyor";
        }

        // ==================== Rotating Logger & Ring Buffer ====================

        private static void LogOnce(string key, int seconds, string msg)
        {
            DateTime now = DateTime.UtcNow;
            DateTime last;
            if (LogThrottle.TryGetValue(key, out last) && (now - last).TotalSeconds < seconds)
            {
                return;
            }
            LogThrottle[key] = now;
            Log(msg);
        }

        public static void Log(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg;
            lock (LogLock)
            {
                if (LogRing.Count >= MaxLogRingEntries) LogRing.Dequeue();
                LogRing.Enqueue(line);

                try
                {
                    if (!string.IsNullOrEmpty(_logPath))
                    {
                        int maxBytes = _config != null ? _config.LogMaxBytes : 1048576;
                        FileInfo fi = new FileInfo(_logPath);
                        if (fi.Exists && fi.Length > maxBytes)
                        {
                            string oldPath = _logPath + ".old";
                            try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
                            try { File.Move(_logPath, oldPath); } catch { }
                        }
                        File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
                    }
                }
                catch { }
            }
        }
    }
}
