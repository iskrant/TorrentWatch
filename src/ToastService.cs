using CommunityToolkit.WinUI.Notifications;

namespace TorrentWatch;

/// <summary>Тост Windows 11 (Community Toolkit compat, работает для unpackaged-приложения).</summary>
public sealed class ToastService
{
    private bool _disabled;

    public bool Show(AlertInfo alert)
    {
        // Если тосты в этой системе не захотели инициализироваться (например, запрещены политикой),
        // не пробуем каждый раз заново — TrayApp покажет обычный balloon.
        if (_disabled) return false;
        try
        {
            string second = $"{alert.ProcessName} (PID {alert.Pid}) — {alert.DistinctIps} IP, {alert.TotalPeers} связей, {alert.NonStandardPeers} нестанд. портов";
            string third = alert.Reasons.Count > 0 ? alert.Reasons[0] : "Нажмите, чтобы открыть подробности";
            new ToastContentBuilder()
                .AddText("TorrentWatch: обнаружен торрент-трафик")
                .AddText(second)
                .AddText(third)
                .SetProtocolActivation(new Uri(ProtocolRegistrar.LaunchUri))
                .Show();
            return true;
        }
        catch (Exception ex)
        {
            _disabled = true;
            Log.Error("Не удалось показать тост Windows (дальше используется balloon): " + ex);
            return false;
        }
    }
}
