using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace TorrentWatch;

/// <summary>PID → имя и полный путь процесса, с кэшем на 60 секунд.</summary>
public static class ProcessResolver
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private readonly record struct Info(string Name, string Path, long Stamp);

    private static readonly ConcurrentDictionary<int, Info> Cache = new();

    public static (string Name, string Path) Resolve(int pid)
    {
        var now = Environment.TickCount64;
        if (Cache.TryGetValue(pid, out var cached) && now - cached.Stamp < 60_000)
            return (cached.Name, cached.Path);

        string name = $"pid-{pid}";
        string path = "";
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageNameW(h, 0, sb, ref len) && len > 0)
                {
                    path = sb.ToString(0, len);
                    name = System.IO.Path.GetFileName(path);
                }
            }
            finally
            {
                CloseHandle(h);
            }
        }

        if (path.Length == 0)
        {
            // Без прав администратора путь к процессам служб (например, xray.exe HAPP) недоступен.
            // Имя всё равно можно получить через Process.GetProcessById.
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                name = p.ProcessName + ".exe";
            }
            catch
            {
                // оставляем pid-N
            }
        }

        var info = new Info(name, path, now);
        Cache[pid] = info;
        return (info.Name, info.Path);
    }

    public static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
