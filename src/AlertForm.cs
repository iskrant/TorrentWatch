using System.Drawing;
using System.Windows.Forms;

namespace TorrentWatch;

/// <summary>Окно подробностей события: показывает, кто и почему сработал, и даёт заглушить процесс.</summary>
public sealed class AlertForm : Form
{
    private readonly AlertInfo _alert;
    private readonly Func<string, DateTime?, string> _onMute;
    private readonly Button _btnHour;
    private readonly Button _btnForever;
    private readonly Button _btnNotTorrent;
    private readonly Label _status;

    public AlertForm(AlertInfo alert, Func<string, DateTime?, string> onMute)
    {
        _alert = alert;
        _onMute = onMute;

        Text = "TorrentWatch — обнаружен торрент-трафик";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(640, 540);
        MinimumSize = new Size(640, 540);

        var title = new Label
        {
            Text = $"Похоже на торрент-трафик: {alert.ProcessName}",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(16, 14)
        };

        var details = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            Location = new Point(16, 50),
            Size = new Size(608, 410),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Text = alert.ToPlainText() + Environment.NewLine + Environment.NewLine +
                   "Это эвристика: она может сработать на ложное срабатывание (WebRTC, игровые лаунчеры, обновления). " +
                   "Если это не торрент — заглушите процесс, и уведомления по нему прекратятся."
        };

        _status = new Label
        {
            AutoSize = false,
            Location = new Point(16, 468),
            Size = new Size(608, 22),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Text = ""
        };

        _btnHour = new Button { Text = "Заглушить на 1 час", Location = new Point(16, 496), Size = new Size(156, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        _btnForever = new Button { Text = "Заглушить навсегда", Location = new Point(180, 496), Size = new Size(156, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        _btnNotTorrent = new Button { Text = "Это не торрент", Location = new Point(344, 496), Size = new Size(136, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        var btnClose = new Button { Text = "Закрыть", Location = new Point(498, 496), Size = new Size(106, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Right, DialogResult = DialogResult.OK };

        _btnHour.Click += (_, _) => DoMute(DateTime.UtcNow.AddHours(1));
        _btnForever.Click += (_, _) => DoMute(null);
        _btnNotTorrent.Click += (_, _) => DoMute(null);

        Controls.AddRange([title, details, _status, _btnHour, _btnForever, _btnNotTorrent, btnClose]);
        CancelButton = btnClose;
    }

    private void DoMute(DateTime? until)
    {
        try
        {
            string result = _onMute(_alert.ProcessName, until);
            _status.Text = result;
            _btnHour.Enabled = false;
            _btnForever.Enabled = false;
            _btnNotTorrent.Enabled = false;
        }
        catch (Exception ex)
        {
            _status.Text = "Ошибка: " + ex.Message;
        }
    }
}
