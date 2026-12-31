using System.Net;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace TorrentWatch;

/// <summary>
/// Основной источник: real-time ETW «NT Kernel Logger» с ключом NetworkTCPIP.
/// Даёт PID, удалённый адрес/порт и объём для TCP и UDP — включая трафик, уходящий в TUN HAPP,
/// потому что события снимаются со стека TCP/IP ОС до туннеля. Требует прав администратора.
/// </summary>
public sealed class EtwCollector : IDisposable
{
    private readonly Detector _detector;
    private TraceEventSession? _session;
    private Thread? _thread;
    private long _events;

    public EtwCollector(Detector detector)
    {
        _detector = detector;
    }

    public long EventCount => Interlocked.Read(ref _events);

    public void Start()
    {
        var session = new TraceEventSession("NT Kernel Logger");
        _session = session;
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

        var src = session.Source;

        src.Kernel.TcpIpSend += d => OnTcp(d.ProcessID, d.daddr, d.dport, d.sport, true, d.size);
        src.Kernel.TcpIpRecv += d => OnTcp(d.ProcessID, d.saddr, d.sport, d.dport, false, d.size);
        src.Kernel.TcpIpSendIPV6 += d => OnTcpV6(d.ProcessID, d.daddr, d.dport, d.sport, true, d.size);
        src.Kernel.TcpIpRecvIPV6 += d => OnTcpV6(d.ProcessID, d.saddr, d.sport, d.dport, false, d.size);

        src.Kernel.UdpIpSend += d => OnUdp(d.ProcessID, d.daddr, d.dport, d.sport, true, d.size);
        src.Kernel.UdpIpRecv += d => OnUdp(d.ProcessID, d.saddr, d.sport, d.dport, false, d.size);
        src.Kernel.UdpIpSendIPV6 += d => OnUdpV6(d.ProcessID, d.daddr, d.dport, d.sport, true, d.size);
        src.Kernel.UdpIpRecvIPV6 += d => OnUdpV6(d.ProcessID, d.saddr, d.sport, d.dport, false, d.size);

        _thread = new Thread(() =>
        {
            try
            {
                src.Process();
            }
            catch (Exception ex)
            {
                Log.Error("Поток ETW завершился с ошибкой", ex);
            }
        })
        {
            IsBackground = true,
            Name = "TorrentWatch.ETW"
        };
        _thread.Start();
    }

    private void OnTcp(int pid, IPAddress? daddr, int dport, int sport, bool send, int size)
    {
        if (daddr is null) return;
        Interlocked.Increment(ref _events);
        if (send) _detector.Observe(pid, daddr, dport, sport, true, size, 0);
        else _detector.Observe(pid, daddr, dport, sport, true, 0, size);
    }

    private void OnTcpV6(int pid, IPAddress? daddr, int dport, int sport, bool send, int size)
    {
        if (daddr is null) return;
        Interlocked.Increment(ref _events);
        if (send) _detector.Observe(pid, daddr, dport, sport, true, size, 0);
        else _detector.Observe(pid, daddr, dport, sport, true, 0, size);
    }

    private void OnUdp(int pid, IPAddress? daddr, int dport, int sport, bool send, int size)
    {
        if (daddr is null) return;
        Interlocked.Increment(ref _events);
        if (send) _detector.Observe(pid, daddr, dport, sport, false, size, 0);
        else _detector.Observe(pid, daddr, dport, sport, false, 0, size);
    }

    private void OnUdpV6(int pid, IPAddress? daddr, int dport, int sport, bool send, int size)
    {
        if (daddr is null) return;
        Interlocked.Increment(ref _events);
        if (send) _detector.Observe(pid, daddr, dport, sport, false, size, 0);
        else _detector.Observe(pid, daddr, dport, sport, false, 0, size);
    }

    public void Dispose()
    {
        try { _session?.Dispose(); } catch { }
        _session = null;
    }
}
