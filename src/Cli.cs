using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace TorrentWatch;

/// <summary>Консольные режимы для проверки и диагностики (запуск с флагом --...).</summary>
public static class Cli
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    public static int Run(string[] args)
    {
        if (!Console.IsOutputRedirected)
        {
            AttachConsole(-1);
        }

        try
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            switch (args[0].ToLowerInvariant())
            {
                case "--selftest": return SelfTest();
                case "--test-toast": return TestToast();
                case "--test-telegram": return TestTelegram();
                case "--telegram-check": return TelegramCheck();
                case "--etw-probe": return EtwProbe(args);
                case "--poll-probe": return PollProbe(args);
                case "--info": return Info();
                case "--check-config": return CheckConfig();
                case "--install-autostart": return InstallAutostart();
                case "--remove-autostart": return RemoveAutostart();
                case "--autostart-xml": return AutostartXml();
                default:
                    Console.WriteLine("Неизвестный флаг. Доступно: --selftest, --test-toast, --test-telegram, --telegram-check, --etw-probe [сек], --poll-probe [сек], --info, --check-config, --install-autostart, --remove-autostart");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("ОШИБКА: " + ex);
            Log.Error("CLI " + args[0], ex);
            return 2;
        }
    }

    private static int SelfTest()
    {
        int failed = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"[{(ok ? " OK " : "FAIL")}] {name}{(detail.Length > 0 ? " — " + detail : "")}");
            if (!ok) failed++;
        }

        var cfg = new AppConfig();
        var ping = StartDummy("ping.exe", "-n 180 127.0.0.1");
        Process? qb = null;
        try
        {
            Check("процесс-заглушка запущен", !ping.HasExited, $"pid={ping.Id}");

            // 1. Браузерный профиль: много IP, но всё на 443 — не должен срабатывать.
            {
                var det = new Detector(cfg, AlertSource.Polling);
                for (int i = 0; i < 40; i++)
                    for (int j = 0; j < 2; j++)
                        det.Observe(ping.Id, Pub(i, j), 443, 50000 + i, true, 0, 0);
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("браузер (40 IP на 443) не даёт алерта", alerts.Count == 0, $"alerts={alerts.Count}");
            }

            // 2. LAN и loopback игнорируются.
            {
                var det = new Detector(cfg, AlertSource.Polling);
                for (int i = 0; i < 30; i++)
                {
                    det.Observe(ping.Id, new IPAddress(new byte[] { 192, 168, 1, (byte)(i + 1) }), 6881 + i, 6881, true, 0, 0);
                    det.Observe(ping.Id, IPAddress.Loopback, 20000 + i, 50000 + i, true, 0, 0);
                }
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("LAN/loopback игнорируются", alerts.Count == 0, $"alerts={alerts.Count}");
            }

            // 3. Неизвестный процесс с пиринговым профилем (12 IP x 2 порта на высоких портах).
            {
                var det = new Detector(cfg, AlertSource.Polling);
                FeedTorrent(det, ping.Id, 12, 2);
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("неизвестный процесс: торрент-профиль даёт алерт", alerts.Count == 1, $"alerts={alerts.Count}" +
                    (alerts.Count > 0 ? $", score={alerts[0].Score}, reasons={string.Join("; ", alerts[0].Reasons)}" : ""));
                if (alerts.Count == 1)
                {
                    Check("алерт содержит имя процесса", alerts[0].ProcessName.Equals("ping.exe", StringComparison.OrdinalIgnoreCase), alerts[0].ProcessName);
                    // 4. Кулдаун: продолжаем кормить — второго алерта сразу нет.
                    for (int k = 0; k < 3; k++) { FeedTorrent(det, ping.Id, 12, 2); det.Evaluate(); }
                    Check("повтор не приходит раньше интервала (кулдаун)", det.Evaluate().Count == 0);
                }
            }

            // 5. UDP-разброс (DHT): 25 IP, по одной датаграмме на высокий порт.
            {
                var det = new Detector(cfg, AlertSource.Polling);
                for (int i = 0; i < 25; i++)
                    det.Observe(ping.Id, Pub(i, 0), 20000 + i, 6881, false, 90, 0);
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("UDP-разброс (DHT) даёт алерт", alerts.Count == 1, $"alerts={alerts.Count}" +
                    (alerts.Count > 0 ? $", score={alerts[0].Score}" : ""));
            }

            // 6. Заглушенный процесс молчит.
            {
                var mutedCfg = new AppConfig();
                MuteRules.Mute(mutedCfg, "ping.exe", null);
                var det = new Detector(mutedCfg, AlertSource.Polling);
                FeedTorrent(det, ping.Id, 30, 2);
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("заглушенный процесс не даёт алертов", alerts.Count == 0, $"alerts={alerts.Count}");
            }

            // 7. Известный торрент-клиент (qbittorrent.exe) срабатывает с двумя пирами.
            {
                qb = StartDummy("qbittorrent.exe", "-n 180 127.0.0.1");
                var det = new Detector(cfg, AlertSource.Etw);
                det.Observe(qb.Id, Pub(1, 0), 51413, 51413, true, 1200, 800);
                det.Observe(qb.Id, Pub(2, 0), 33333, 6881, true, 900, 700);
                var alerts = det.Evaluate();
                alerts.AddRange(det.Evaluate());
                Check("qbittorrent.exe срабатывает по имени процесса", alerts.Count == 1 && alerts[0].Score >= 100, $"alerts={alerts.Count}" +
                    (alerts.Count > 0 ? $", score={alerts[0].Score}, bytesKnown={alerts[0].BytesKnown}" : ""));
            }

            // 8. Повтор уведомлений, пока трафик сохраняется (интервал из RepeatNotifySeconds).
            {
                var repeatCfg = new AppConfig();
                repeatCfg.Detection.RepeatNotifySeconds = 1; // в тесте — 1 с вместо 60
                var det = new Detector(repeatCfg, AlertSource.Polling);
                FeedTorrent(det, ping.Id, 12, 2);
                var first = det.Evaluate();
                first.AddRange(det.Evaluate());
                Check("первое уведомление пришло", first.Count == 1, $"alerts={first.Count}");

                var immediate = det.Evaluate();
                immediate.AddRange(det.Evaluate());
                Check("повтор не приходит раньше интервала", immediate.Count == 0, $"alerts={immediate.Count}");

                Thread.Sleep(1100);
                FeedTorrent(det, ping.Id, 12, 2);
                var repeated = det.Evaluate();
                repeated.AddRange(det.Evaluate());
                Check("повтор приходит по интервалу, пока трафик идёт", repeated.Count == 1, $"alerts={repeated.Count}");

                // Трафик прекратился: окно маленькое, ждём его истечения — алертов больше нет.
                var stoppedCfg = new AppConfig();
                stoppedCfg.Detection.WindowSeconds = 1; // в тесте короче минимума; Detector берёт значение как есть
                stoppedCfg.Detection.RepeatNotifySeconds = 1;
                var det2 = new Detector(stoppedCfg, AlertSource.Polling);
                FeedTorrent(det2, ping.Id, 12, 2);
                var a1 = det2.Evaluate(); a1.AddRange(det2.Evaluate());
                Thread.Sleep(1300);
                var a2 = det2.Evaluate(); a2.AddRange(det2.Evaluate());
                Check("после прекращения трафика уведомления прекращаются", a1.Count == 1 && a2.Count == 0, $"first={a1.Count}, afterStop={a2.Count}");
            }
        }
        finally
        {
            KillDummy(ping);
            if (qb != null) KillDummy(qb);
        }

        Console.WriteLine(failed == 0 ? "ИТОГ: все проверки пройдены" : $"ИТОГ: провалено проверок: {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static void FeedTorrent(Detector det, int pid, int ips, int portsPerIp)
    {
        for (int i = 0; i < ips; i++)
        {
            for (int j = 0; j < portsPerIp; j++)
            {
                int port = 20000 + ((i * 37 + j * 101) % 40000);
                det.Observe(pid, Pub(i, j), port, 6881 + (i % 5), true, 1500, 500);
            }
        }
    }

    private static IPAddress Pub(int i, int j)
    {
        return new IPAddress(new byte[]
        {
            (byte)(11 + (i % 50)),
            (byte)(1 + ((i * 7 + 3) % 250)),
            (byte)(1 + ((i * 13 + j * 5 + 5) % 250)),
            (byte)(1 + ((i * 17 + j * 11 + 7) % 250))
        });
    }

    private static Process StartDummy(string exeName, string arguments)
    {
        string src = Path.Combine(Environment.SystemDirectory, "ping.exe");
        string dir = Path.Combine(ConfigStore.ConfigDir, "selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, exeName);
        File.Copy(src, dst);
        var p = Process.Start(new ProcessStartInfo
        {
            FileName = dst,
            Arguments = arguments,
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        return p;
    }

    private static void KillDummy(Process p)
    {
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            p.WaitForExit(2000);
            string? dir = Path.GetDirectoryName(p.StartInfo.FileName ?? "");
            p.Dispose();
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private static int TestToast()
    {
        var alert = new AlertInfo
        {
            ProcessName = "qbittorrent.exe",
            ProcessPath = @"C:\Program Files\qBittorrent\qbittorrent.exe",
            Pid = 12345,
            Score = 100,
            Threshold = 60,
            DistinctIps = 37,
            DistinctSubnets = 30,
            TotalPeers = 54,
            NonStandardPeers = 54,
            BtPortPeers = 12,
            UdpPeers = 20,
            MaxIpsOnLocalPort = 9,
            MaxIpsOnLocalPortNumber = 51413,
            OutBytes = 12_500_000,
            InBytes = 87_000_000,
            BytesKnown = true,
            Source = AlertSource.Etw,
            WindowSeconds = 60,
            Reasons = ["известный торрент-клиент: 37 IP на нестандартных портах, 54 связей", "UDP-разброс на 25 IP (похоже на DHT)"],
            SamplePeers = ["45.10.20.30:51413/TCP", "89.1.2.3:40001/UDP"]
        };

        bool ok = new ToastService().Show(alert);
        Console.WriteLine(ok ? "Тост отправлен (проверьте центр уведомлений Windows)." : "Тост не отправлен — подробности в логе.");
        Thread.Sleep(1500);
        return ok ? 0 : 1;
    }

    private static int TestTelegram()
    {
        var cfg = ConfigStore.Load();
        using var svc = new TelegramService(cfg, (p, u) => "ok");
        Console.WriteLine($"Настройка: {svc.Describe()}");
        var (ok, status) = svc.SendTestAsync().GetAwaiter().GetResult();
        Console.WriteLine(ok ? "Telegram: тестовое сообщение отправлено." : $"Telegram: ошибка — {status}");
        return ok ? 0 : 1;
    }

    private static int TelegramCheck()
    {
        var cfg = ConfigStore.Load();
        using var svc = new TelegramService(cfg, (p, u) => "ok");
        Console.WriteLine($"Настройка: {svc.Describe()}");
        var (ok, status) = svc.CheckAsync().GetAwaiter().GetResult();
        Console.WriteLine(ok ? $"Telegram: доступ проверен — {status}" : $"Telegram: проверка не удалась — {status}");
        return ok ? 0 : 1;
    }

    private static int EtwProbe(string[] args)
    {
        int sec = args.Length > 1 && int.TryParse(args[1], out var s) ? Math.Clamp(s, 1, 60) : 3;
        var cfg = new AppConfig();
        var det = new Detector(cfg, AlertSource.Etw);
        using var etw = new EtwCollector(det);
        try
        {
            etw.Start();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ETW запустить не удалось: {ex}");
            return 1;
        }

        Thread.Sleep(sec * 1000);
        Console.WriteLine($"ETW работает: событий за {sec} с = {etw.EventCount}");
        Console.WriteLine(det.DebugSnapshot());
        return 0;
    }

    private static int PollProbe(string[] args)
    {
        int sec = args.Length > 1 && int.TryParse(args[1], out var s) ? Math.Clamp(s, 1, 120) : 5;
        var cfg = new AppConfig();
        var det = new Detector(cfg, AlertSource.Polling);
        using var poller = new TcpTableCollector(det);
        poller.Start();
        for (int i = 1; i <= sec; i++)
        {
            Thread.Sleep(1000);
            Console.WriteLine($"[{i} с] {det.DebugSnapshot()}");
        }
        return 0;
    }

    private static int Info()
    {
        var cfg = ConfigStore.Load();
        Console.WriteLine($"Версия: {typeof(Cli).Assembly.GetName().Version}");
        Console.WriteLine($"Права администратора: {ProcessResolver.IsElevated()}");
        Console.WriteLine($"Конфиг: {ConfigStore.ConfigPath}");
        Console.WriteLine($"Лог: {Log.LogPath}");
        Console.WriteLine($"Окно: {cfg.Detection.WindowSeconds} с, порог: {cfg.Detection.Threshold}, проверок подряд: {cfg.Detection.SustainedChecks}, повтор уведомлений: каждые {cfg.Detection.RepeatNotifySeconds} с");
        using (var tg = new TelegramService(cfg, (p, u) => "ok"))
        {
            Console.WriteLine(tg.Describe());
            Console.WriteLine($"Telegram secretsFile: {cfg.Telegram.SecretsFile} (найден: {File.Exists(cfg.Telegram.SecretsFile)})");
        }
        Console.WriteLine($"Заглушено процессов: {cfg.Muted.Count}");
        Console.WriteLine($"Тосты: {cfg.ToastEnabled}");
        return 0;
    }

    private static int CheckConfig()
    {
        var cfg = ConfigStore.Load();
        Console.WriteLine($"Конфиг корректен и загружен: {ConfigStore.ConfigPath}");
        Console.WriteLine($"Известные торрент-клиенты: {string.Join(", ", cfg.Detection.KnownTorrentProcesses)}");
        Console.WriteLine($"Игнорируемые процессы: {string.Join(", ", cfg.Detection.IgnoredProcesses)}");
        return 0;
    }

    /// <summary>Диагностика: печатает XML задачи автозапуска, ничего не регистрируя.</summary>
    private static int AutostartXml()
    {
        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        Console.WriteLine(BuildAutostartTaskXml(exe, System.Security.Principal.WindowsIdentity.GetCurrent().Name, Path.GetDirectoryName(exe) ?? ""));
        return 0;
    }

    /// <summary>
    /// Регистрирует задачу планировщика TorrentWatch (запуск при входе в систему, наивысшие права).
    /// Используется установщиком (NSIS) и может вызываться вручную из elevated-консоли.
    /// </summary>
    private static int InstallAutostart()
    {
        if (!ProcessResolver.IsElevated())
        {
            Console.WriteLine("Нужны права администратора: запустите из elevated-консоли или установщика.");
            return 1;
        }

        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string dir = Path.GetDirectoryName(exe) ?? "";

            string xml = BuildAutostartTaskXml(exe, user, dir);

            Directory.CreateDirectory(ConfigStore.ConfigDir);
            string xmlPath = Path.Combine(ConfigStore.ConfigDir, "autostart-task.xml");
            // schtasks требует XML в UTF-16 с BOM.
            File.WriteAllText(xmlPath, xml, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            try
            {
                var (code, output) = RunProcess("schtasks.exe", $"/Create /TN \"TorrentWatch\" /XML \"{xmlPath}\" /F");
                if (code == 0)
                {
                    Console.WriteLine("Автозапуск зарегистрирован: задача TorrentWatch (при входе в систему, наивысшие права)");
                    return 0;
                }
                Console.WriteLine($"Не удалось зарегистрировать задачу TorrentWatch (код {code}): {output}");
                return 1;
            }
            finally
            {
                try { File.Delete(xmlPath); } catch { }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Ошибка регистрации автозапуска: " + ex.Message);
            return 1;
        }
    }

    internal static string BuildAutostartTaskXml(string exe, string user, string dir) => $"""

<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>TorrentWatch: уведомления о торрент-трафике (ETW, права администратора)</Description>
    <URI>\TorrentWatch</URI>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{XmlEscape(user)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{XmlEscape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{XmlEscape(exe)}</Command>
      <WorkingDirectory>{XmlEscape(dir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""".TrimStart();

    /// <summary>Удаляет задачу TorrentWatch и останавливает запущенные экземпляры (для деинсталлятора).</summary>
    private static int RemoveAutostart()
    {
        RunProcess("schtasks.exe", "/End /TN \"TorrentWatch\"");
        var (code, _) = RunProcess("schtasks.exe", "/Delete /TN \"TorrentWatch\" /F");

        try
        {
            foreach (var p in Process.GetProcessesByName("TorrentWatch"))
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                p.Dispose();
            }
        }
        catch { }

        Console.WriteLine(code == 0
            ? "Задача TorrentWatch удалена, запущенные экземпляры остановлены"
            : "Задача TorrentWatch не была зарегистрирована или уже удалена");
        return 0;
    }

    private static (int Code, string Output) RunProcess(string file, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(); } catch { }
                return (-1, "таймаут");
            }
            string text = (stdout + " " + stderr).Trim();
            return (p.ExitCode, text);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string XmlEscape(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
}
