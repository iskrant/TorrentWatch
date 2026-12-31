namespace TorrentWatch;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // TraceEvent (ETW) ищет amd64\KernelTraceControl.dll относительно рабочего каталога.
        try { Environment.CurrentDirectory = AppContext.BaseDirectory; } catch { }

        bool takeover = args.Length > 0 && args[0].Equals("--takeover", StringComparison.OrdinalIgnoreCase);

        if (!takeover && args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal))
            return Cli.Run(args);

        // TORRENTWATCH_INSTANCE — суффикс для параллельного запуска тестовой копии рядом с рабочей.
        using var mutex = new Mutex(false, @"Local\TorrentWatch.SingleInstance" + (Environment.GetEnvironmentVariable("TORRENTWATCH_INSTANCE") ?? ""));
        bool createdNew;
        if (takeover)
        {
            // Новая копия с правами администратора ждёт, пока старая освободит мьютекс.
            try { createdNew = mutex.WaitOne(6000); }
            catch (AbandonedMutexException) { createdNew = true; }
        }
        else
        {
            createdNew = mutex.WaitOne(0);
        }

        if (!createdNew)
        {
            // Вторая копия: клик по тосту (torrentwatch://open) или повторный запуск exe.
            IpcPipe.Send("open");
            return 0;
        }

        try
        {
            // Вручную вместо ApplicationConfiguration.Initialize(): EnableVisualStyles в single-file
            // сборке пишет временный манифест в %TEMP%, и при недоступном %TEMP% падает.
            // Без визуальных стилей окно всё равно работоспособно, поэтому просто пропускаем шаг.
            try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
            Application.SetCompatibleTextRenderingDefault(false);
            try { Application.EnableVisualStyles(); } catch (Exception ex) { Log.Warn("EnableVisualStyles пропущен: " + ex.Message); }

            using var app = new TrayApp();
            Application.Run(app);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Фатальная ошибка: " + ex);
            return 1;
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
        }
    }
}
