using System.IO;
using System.Windows.Threading;
using Sak.Core.Correlation;
using Sak.Core.Ipc;
using Wpf.Ui.Controls;

namespace Sak.UI.Services;

/// <summary>
/// Уведомления о чувствительных зонах (AGT-06): пока идут сессии, раз в 5 с спрашивает службу
/// о срабатываниях правил и показывает новые всплывающим сообщением. Каждое сообщение называет
/// событие: объект, действие, процесс, время, команду агента.
/// </summary>
public sealed class AlertNotifier(ServiceMonitor service, SnackbarPresenter presenter)
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly HashSet<string> _shown = [];
    private bool _polling;

    public void Start()
    {
        _timer.Tick += (_, _) => _ = PollAsync();
        _timer.Start();
    }

    private async Task PollAsync()
    {
        if (_polling || service.Status is not { ActiveSessions: > 0 })
        {
            return;
        }

        _polling = true;
        try
        {
            var sessions = (await service.Client.SendAsync("alerts.active").ConfigureAwait(true)).Read<List<SessionAlerts>>();
            foreach (var session in sessions)
            {
                foreach (var alert in session.Alerts.Where(a => _shown.Add($"{session.SessionId}|{a.Key}")))
                {
                    Show(session, alert);
                }
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or InvalidDataException or System.Text.Json.JsonException)
        {
            // Служба не ответила — попробуем в следующий раз.
        }
        finally
        {
            _polling = false;
        }
    }

    private void Show(SessionAlerts session, SensitiveAlert alert)
    {
        var critical = alert.Severity == AlertSeverity.Critical;
        var snackbar = new Snackbar(presenter)
        {
            Title = $"{(critical ? "Критично" : "Внимание")}: {alert.Title} — сессия «{session.Command}»",
            Content = SensitiveRules.Describe(alert),
            Appearance = critical ? Wpf.Ui.Controls.ControlAppearance.Danger : Wpf.Ui.Controls.ControlAppearance.Caution,
            Icon = new SymbolIcon(critical ? SymbolRegular.ShieldError24 : SymbolRegular.Warning24),
            Timeout = TimeSpan.FromSeconds(critical ? 15 : 8),
        };
        snackbar.Show();
    }
}
