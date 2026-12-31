using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TorrentWatch;

public sealed class TrayApp : ApplicationContext
{
    private readonly AppConfig _config;
    private readonly Detector _detector;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToastService _toast = new();
    private TelegramService _telegram;
    private readonly CancellationTokenSource _cts = new();
    private readonly Form _invoker = new()
    {
        ShowInTaskbar = false,
        FormBorderStyle = FormBorderStyle.None,
        StartPosition = FormStartPosition.Manual,
        Location = new Point(-32000, -32000),
        Size = new Size(1, 1),
        Opacity = 0,
        Text = "TorrentWatch.Invoker"
    };
    private readonly bool _elevated;
    private readonly string _modeShort;
    private readonly Icon _icon;
    private EtwCollector? _etw;
    private TcpTableCollector? _poller;
    private AlertForm? _alertForm;
    private AlertInfo? _lastAlert;
    private int _alertCount;
    private bool _shutdown;

    public TrayApp()
    {
        _config = ConfigStore.Load();
        _elevated = ProcessResolver.IsElevated();

        Detector detector;
        if (_elevated)
        {
            detector = new Detector(_config, AlertSource.Etw);
            try
            {
                _etw = new EtwCollector(detector);
                _etw.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Не удалось запустить ETW-сессию, перехожу на опрос таблицы TCP: " + ex);
                try { _etw?.Dispose(); } catch { }
                _etw = null;
                detector = new Detector(_config, AlertSource.Polling);
            }
        }
        else
        {
            detector = new Detector(_config, AlertSource.Polling);
            Log.Warn("Приложение запущено без прав администратора: ETW недоступен, работает резервный режим опроса TCP");
        }

        _detector = detector;
        _modeShort = _etw != null ? "ETW" : "poll";
        Log.Info($"Запуск TorrentWatch: режим {( _etw != null ? "ETW (Kernel-Network)" : "опрос таблицы TCP")}, админ={_elevated}, окно={_config.Detection.WindowSeconds}с, порог={_config.Detection.Threshold}");

        if (_etw == null)
        {
            _poller = new TcpTableCollector(_detector);
            _poller.Start();
        }

        _invoker.Show();
        _invoker.Hide();

        _icon = CreateIcon();
        _menu = new ContextMenuStrip();
        _menu.Opening += (_, _) => BuildMenu();

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Visible = true,
            ContextMenuStrip = _menu
        };
        _tray.DoubleClick += (_, _) => OpenLastAlert();
        _tray.BalloonTipClicked += (_, _) => OpenLastAlert();
        UpdateTooltip();

        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        ProtocolRegistrar.EnsureRegistered(exe);
        IpcPipe.StartServer(msg => Post(() => OnIpcMessage(msg)), _cts.Token);

        _telegram = new TelegramService(_config, (proc, until) => ApplyMute(proc, until, "telegram"));
        _telegram.Start();

