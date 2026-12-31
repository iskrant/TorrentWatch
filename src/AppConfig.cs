namespace TorrentWatch;

public sealed class AppConfig
{
    /// <summary>Версия схемы конфига. 0 — старый файл без версии (нужна миграция).</summary>
    public int ConfigVersion { get; set; }

    public TelegramConfig Telegram { get; set; } = new();
    public DetectionConfig Detection { get; set; } = new();
    public List<MuteEntry> Muted { get; set; } = new();
    public bool ToastEnabled { get; set; } = true;
}

public sealed class TelegramConfig
{
    /// <summary>Слать уведомления в Telegram (когда заданы токен и chatId).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Токен бота от @BotFather. Пусто — токен берётся из SecretsFile.</summary>
    public string BotToken { get; set; } = "";

    /// <summary>ID чата получателя. Пусто — берётся из SecretsFile.</summary>
    public string ChatId { get; set; } = "";

    /// <summary>
    /// Необязательный внешний файл секретов (плоский YAML вида `key: value`) — чтобы не хранить
    /// токен в config.json. Из него читаются ключи BotTokenKey и ChatIdKey.
    /// </summary>
    public string SecretsFile { get; set; } = "";

    /// <summary>Имя ключа токена в SecretsFile.</summary>
    public string BotTokenKey { get; set; } = "telegram_bot_token";

    /// <summary>Имя ключа chatId в SecretsFile.</summary>
    public string ChatIdKey { get; set; } = "telegram_chat_id";
}

public sealed class DetectionConfig
{
    /// <summary>Окно наблюдения за пирами, секунды.</summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>Период пересчёта признаков, мс.</summary>
    public int EvalIntervalMs { get; set; } = 2000;

    /// <summary>
    /// Как часто повторять уведомление, пока трафик сохраняется, секунды.
    /// 60 = раз в минуту.
    /// </summary>
    public int RepeatNotifySeconds { get; set; } = 60;

    /// <summary>Порог срабатывания (очки эвристик).</summary>
    public int Threshold { get; set; } = 60;

    /// <summary>Сколько подряд замеров подряд должно быть выше порога.</summary>
    public int SustainedChecks { get; set; } = 2;

    /// <summary>Известные торрент-клиенты: алерт почти сразу, как только появились пиры.</summary>
    public string[] KnownTorrentProcesses { get; set; } =
    [
        "qbittorrent.exe", "picotorrent.exe", "utorrent.exe", "bittorrent.exe", "bitcomet.exe",
        "deluge.exe", "transmission-qt.exe", "transmission-daemon.exe", "tixati.exe", "halite.exe",
        "rtorrent.exe", "aria2c.exe", "qbittorrent-nox.exe"
    ];

    /// <summary>Служебные процессы, которые не считаются источником трафика.</summary>
    public string[] IgnoredProcesses { get; set; } =
    [
        "torrentwatch.exe", "system", "idle", "registry", "memcompression", "secure system",
        "svchost.exe", "happ.exe", "happd.exe", "xray.exe", "sing-box.exe", "tun2proxy.exe"
    ];
}

public sealed class MuteEntry
{
    /// <summary>Имя процесса в нижнем регистре, например qbittorrent.exe.</summary>
    public string Process { get; set; } = "";

    /// <summary>UTC-время окончания заглушения; null — навсегда.</summary>
    public DateTime? UntilUtc { get; set; }
}

public static class ConfigStore
{
    public const int CurrentVersion = 3;

    /// <summary>
    /// Каталог данных. По умолчанию %LOCALAPPDATA%\TorrentWatch; переменная TORRENTWATCH_DATA_DIR
    /// позволяет переопределить его (портативный режим и тесты).
    /// </summary>
    public static string ConfigDir
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable("TORRENTWATCH_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorrentWatch");
        }
    }

    public static string ConfigPath => Path.Combine(ConfigDir, "config.json");

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static AppConfig Load()
    {
        AppConfig? cfg = null;
        bool corrupt = false;
        try
        {
            if (File.Exists(ConfigPath))
            {
                cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOptions);
            }
        }
        catch (Exception ex)
        {
            corrupt = true;
            Log.Error("Не удалось прочитать конфиг, используются значения по умолчанию", ex);
            try { File.Copy(ConfigPath, ConfigPath + ".broken", overwrite: true); } catch { }
        }

        bool fresh = cfg is null;
        cfg ??= new AppConfig();
        int oldVersion = cfg.ConfigVersion;
        Normalize(cfg);

        // Миграция старых конфигов (до версии 2): повтор раз в минуту, Telegram включён.
        if (oldVersion < 2)
        {
            cfg.Detection.RepeatNotifySeconds = 60;
            cfg.Telegram.Enabled = true;
            Log.Info("Конфиг обновлён: repeatNotifySeconds=60, Telegram включён");
        }

        if (oldVersion < CurrentVersion)
        {
            cfg.ConfigVersion = CurrentVersion;
            Save(cfg);
        }
        else if (fresh || corrupt)
        {
            Save(cfg);
        }

        return cfg;
    }

    public static void Save(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(cfg, JsonOptions));
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось сохранить конфиг", ex);
        }
    }

    private static void Normalize(AppConfig cfg)
    {
        cfg.Telegram ??= new TelegramConfig();
        cfg.Detection ??= new DetectionConfig();
        cfg.Muted ??= new List<MuteEntry>();
        cfg.Telegram.BotToken ??= "";
        cfg.Telegram.ChatId ??= "";
        cfg.Telegram.SecretsFile ??= "";
        if (string.IsNullOrWhiteSpace(cfg.Telegram.BotTokenKey)) cfg.Telegram.BotTokenKey = "telegram_bot_token";
        if (string.IsNullOrWhiteSpace(cfg.Telegram.ChatIdKey)) cfg.Telegram.ChatIdKey = "telegram_chat_id";
        cfg.Detection.WindowSeconds = Math.Clamp(cfg.Detection.WindowSeconds, 10, 600);
        cfg.Detection.EvalIntervalMs = Math.Clamp(cfg.Detection.EvalIntervalMs, 500, 30000);
        cfg.Detection.RepeatNotifySeconds = Math.Clamp(cfg.Detection.RepeatNotifySeconds, 10, 86400);
        cfg.Detection.Threshold = Math.Clamp(cfg.Detection.Threshold, 10, 1000);
        cfg.Detection.SustainedChecks = Math.Clamp(cfg.Detection.SustainedChecks, 1, 20);
        cfg.Detection.KnownTorrentProcesses ??= [];
        cfg.Detection.IgnoredProcesses ??= [];
    }
}
