using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TorrentWatch;

/// <summary>
/// Уведомления в личный Telegram пользователя через собственного бота.
/// Токен и chatId берутся из config.json (задаются в окне «Настройки Telegram…») либо из
/// необязательного внешнего файла секретов (плоский YAML `key: value`). Отправка — напрямую
/// HTTPS к api.telegram.org; кнопки «Заглушить» принимаются через long polling getUpdates.
/// Токен никогда не пишется в лог.
/// </summary>
public sealed class TelegramService : IDisposable
{
    private static readonly Regex BotTokenRegex = new(@"^[0-9]+:[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private static readonly Regex ChatIdRegex = new(@"^-?[0-9]+$", RegexOptions.Compiled);

    private readonly AppConfig _config;
    private readonly Func<string, DateTime?, string> _onMute;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly CancellationTokenSource _cts = new();
    private Task? _pollTask;
    private long _offset;
    private string _token = "";
    private string _chatId = "";
    private bool _resolved;

    public TelegramService(AppConfig config, Func<string, DateTime?, string> onMute)
    {
        _config = config;
        _onMute = onMute;
    }

    private string Token
    {
        get { EnsureResolved(); return _token; }
    }

    private string ChatId
    {
        get { EnsureResolved(); return _chatId; }
    }

    private bool Enabled
    {
        get
        {
            EnsureResolved();
            return _config.Telegram.Enabled && _token.Length > 0 && _chatId.Length > 0;
        }
    }

    /// <summary>Человекочитаемый статус для меню трея/лога (без токена).</summary>
    public string Describe()
    {
        EnsureResolved();
        if (!_config.Telegram.Enabled) return "Telegram: выключен в конфиге";
        if (_token.Length == 0 || _chatId.Length == 0)
            return "Telegram: не настроен (меню трея → «Настройки Telegram…»)";
        return $"Telegram: включён, чат {_chatId}";
    }

    private void EnsureResolved()
    {
        if (_resolved) return;
        _resolved = true;

        string token = (_config.Telegram.BotToken ?? "").Trim();
        string chatId = (_config.Telegram.ChatId ?? "").Trim();

        if (token.Length == 0 || chatId.Length == 0)
        {
            string file = _config.Telegram.SecretsFile ?? "";
            try
            {
                if (file.Length > 0 && File.Exists(file))
                {
                    var map = ParseSimpleYaml(file);
                    if (token.Length == 0 && map.TryGetValue(_config.Telegram.BotTokenKey, out var t)) token = t;
                    if (chatId.Length == 0 && map.TryGetValue(_config.Telegram.ChatIdKey, out var c)) chatId = c;
                }
                else if (token.Length == 0 || chatId.Length == 0)
                {
                    Log.Warn($"Файл секретов Telegram не найден: {file}");
                }
            }
            catch (Exception ex)
            {
                // Не логируем содержимое файла/токен.
                Log.Error("Не удалось прочитать файл секретов Telegram", ex);
            }
        }

        token = token.Trim();
        chatId = chatId.Trim();

        if (token.Length > 0 && !BotTokenRegex.IsMatch(token))
        {
            Log.Warn("Токен Telegram из конфига/секретов не похож на токен бота — игнорирую");
            token = "";
        }
        if (chatId.Length > 0 && !ChatIdRegex.IsMatch(chatId))
        {
            Log.Warn("chatId Telegram не является числовым ID — игнорирую");
            chatId = "";
        }

        _token = token;
        _chatId = chatId;
    }

    /// <summary>Плоский YAML вида `key: value` (без вложенности): без внешних зависимостей.</summary>
    internal static Dictionary<string, string> ParseSimpleYaml(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            string key = line[..idx].Trim();
            if (!Regex.IsMatch(key, "^[A-Za-z0-9_]+$")) continue; // только ключи верхнего уровня

            string val = line[(idx + 1)..].Trim();
            if (val.Length >= 2 && val.StartsWith('"'))
            {
                int end = val.LastIndexOf('"');
                if (end > 0) val = val[1..end];
            }
            else if (val.Length >= 2 && val.StartsWith('\''))
            {
                int end = val.LastIndexOf('\'');
                if (end > 0) val = val[1..end];
            }
            else
            {
                int hash = val.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) val = val[..hash].Trim();
            }
            map[key] = val;
        }
        return map;
    }

    public void Start()
    {
        EnsureResolved();
        if (!_config.Telegram.Enabled)
        {
            Log.Info("Telegram-уведомления выключены в конфиге");
            return;
        }
        if (_token.Length == 0 || _chatId.Length == 0)
        {
            Log.Warn("Telegram включён, но токен/chatId не заданы — откройте меню трея → «Настройки Telegram…» " +
                     "(или пропишите telegram.botToken/chatId в config.json)");
            return;
        }

        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
        Log.Info($"Telegram-уведомления включены (чат {_chatId})");
    }

    public async Task<bool> SendAlertAsync(AlertInfo alert)
    {
        if (!Enabled) return false;

        string pname = alert.ProcessName.ToLowerInvariant();
        if (Encoding.UTF8.GetByteCount(pname) > 56) pname = pname[..20]; // лимит callback_data 64 байта

        var keyboard = new Dictionary<string, object?>
        {
            ["inline_keyboard"] = new object[]
            {
                new object[]
                {
                    new Dictionary<string, object?> { ["text"] = "Заглушить на 1 ч", ["callback_data"] = "m1|" + pname },
                    new Dictionary<string, object?> { ["text"] = "Заглушить навсегда", ["callback_data"] = "mf|" + pname }
                }
            }
        };

        var payload = new Dictionary<string, object?>
        {
            ["chat_id"] = _chatId,
            ["text"] = "TorrentWatch: обнаружен торрент-трафик\n\n" + alert.ToPlainText(),
            ["disable_web_page_preview"] = true,
            ["reply_markup"] = keyboard
        };

        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"https://api.telegram.org/bot{_token}/sendMessage", content).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Log.Warn($"Telegram sendMessage: HTTP {(int)resp.StatusCode}: {Truncate(body, 300)}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Telegram sendMessage не удался", ex);
            return false;
        }
    }

    public async Task<(bool Ok, string Status)> SendTestAsync()
    {
        EnsureResolved();
        if (_token.Length == 0 || _chatId.Length == 0) return (false, "не заданы токен/chatId (проверьте secretsFile или config.json)");
        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["chat_id"] = _chatId,
                ["text"] = "TorrentWatch: тестовое сообщение. Уведомления о торрент-трафике работают.",
                ["disable_web_page_preview"] = true
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"https://api.telegram.org/bot{_token}/sendMessage", content).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return resp.IsSuccessStatusCode ? (true, "отправлено") : (false, $"HTTP {(int)resp.StatusCode}: {Truncate(body, 300)}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Проверка доступа без отправки сообщения: getMe + getChat (аналог send.py --check).</summary>
    public async Task<(bool Ok, string Status)> CheckAsync()
    {
        EnsureResolved();
        if (_token.Length == 0 || _chatId.Length == 0) return (false, "не заданы токен/chatId (проверьте secretsFile или config.json)");
        try
        {
            using var meResp = await _http.GetAsync($"https://api.telegram.org/bot{_token}/getMe").ConfigureAwait(false);
            string meBody = await meResp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!meResp.IsSuccessStatusCode) return (false, $"getMe: HTTP {(int)meResp.StatusCode}: {Truncate(meBody, 200)}");
            using var meDoc = JsonDocument.Parse(meBody);
            string username = meDoc.RootElement.TryGetProperty("result", out var mr) && mr.TryGetProperty("username", out var un)
                ? un.GetString() ?? "?" : "?";

            using var chatContent = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["chat_id"] = _chatId }),
                Encoding.UTF8, "application/json");
            using var chatResp = await _http.PostAsync($"https://api.telegram.org/bot{_token}/getChat", chatContent).ConfigureAwait(false);
            string chatBody = await chatResp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!chatResp.IsSuccessStatusCode) return (false, $"getChat: HTTP {(int)chatResp.StatusCode}: {Truncate(chatBody, 200)}");
            using var chatDoc = JsonDocument.Parse(chatBody);
            var result = chatDoc.RootElement.GetProperty("result");
            string id = result.TryGetProperty("id", out var i) ? i.ToString() : "?";
            string type = result.TryGetProperty("type", out var t) ? t.GetString() ?? "?" : "?";
            if (id != _chatId) return (false, $"getChat вернул чужой чат {id} вместо {_chatId}");
            return (true, $"@{username}, чат {id} ({type})");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                string url = $"https://api.telegram.org/bot{_token}/getUpdates?timeout=25&offset={_offset}&allowed_updates=%5B%22callback_query%22%5D";
                using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log.Warn($"Telegram getUpdates: HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}");
                    await Task.Delay(7000, ct).ConfigureAwait(false);
                    continue;
                }

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array) continue;

                foreach (var upd in result.EnumerateArray())
                {
                    if (upd.TryGetProperty("update_id", out var uid) && uid.TryGetInt64(out long id) && id >= _offset)
                        _offset = id + 1;
                    if (upd.TryGetProperty("callback_query", out var cb)) HandleCallback(cb);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error("Ошибка опроса Telegram", ex);
                try { await Task.Delay(7000, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private void HandleCallback(JsonElement cb)
    {
        try
        {
            string cbId = cb.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            string data = cb.TryGetProperty("data", out var dEl) ? dEl.GetString() ?? "" : "";
            long chatId = 0;
            long messageId = 0;
            if (cb.TryGetProperty("message", out var msg))
            {
                if (msg.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var cid)) chatId = cid.GetInt64();
                if (msg.TryGetProperty("message_id", out var mid)) messageId = mid.GetInt64();
            }

            int sep = data.IndexOf('|');
            string action = sep > 0 ? data[..sep] : "";
            string process = sep > 0 ? data[(sep + 1)..] : "";
            string answer = "Неизвестная команда";
            bool handled = false;

            if (process.Length > 0 && (action == "m1" || action == "mf"))
            {
                // Кнопка могла прийти из чужого чата — игнорируем.
                if (chatId.ToString() != _chatId)
                {
                    answer = "Это не ваш чат";
                }
                else
                {
                    DateTime? until = action == "m1" ? DateTime.UtcNow.AddHours(1) : null;
                    answer = _onMute(process, until);
                    handled = true;
                }
            }

            if (cbId.Length > 0)
            {
                var ans = new Dictionary<string, object?> { ["callback_query_id"] = cbId, ["text"] = Truncate(answer, 190) };
                PostJson("answerCallbackQuery", ans).GetAwaiter().GetResult();
            }

            if (handled && chatId != 0 && messageId != 0)
            {
                var edit = new Dictionary<string, object?>
                {
                    ["chat_id"] = chatId,
                    ["message_id"] = messageId,
                    ["reply_markup"] = new Dictionary<string, object?> { ["inline_keyboard"] = Array.Empty<object[]>() }
                };
                PostJson("editMessageReplyMarkup", edit).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка обработки callback_query Telegram", ex);
        }
    }

    private async Task PostJson(string method, Dictionary<string, object?> payload)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"https://api.telegram.org/bot{_token}/{method}", content).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Log.Warn($"Telegram {method}: HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Telegram {method} не удался", ex);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _pollTask?.Wait(500); } catch { }
        _http.Dispose();
        _cts.Dispose();
    }
}
