using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace TorrentWatch;

/// <summary>Регистрация схемы torrentwatch:// в HKCU, чтобы клик по тосту открывал приложение.</summary>
public static class ProtocolRegistrar
{
    public const string Scheme = "torrentwatch";
    public const string LaunchUri = "torrentwatch://open";

    public static void EnsureRegistered(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}");
            key.SetValue("", "TorrentWatch URL");
            key.SetValue("URL Protocol", "");
            using var cmd = key.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{exePath}\" \"%1\"");
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось зарегистрировать протокол torrentwatch://", ex);
        }
    }
}

/// <summary>Одноэкземплярность: вторая копия (в т.ч. запущенная кликом по тосту) шлёт сообщение первой.</summary>
public static class IpcPipe
{
    public static string Name => "TorrentWatch.IPC.v1" + (Environment.GetEnvironmentVariable("TORRENTWATCH_INSTANCE") ?? "");

    public static void Send(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            client.Connect(800);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(message);
        }
        catch
        {
            // Первая копия могла ещё не поднять сервер — не критично.
        }
    }

    public static void StartServer(Action<string> onMessage, CancellationToken ct)
    {
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line)) onMessage(line!);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error("Ошибка IPC-сервера", ex);
                    try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, CancellationToken.None);
    }
}
