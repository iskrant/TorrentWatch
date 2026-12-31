using System.Net;
using System.Runtime.InteropServices;

namespace TorrentWatch;

/// <summary>
/// Резервный источник, работающий без прав администратора: опрос таблицы TCP-соединений
/// (GetExtendedTcpTable, owner-PID). Видны только TCP-соединения и без счётчиков байт;
/// UDP/DHT в этом режиме не виден. Основное назначение — работать, когда ETW недоступен.
/// </summary>
public sealed class TcpTableCollector : IDisposable
{
    private readonly Detector _detector;
    private readonly int _intervalMs;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;

    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const uint ERROR_INSUFFICIENT_BUFFER = 122;

    public TcpTableCollector(Detector detector, int intervalMs = 1500)
    {
        _detector = detector;
        _intervalMs = intervalMs;
    }

    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "TorrentWatch.TcpTable" };
        _thread.Start();
    }

    private void Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                Poll(AF_INET);
                Poll(AF_INET6);
            }
            catch (Exception ex)
            {
                Log.Error("Ошибка опроса таблицы TCP", ex);
            }

            try { Task.Delay(_intervalMs, _cts.Token).Wait(_cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (AggregateException) { break; }
        }
    }

    private void Poll(int af)
    {
        int size = 0;
        int res = GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0);
        if (res != ERROR_INSUFFICIENT_BUFFER && res != 0) return;
        if (size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            res = GetExtendedTcpTable(buf, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0);
            if (res != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr row = buf + 4;

            if (af == AF_INET)
            {
                const int rowSize = 24;
                for (int i = 0; i < count; i++, row += rowSize)
                {
                    int state = Marshal.ReadInt32(row, 0);
                    uint localAddr = (uint)Marshal.ReadInt32(row, 4);
                    uint localPortRaw = (uint)Marshal.ReadInt32(row, 8);
                    uint remoteAddr = (uint)Marshal.ReadInt32(row, 12);
                    uint remotePortRaw = (uint)Marshal.ReadInt32(row, 16);
                    int pid = Marshal.ReadInt32(row, 20);

                    if (state == 2 /* LISTEN */ || remoteAddr == 0 || remotePortRaw == 0) continue;

                    int localPort = (ushort)IPAddress.NetworkToHostOrder((short)(localPortRaw & 0xFFFF));
                    int remotePort = (ushort)IPAddress.NetworkToHostOrder((short)(remotePortRaw & 0xFFFF));
                    var ip = new IPAddress(new byte[]
                    {
                        (byte)remoteAddr, (byte)(remoteAddr >> 8), (byte)(remoteAddr >> 16), (byte)(remoteAddr >> 24)
                    });
                    _detector.Observe(pid, ip, remotePort, localPort, true, 0, 0);
                }
            }
            else
            {
                const int rowSize = 56;
                for (int i = 0; i < count; i++, row += rowSize)
                {
                    uint localPortRaw = (uint)Marshal.ReadInt32(row, 20);
                    int state = Marshal.ReadInt32(row, 48);
                    int pid = Marshal.ReadInt32(row, 52);
                    if (state == 2) continue;

                    uint remotePortRaw = (uint)Marshal.ReadInt32(row, 44);
                    if (remotePortRaw == 0) continue;

                    var rb = new byte[16];
                    Marshal.Copy(row + 24, rb, 0, 16);
                    bool any = false;
                    foreach (var b in rb) { if (b != 0) { any = true; break; } }
                    if (!any) continue;

                    int localPort = (ushort)IPAddress.NetworkToHostOrder((short)(localPortRaw & 0xFFFF));
                    int remotePort = (ushort)IPAddress.NetworkToHostOrder((short)(remotePortRaw & 0xFFFF));
                    _detector.Observe(pid, new IPAddress(rb), remotePort, localPort, true, 0, 0);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);
}
