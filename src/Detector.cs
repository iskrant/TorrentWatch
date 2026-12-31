using System.Net;
using System.Net.Sockets;

namespace TorrentWatch;

/// <summary>
/// Поведенческий детектор торрент-трафика. Потокобезопасен: Observe() вызывается из потока ETW
/// (или таймера опроса), Evaluate() — из таймера UI.
/// </summary>
public sealed class Detector
{
    private readonly AppConfig _config;
    private readonly AlertSource _source;
    private readonly object _gate = new();
    private readonly Dictionary<int, PidState> _states = new();

    /// <summary>Порты, типичные для обычного веба/мессенджеров/игр — не считаются «пиринговыми».</summary>
    private static readonly HashSet<int> StandardPorts =
    [
        25, 53, 80, 110, 123, 137, 138, 139, 143, 443, 445, 465, 500, 587, 853, 993, 995,
        1900, 3478, 4500, 5222, 5228, 5349, 5353, 5355, 8080, 8443, 19302
    ];

    public Detector(AppConfig config, AlertSource source)
    {
        _config = config;
        _source = source;
    }

    private sealed class PeerEntry
    {
        public string Ip = "";
        public bool IsV6;
        public int Port;
        public int LocalPort;
        public bool Tcp;
        public long OutBytes;
        public long InBytes;
        public long LastSeenMs;
    }

    private sealed class PidState
    {
        public readonly Dictionary<ulong, PeerEntry> Peers = new();
        public int Consecutive;
        public long LastNotifyMs = long.MinValue / 2;
        public long LastActivityMs;
    }

    private static bool IsBtPort(int p) => (p >= 6881 && p <= 6999) || p == 51413;

    /// <summary>Принять пакет/датаграмму (ETW) либо факт наличия соединения (опрос, байты = 0).</summary>
    public void Observe(int pid, IPAddress? remote, int remotePort, int localPort, bool tcp, long outBytes, long inBytes)
    {
        if (pid <= 4 || remote is null || remotePort <= 0 || remotePort > 65535) return;
        var ip = Normalize(remote);
        if (ip is null) return;

        var now = Environment.TickCount64;
        var key = MakeKey(ip, remotePort, tcp);
        lock (_gate)
        {
            if (!_states.TryGetValue(pid, out var st))
            {
                st = new PidState();
                _states[pid] = st;
            }

            if (!st.Peers.TryGetValue(key, out var e))
            {
                e = new PeerEntry
                {
                    Ip = ip.ToString(),
                    IsV6 = ip.AddressFamily == AddressFamily.InterNetworkV6
                };
                st.Peers[key] = e;
            }

            e.Port = remotePort;
            e.LocalPort = localPort;
            e.Tcp = tcp;
            e.LastSeenMs = now;
            e.OutBytes += outBytes;
            e.InBytes += inBytes;
            st.LastActivityMs = now;
        }
    }