        _timer = new System.Windows.Forms.Timer { Interval = _config.Detection.EvalIntervalMs };
        _timer.Tick += (_, _) => Evaluate();
        _timer.Start();
    }

    private void Evaluate()
    {
        try
        {
            var alerts = _detector.Evaluate();
            foreach (var a in alerts) OnAlert(a);
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка в Evaluate", ex);
        }
    }

    private void OnAlert(AlertInfo alert)
    {
        _lastAlert = alert;
        _alertCount++;
        Log.Info($"ALERT #{_alertCount}: {alert.ProcessName} pid={alert.Pid} score={alert.Score}/{alert.Threshold} " +
                 $"ips={alert.DistinctIps} peers={alert.TotalPeers} nonStd={alert.NonStandardPeers} bt={alert.BtPortPeers} udp={alert.UdpPeers} " +
                 $"bytesKnown={alert.BytesKnown} src={alert.Source} reasons=[{string.Join("; ", alert.Reasons)}]");
        UpdateTooltip();

        bool shown = false;
        if (_config.ToastEnabled) shown = _toast.Show(alert);
        if (!shown)
        {
            try
            {
                _tray.ShowBalloonTip(
                    8000,
                    "TorrentWatch: обнаружен торрент-трафик",
                    $"{alert.ProcessName}: {alert.DistinctIps} IP, {alert.TotalPeers} связей. Нажмите, чтобы открыть подробности.",
                    ToolTipIcon.Warning);
            }
            catch (Exception ex)
            {
                Log.Error("Не удалось показать всплывающую подсказку", ex);
            }
        }

        _ = SendTelegramAsync(alert);
    }

    private async Task SendTelegramAsync(AlertInfo alert)
    {
        try
        {
            bool ok = await _telegram.SendAlertAsync(alert).ConfigureAwait(false);
            Log.Info(ok ? "Telegram: алерт отправлен" : "Telegram: алерт не отправлен (выключен или ошибка)");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка отправки в Telegram", ex);
        }
    }

    private void OnIpcMessage(string message)
    {
        if (message.StartsWith("open", StringComparison.OrdinalIgnoreCase) || message.StartsWith(ProtocolRegistrar.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            OpenLastAlert();
        }
    }

    private void Post(Action action)
    {
        try
        {
            if (_invoker.IsHandleCreated && !_invoker.IsDisposed) _invoker.BeginInvoke(action);
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось выполнить действие в UI-потоке", ex);
        }
    }

    private void UpdateTooltip()
    {
        string text = $"TorrentWatch · {_modeShort} · алертов: {_alertCount}";
        _tray.Text = text.Length <= 63 ? text : text[..63];
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();

        _menu.Items.Add(new ToolStripMenuItem("Последнее событие…", null, (_, _) => OpenLastAlert()) { Enabled = _lastAlert != null });
        _menu.Items.Add(new ToolStripSeparator());

        var utcNow = DateTime.UtcNow;
        var muted = _config.Muted.Where(m => m.UntilUtc is null || m.UntilUtc > utcNow).OrderBy(m => m.Process).ToList();
        if (muted.Count > 0)
        {
            var mutedMenu = new ToolStripMenuItem("Заглушенные процессы");
            foreach (var m in muted)
            {
                string name = m.Process;
                string desc = m.UntilUtc is null ? "навсегда" : $"до {m.UntilUtc.Value.ToLocalTime():dd.MM HH:mm}";
                mutedMenu.DropDownItems.Add(new ToolStripMenuItem($"{name} ({desc}) — снять", null, (_, _) => Unmute(name)));
            }
            _menu.Items.Add(mutedMenu);
        }

        _menu.Items.Add(new ToolStripMenuItem(_etw != null
            ? "Режим: ETW (все интерфейсы, TCP+UDP)"
            : "Режим: опрос TCP (для ETW нужен админ)") { Enabled = false });
        _menu.Items.Add(new ToolStripMenuItem(_telegram.Describe()) { Enabled = false });

        if (!_elevated)
        {
            _menu.Items.Add(new ToolStripMenuItem("Перезапустить от имени администратора", null, (_, _) => RestartElevated()));
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Настройки Telegram…", null, (_, _) => OpenTelegramSettings()));
        _menu.Items.Add(new ToolStripMenuItem("Открыть папку с логом", null, (_, _) => OpenLogDir()));
        _menu.Items.Add(new ToolStripMenuItem("Выход", null, (_, _) => { Shutdown(); ExitThread(); }));
    }

    private void OpenLastAlert()
    {
        if (_lastAlert is null)
        {
            try
            {
                _tray.ShowBalloonTip(3000, "TorrentWatch", "Событий пока не было.", ToolTipIcon.Info);
            }
            catch { }
            return;
        }

        if (_alertForm is { IsDisposed: false })
        {
            _alertForm.Close();
            _alertForm.Dispose();
        }

        var alert = _lastAlert;
        _alertForm = new AlertForm(alert, (proc, until) => ApplyMute(proc, until, "окно"));
        _alertForm.Show();
        _alertForm.Activate();
    }

    /// <summary>Может вызываться из потока Telegram — маршалит в UI-поток.</summary>
    private string ApplyMute(string process, DateTime? until, string source)
    {
        if (_invoker.InvokeRequired)
            return (string)_invoker.Invoke(new Func<string>(() => ApplyMuteCore(process, until, source)));
        return ApplyMuteCore(process, until, source);
    }

    private string ApplyMuteCore(string process, DateTime? until, string source)
    {
        string p = process.Trim().ToLowerInvariant();
        if (p.Length == 0) return "Пустое имя процесса";
        MuteRules.Mute(_config, p, until);
        ConfigStore.Save(_config);
        string desc = until is null ? "навсегда" : $"до {until.Value.ToLocalTime():HH:mm}";
        Log.Info($"Процесс {p} заглушен ({desc}), инициатор: {source}");
        return $"Заглушено: {p} ({desc})";
    }

    private void OpenTelegramSettings()
    {
        using var form = new TelegramSettingsForm(_config, ApplyTelegramSettings);
        form.ShowDialog();
    }

    private string ApplyTelegramSettings(TelegramConfig updated)
    {
        _config.Telegram.Enabled = updated.Enabled;
        _config.Telegram.BotToken = updated.BotToken;
        _config.Telegram.ChatId = updated.ChatId;
        _config.Telegram.SecretsFile = updated.SecretsFile;
        // BotTokenKey/ChatIdKey остаются из конфига (в окне не редактируются).
        ConfigStore.Save(_config);

        try { _telegram.Dispose(); } catch { }
        _telegram = new TelegramService(_config, (proc, until) => ApplyMute(proc, until, "telegram"));
        _telegram.Start();
        Log.Info("Настройки Telegram обновлены: " + _telegram.Describe());
        return _telegram.Describe();
    }

    private void Unmute(string process)
    {
        if (MuteRules.Unmute(_config, process))
        {
            ConfigStore.Save(_config);
            Log.Info($"Заглушение снято: {process}");
        }
    }

    private void RestartElevated()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? Application.ExecutablePath,
                Arguments = "--takeover",
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            Shutdown();
            ExitThread();
        }
        catch (Exception ex)
        {
            Log.Warn("Перезапуск от имени администратора отменён или не удался: " + ex.Message);
        }
    }

    private static void OpenLogDir()
    {
        try
        {
            Directory.CreateDirectory(Log.LogDir);
            Process.Start(new ProcessStartInfo { FileName = Log.LogDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось открыть папку лога", ex);
        }
    }

    private void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        try { _timer.Stop(); _timer.Dispose(); } catch { }
        try { _cts.Cancel(); } catch { }
        try { _telegram.Dispose(); } catch { }
        try { _poller?.Dispose(); } catch { }
        try { _etw?.Dispose(); } catch { }
        try { _tray.Visible = false; _tray.Dispose(); } catch { }
        try { _menu.Dispose(); } catch { }
        try { _invoker.Dispose(); } catch { }
        try { _icon.Dispose(); } catch { }
        Log.Info("TorrentWatch остановлен");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Shutdown();
        base.Dispose(disposing);
    }

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(20, 24, 34));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var pen = new Pen(Color.FromArgb(0, 200, 255), 3f);
            g.DrawEllipse(pen, 3, 3, 26, 26);
            using var f = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var tb = new SolidBrush(Color.White);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("T", f, tb, new RectangleF(0, 0, 32, 32), sf);
        }

        IntPtr h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
