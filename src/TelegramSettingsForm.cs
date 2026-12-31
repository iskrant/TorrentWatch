using System.Drawing;
using System.Windows.Forms;

namespace TorrentWatch;

/// <summary>
/// Окно настроек Telegram: токен бота, chatId и необязательный внешний файл секретов.
/// Позволяет проверить доступ и отправить тестовое сообщение до сохранения.
/// </summary>
public sealed class TelegramSettingsForm : Form
{
    private readonly AppConfig _config;
    private readonly Func<TelegramConfig, string> _onSave;

    private readonly CheckBox _enabled = new() { Text = "Отправлять уведомления в Telegram", AutoSize = true, Location = new Point(16, 12) };
    private readonly TextBox _token = new() { Location = new Point(16, 110), Size = new Size(520, 23) };
    private readonly CheckBox _showToken = new() { Text = "Показать", AutoSize = true, Location = new Point(546, 112) };
    private readonly TextBox _chatId = new() { Location = new Point(16, 164), Size = new Size(220, 23) };
    private readonly TextBox _secretsFile = new() { Location = new Point(16, 218), Size = new Size(500, 23) };
    private readonly Button _browse = new() { Text = "Обзор…", Location = new Point(522, 216), Size = new Size(100, 27) };
    private readonly Label _status = new() { AutoSize = false, Location = new Point(16, 280), Size = new Size(606, 52) };
    private readonly Button _btnCheck = new() { Text = "Проверить доступ", Location = new Point(16, 346), Size = new Size(156, 32) };
    private readonly Button _btnTest = new() { Text = "Отправить тест", Location = new Point(180, 346), Size = new Size(140, 32) };
    private readonly Button _btnSave = new() { Text = "Сохранить", Location = new Point(414, 346), Size = new Size(100, 32) };
    private readonly Button _btnCancel = new() { Text = "Закрыть", Location = new Point(522, 346), Size = new Size(100, 32) };

    public TelegramSettingsForm(AppConfig config, Func<TelegramConfig, string> onSave)
    {
        _config = config;
        _onSave = onSave;

        Text = "TorrentWatch — настройки Telegram";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(638, 396);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); } catch { }

        var info = new Label
        {
            AutoSize = false,
            Location = new Point(16, 38),
            Size = new Size(606, 46),
            Text = "Создайте бота у @BotFather и возьмите его токен. Напишите боту любое сообщение и узнайте ID чата " +
                   "(например, через @userinfobot). Поля можно оставить пустыми, если указан файл секретов."
        };

        var tokenLabel = new Label { Text = "Токен бота:", AutoSize = true, Location = new Point(16, 90) };
        var chatLabel = new Label { Text = "ID чата:", AutoSize = true, Location = new Point(16, 144) };
        var secretsLabel = new Label { Text = "Файл секретов (необязательно, вместо полей выше):", AutoSize = true, Location = new Point(16, 198) };
        var hint = new Label
        {
            AutoSize = false,
            Location = new Point(16, 246),
            Size = new Size(606, 30),
            ForeColor = SystemColors.GrayText,
            Text = $"Плоский YAML вида «ключ: значение». Ожидаемые ключи: {config.Telegram.BotTokenKey} и {config.Telegram.ChatIdKey}. " +
                   "Заполненные поля выше имеют приоритет. Токен хранится в вашем профиле — не публикуйте config.json."
        };

        _token.UseSystemPasswordChar = true;
        _enabled.Checked = config.Telegram.Enabled;
        _token.Text = config.Telegram.BotToken;
        _chatId.Text = config.Telegram.ChatId;
        _secretsFile.Text = config.Telegram.SecretsFile;

        _showToken.CheckedChanged += (_, _) => _token.UseSystemPasswordChar = !_showToken.Checked;
        _browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Файл секретов Telegram",
                Filter = "YAML/текст (*.yml;*.yaml;*.txt)|*.yml;*.yaml;*.txt|Все файлы (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == DialogResult.OK) _secretsFile.Text = dlg.FileName;
        };
        _btnCheck.Click += async (_, _) => await RunCheckAsync();
        _btnTest.Click += async (_, _) => await RunTestAsync();
        _btnSave.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => Close();

        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        Controls.AddRange([
            _enabled, info, tokenLabel, _token, _showToken, chatLabel, _chatId,
            secretsLabel, _secretsFile, _browse, hint, _status,
            _btnCheck, _btnTest, _btnSave, _btnCancel
        ]);
    }

    private TelegramConfig BuildFromFields() => new()
    {
        Enabled = _enabled.Checked,
        BotToken = _token.Text.Trim(),
        ChatId = _chatId.Text.Trim(),
        SecretsFile = _secretsFile.Text.Trim(),
        BotTokenKey = _config.Telegram.BotTokenKey,
        ChatIdKey = _config.Telegram.ChatIdKey
    };

    private void SetBusy(bool busy, string? status)
    {
        _btnCheck.Enabled = !busy;
        _btnTest.Enabled = !busy;
        _btnSave.Enabled = !busy;
        if (status is not null) _status.Text = status;
    }

    private async Task RunCheckAsync()
    {
        SetBusy(true, "Проверяю доступ к Telegram…");
        try
        {
            var temp = new AppConfig { Telegram = BuildFromFields() };
            using var svc = new TelegramService(temp, (_, _) => "");
            var (ok, status) = await svc.CheckAsync();
            _status.Text = (ok ? "Доступ проверен: " : "Ошибка проверки: ") + status;
            SetBusy(false, null);
        }
        catch (Exception ex)
        {
            _status.Text = "Ошибка: " + ex.Message;
            SetBusy(false, null);
        }
    }

    private async Task RunTestAsync()
    {
        SetBusy(true, "Отправляю тестовое сообщение…");
        try
        {
            var temp = new AppConfig { Telegram = BuildFromFields() };
            using var svc = new TelegramService(temp, (_, _) => "");
            var (ok, status) = await svc.SendTestAsync();
            _status.Text = ok ? "Тестовое сообщение отправлено — проверьте Telegram." : "Не отправлено: " + status;
            SetBusy(false, null);
        }
        catch (Exception ex)
        {
            _status.Text = "Ошибка: " + ex.Message;
            SetBusy(false, null);
        }
    }

    private void Save()
    {
        var updated = BuildFromFields();
        bool noCreds = updated.BotToken.Length == 0 && updated.ChatId.Length == 0 && updated.SecretsFile.Length == 0;
        if (updated.Enabled && noCreds)
        {
            MessageBox.Show(this,
                "Укажите токен бота и ID чата (или файл секретов) либо снимите галку «Отправлять уведомления в Telegram».",
                "TorrentWatch", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            string result = _onSave(updated);
            MessageBox.Show(this, "Сохранено. " + result, "TorrentWatch", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = "Не удалось сохранить: " + ex.Message;
        }
    }
}