    /// <summary>Пересчитать признаки и вернуть новые алерты (обычно пусто).</summary>
    public List<AlertInfo> Evaluate()
    {
        var now = Environment.TickCount64;
        var alerts = new List<AlertInfo>();
        var d = _config.Detection;
        long windowMs = d.WindowSeconds * 1000L;
        // Пока трафик сохраняется, уведомление повторяется каждые RepeatNotifySeconds (по умолчанию 60 с).
        long repeatMs = Math.Max(1, d.RepeatNotifySeconds) * 1000L;
        var utcNow = DateTime.UtcNow;

        lock (_gate)
        {
            List<int>? deadStates = null;
            List<ulong>? deadPeers = null;

            foreach (var (pid, st) in _states)
            {
                deadPeers?.Clear();
                foreach (var (key, e) in st.Peers)
                {
                    if (now - e.LastSeenMs > windowMs)
                    {
                        (deadPeers ??= new List<ulong>()).Add(key);
                    }
                }
                if (deadPeers is { Count: > 0 })
                {
                    foreach (var k in deadPeers) st.Peers.Remove(k);
                }

                if (st.Peers.Count == 0)
                {
                    st.Consecutive = 0;
                    if (now - st.LastActivityMs > 10 * 60_000L)
                        (deadStates ??= new List<int>()).Add(pid);
                    continue;
                }

                var (name, path) = ProcessResolver.Resolve(pid);
                string lname = name.ToLowerInvariant();

                if (IsIgnored(d, lname))
                {
                    st.Consecutive = 0;
                    continue;
                }

                if (MuteRules.IsMuted(_config, lname, utcNow, out _))
                {
                    st.Consecutive = 0;
                    continue;
                }

                int total = 0, nonStd = 0, std = 0, bt = 0, udpPeers = 0;
                long outB = 0, inB = 0;
                var ips = new HashSet<string>();
                var subnets = new HashSet<string>();
                var nonStdIps = new HashSet<string>();
                var udpNonStdIps = new HashSet<string>();
                var localPortIps = new Dictionary<int, HashSet<string>>();
                var samples = new List<string>();

                foreach (var e in st.Peers.Values)
                {
                    if (now - e.LastSeenMs > windowMs) continue;
                    total++;
                    ips.Add(e.Ip);
                    subnets.Add(Subnet(e.Ip, e.IsV6));
                    bool nonStandard = !StandardPorts.Contains(e.Port);
                    if (nonStandard) { nonStd++; nonStdIps.Add(e.Ip); }
                    else std++;
                    if (IsBtPort(e.Port) || IsBtPort(e.LocalPort)) bt++;
                    if (!e.Tcp)
                    {
                        udpPeers++;
                        if (nonStandard) udpNonStdIps.Add(e.Ip);
                    }
                    outB += e.OutBytes;
                    inB += e.InBytes;

                    if (nonStandard)
                    {
                        if (!localPortIps.TryGetValue(e.LocalPort, out var set))
                        {
                            set = new HashSet<string>();
                            localPortIps[e.LocalPort] = set;
                        }
                        set.Add(e.Ip);
                        if (samples.Count < 6) samples.Add($"{e.Ip}:{e.Port}/{(e.Tcp ? "TCP" : "UDP")}");
                    }
                }

                int maxLocalIps = 0, maxLocalPort = 0;
                foreach (var (lp, set) in localPortIps)
                {
                    if (set.Count > maxLocalIps) { maxLocalIps = set.Count; maxLocalPort = lp; }
                }

                bool known = d.KnownTorrentProcesses.Any(x => string.Equals(x, lname, StringComparison.OrdinalIgnoreCase));

                int score = 0;
                var reasons = new List<string>();

                if (known && (nonStd >= 2 || bt >= 1))
                {
                    score += 100;
                    reasons.Add($"известный торрент-клиент: {nonStdIps.Count} IP на нестандартных портах, {total} связей");
                }

                if (nonStdIps.Count >= 5 && nonStd >= 8)
                {
                    score += 35;
                    reasons.Add($"{nonStdIps.Count} внешних IP на нестандартных портах ({nonStd} связей)");
                }
                if (nonStdIps.Count >= 10 && nonStd >= 15) score += 15;
                if (nonStdIps.Count >= 25 && nonStd >= 40) score += 25;
                if (nonStd >= 12 && nonStd * 100 >= (nonStd + std) * 60)
                {
                    score += 10;
                    reasons.Add($"доля нестандартных портов {nonStd * 100 / (nonStd + std)}%");
                }

                if (bt >= 1 && ips.Count >= 4)
                {
                    score += 20;
                    reasons.Add($"подключения на порты BitTorrent: {bt}");
                }
                if (bt >= 5) score += 20;

                if (maxLocalIps >= 8)
                {
                    score += 30;
                    reasons.Add($"{maxLocalIps} пиров на один локальный порт {maxLocalPort}");
                }

                if (udpNonStdIps.Count >= 20)
                {
                    score += 35;
                    reasons.Add($"UDP-разброс на {udpNonStdIps.Count} IP (похоже на DHT)");
                }

                bool over = score >= d.Threshold;
                if (!over)
                {
                    st.Consecutive = 0;
                    continue;
                }

                st.Consecutive = Math.Min(st.Consecutive + 1, d.SustainedChecks);
                if (st.Consecutive < d.SustainedChecks) continue;
                if (now - st.LastNotifyMs < repeatMs) continue;

                st.LastNotifyMs = now;
                st.Consecutive = 0;

                alerts.Add(new AlertInfo
                {
                    ProcessName = name,
                    ProcessPath = path,
                    Pid = pid,
                    Score = score,
                    Threshold = d.Threshold,
                    DistinctIps = ips.Count,
                    DistinctSubnets = subnets.Count,
                    TotalPeers = total,
                    NonStandardPeers = nonStd,
                    BtPortPeers = bt,
                    UdpPeers = udpPeers,
                    MaxIpsOnLocalPort = maxLocalIps,
                    MaxIpsOnLocalPortNumber = maxLocalPort,
                    OutBytes = outB,
                    InBytes = inB,
                    BytesKnown = _source == AlertSource.Etw,
                    Source = _source,
                    WindowSeconds = d.WindowSeconds,
                    Reasons = reasons,
                    SamplePeers = samples
                });
            }

            if (deadStates is { Count: > 0 })
            {
                foreach (var pid in deadStates) _states.Remove(pid);
            }
        }

        return alerts;
    }

