namespace TorrentWatch;

public enum AlertSource
{
    Etw,
    Polling
}

public sealed class AlertInfo
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTime Time { get; init; } = DateTime.Now;
    public required string ProcessName { get; init; }
    public required string ProcessPath { get; init; }
    public int Pid { get; init; }
    public int Score { get; init; }
    public int Threshold { get; init; }
    public int DistinctIps { get; init; }
    public int DistinctSubnets { get; init; }
    public int TotalPeers { get; init; }
    public int NonStandardPeers { get; init; }
    public int BtPortPeers { get; init; }
    public int UdpPeers { get; init; }
    public int MaxIpsOnLocalPort { get; init; }
    public int MaxIpsOnLocalPortNumber { get; init; }
    public long OutBytes { get; init; }
    public long InBytes { get; init; }
    public bool BytesKnown { get; init; }
    public AlertSource Source { get; init; }
    public int WindowSeconds { get; init; }
    public required IReadOnlyList<string> Reasons { get; init; }
    public required IReadOnlyList<string> SamplePeers { get; init; }

    public string FormatBytes()
    {
        if (!BytesKnown) return "нет данных (режим без администратора)";
        return $"↑ {FormatSize(OutBytes)}, ↓ {FormatSize(InBytes)}";
    }

    public static string FormatSize(long bytes)
    {
        double v = bytes;
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.0} {units[i]}";
    }

    public string SourceTitle => Source == AlertSource.Etw ? "ETW (все интерфейсы)" : "опрос таблицы TCP (без администратора)";

    public string ToPlainText()
    {
        var lines = new List<string>
        {
            $"Процесс: {ProcessName} (PID {Pid})",
            $"Путь: {ProcessPath}",
            $"Оценка: {Score} (порог {Threshold}), окно {WindowSeconds} с",
            $"Пиры: {TotalPeers} связей, {DistinctIps} IP в {DistinctSubnets} подсетях",
            $"Нестандартные порты: {NonStandardPeers}; порты BitTorrent: {BtPortPeers}; UDP: {UdpPeers}",
            $"Макс. пиров на один локальный порт: {MaxIpsOnLocalPort}" + (MaxIpsOnLocalPort > 0 ? $" (порт {MaxIpsOnLocalPortNumber})" : ""),
            $"Трафик: {FormatBytes()}",
            $"Источник данных: {SourceTitle}",
            $"Время: {Time:yyyy-MM-dd HH:mm:ss}",
            "",
            "Причины:"
        };
        foreach (var r in Reasons) lines.Add($"  • {r}");
        if (SamplePeers.Count > 0)
        {
            lines.Add("");
            lines.Add("Примеры пиров: " + string.Join(", ", SamplePeers));
        }
        return string.Join(Environment.NewLine, lines);
    }
}