    /// <summary>Короткая сводка состояния для диагностических режимов.</summary>
    public string DebugSnapshot()
    {
        var sb = new System.Text.StringBuilder();
        var now = Environment.TickCount64;
        lock (_gate)
        {
            foreach (var (pid, st) in _states.OrderByDescending(kv => kv.Value.Peers.Count))
            {
                int active = 0;
                string? ipSample = null;
                foreach (var e in st.Peers.Values)
                {
                    if (now - e.LastSeenMs > 5000) continue;
                    active++;
                    ipSample ??= $"{e.Ip}:{e.Port}";
                }
                if (active == 0) continue;
                var (name, _) = ProcessResolver.Resolve(pid);
                sb.Append($"{name}({pid}): {active} пиров за 5с, напр. {ipSample}; ");
            }
        }
        return sb.Length == 0 ? "активных внешних соединений не видно" : sb.ToString();
    }

    private static bool IsIgnored(DetectionConfig d, string lname)
    {
        foreach (var x in d.IgnoredProcesses)
        {
            if (string.Equals(x, lname, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static IPAddress? Normalize(IPAddress addr)
    {
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            addr.TryWriteBytes(b, out _);
            if (b[0] == 0 || b[0] == 10 || b[0] == 127) return null;
            if (b[0] == 100 && (b[1] & 0xC0) == 64) return null;
            if (b[0] == 169 && b[1] == 254) return null;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return null;
            if (b[0] == 192 && b[1] == 168) return null;
            if (b[0] >= 224) return null;
            return addr;
        }

        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(addr) || addr.IsIPv6LinkLocal || addr.IsIPv6Multicast || addr.IsIPv6SiteLocal) return null;
            Span<byte> b = stackalloc byte[16];
            addr.TryWriteBytes(b, out _);
            if ((b[0] & 0xFE) == 0xFC) return null;
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return null;
            return addr;
        }

        return null;
    }

    private static ulong MakeKey(IPAddress ip, int port, bool tcp)
    {
        ulong trailer = ((ulong)(uint)port << 8) | (tcp ? 1UL : 0UL);
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            uint v = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            return ((ulong)v << 32) | trailer;
        }

        var bytes = ip.GetAddressBytes();
        ulong h = 14695981039346656037UL;
        foreach (var x in bytes)
        {
            h ^= x;
            h *= 1099511628211UL;
        }
        return (h & 0xFFFFFFFF00000000UL) | trailer;
    }

    private static string Subnet(string ip, bool isV6)
    {
        if (!isV6)
        {
            int last = ip.LastIndexOf('.');
            return last > 0 ? ip[..last] : ip;
        }
        // Для IPv6 грубо: первые 6 байт (48 бит).
        try
        {
            var bytes = IPAddress.Parse(ip).GetAddressBytes();
            return "v6:" + Convert.ToHexString(bytes, 0, 6);
        }
        catch
        {
            return ip;
        }
    }
}

public static class MuteRules
{
    public static bool IsMuted(AppConfig cfg, string processLower, DateTime utcNow, out MuteEntry? found)
    {
        found = null;
        foreach (var m in cfg.Muted)
        {
            if (!string.Equals(m.Process, processLower, StringComparison.OrdinalIgnoreCase)) continue;
            if (m.UntilUtc is null || m.UntilUtc > utcNow)
            {
                found = m;
                return true;
            }
        }
        return false;
    }

    public static void Mute(AppConfig cfg, string processName, DateTime? untilUtc)
    {
        string p = processName.Trim().ToLowerInvariant();
        cfg.Muted.RemoveAll(m => string.Equals(m.Process, p, StringComparison.OrdinalIgnoreCase));
        cfg.Muted.Add(new MuteEntry { Process = p, UntilUtc = untilUtc });
    }

    public static bool Unmute(AppConfig cfg, string processName)
    {
        return cfg.Muted.RemoveAll(m => string.Equals(m.Process, processName.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public static string Describe(AppConfig cfg, string processName, DateTime utcNow)
    {
        foreach (var m in cfg.Muted)
        {
            if (!string.Equals(m.Process, processName, StringComparison.OrdinalIgnoreCase)) continue;
            if (m.UntilUtc is null) return "навсегда";
            if (m.UntilUtc > utcNow) return $"до {m.UntilUtc.Value.ToLocalTime():HH:mm}";
        }
        return "";
    }
}
