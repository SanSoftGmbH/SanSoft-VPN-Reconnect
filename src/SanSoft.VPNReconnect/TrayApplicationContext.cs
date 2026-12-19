using SanSoft.VPNReconnect.UI;

namespace SanSoft.VPNReconnect;

/// <summary>Tray-Icon mit Menü; verbindet Monitor, Benachrichtigungen, Protokoll und Einstellungen.</summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly LogBuffer _log = new();
    private readonly VpnMonitor _monitor;
    private readonly NotifyIcon _tray;
    private readonly Dictionary<VpnState, Icon> _icons = TrayIcons.CreateAll();
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pauseItem;
    private AppSettings _settings;
    private LogForm? _logForm;
    private SetupWizardForm? _settingsForm;

    public TrayApplicationContext()
    {
        _log.Info($"{AppInfo.Name} {Application.ProductVersion} gestartet.");
        _settings = AppSettings.Load(_log);

        _monitor = new VpnMonitor(_log);
        _monitor.StatusChanged += OnStatusChanged;
        _monitor.Notification += ToastForm.ShowToast;

        _statusItem = new ToolStripMenuItem("Wird gestartet …") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Überwachung pausieren", null, (_, _) => TogglePause());
        var logItem = new ToolStripMenuItem("Protokoll anzeigen …", null, (_, _) => ShowLog());
        logItem.Font = new Font(logItem.Font, FontStyle.Bold);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Jetzt neu verbinden", null, (_, _) => _monitor.ReconnectNow()));
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(logItem);
        menu.Items.Add(new ToolStripMenuItem("Einrichtungsassistent …", null, (_, _) => ShowSettings()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Beenden", null, (_, _) => ExitThread()));

        _tray = new NotifyIcon
        {
            Icon = _icons[VpnState.Starting],
            Text = AppInfo.Name,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowStatusToast(); };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowLog(); };

        _monitor.Start(_settings);

        // Erster Start: Einrichtungsassistent öffnen, solange noch nichts gespeichert wurde
        if (_settings.ShowWizardOnFirstStart && !AppSettings.UserSettingsExist)
        {
            _log.Info("Erster Start – Einrichtungsassistent wird geöffnet.");
            SynchronizationContext.Current?.Post(_ => ShowSettings(), null);
        }
    }

    private void OnStatusChanged(MonitorStatus status)
    {
        _tray.Icon = _icons[status.State];
        var tip = $"{AppInfo.Name}\n{status.VpnName ?? "VPN"}: {StateText(status.State)}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
        _statusItem.Text = $"{status.VpnName ?? "VPN"}: {status.Detail}";
        _statusItem.Image?.Dispose();
        _statusItem.Image = _icons[status.State].ToBitmap();
    }

    private void ShowStatusToast()
    {
        var s = _monitor.Status;
        var kind = s.State switch
        {
            VpnState.Connected => ToastKind.Success,
            VpnState.Reconnecting => ToastKind.Warning,
            VpnState.Error or VpnState.Disconnected => ToastKind.Error,
            _ => ToastKind.Info,
        };
        var lines = new List<string> { s.Detail };
        if (s.ConnectedSince is { } since) lines.Add($"Verbunden seit {since:dd.MM. HH:mm}");
        if (s.Reconnects > 0) lines.Add($"Neuverbindungen seit Programmstart: {s.Reconnects}");
        ToastForm.ShowToast(kind, $"{s.VpnName ?? "VPN"}: {StateText(s.State)}", string.Join("\n", lines));
    }

    private void TogglePause()
    {
        _monitor.Paused = !_monitor.Paused;
        _pauseItem.Checked = _monitor.Paused;
    }

    private void ShowLog()
    {
        if (_logForm is { IsDisposed: false })
        {
            if (_logForm.WindowState == FormWindowState.Minimized) _logForm.WindowState = FormWindowState.Normal;
            _logForm.Activate();
            return;
        }
        _logForm = new LogForm(_log, AppIcon.Get());
        _logForm.FormClosed += (_, _) => _logForm = null;
        _logForm.Show();
        _logForm.Activate();
    }

    private void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SetupWizardForm(_settings, SafeAutostartState(), AppIcon.Get());
        try
        {
            if (_settingsForm.ShowDialog() != DialogResult.OK) return;

            _settings = _settingsForm.Result;
            try
            {
                _settings.Save();
                _log.Info($"Einstellungen gespeichert: {AppSettings.UserSettingsPath}");
            }
            catch (Exception ex)
            {
                _log.Error($"Einstellungen konnten nicht gespeichert werden: {ex.Message}");
            }

            try
            {
                if (_settingsForm.AutostartEnabled != SafeAutostartState())
                {
                    Autostart.Set(_settingsForm.AutostartEnabled);
                    _log.Info(_settingsForm.AutostartEnabled ? "Autostart eingeschaltet." : "Autostart ausgeschaltet.");
                }
            }
            catch (Exception ex)
            {
                _log.Error($"Autostart konnte nicht geändert werden: {ex.Message}");
            }

            _monitor.Start(_settings);
        }
        finally
        {
            _settingsForm.Dispose();
            _settingsForm = null;
        }
    }

    private bool SafeAutostartState()
    {
        try { return Autostart.IsEnabled; }
        catch { return false; }
    }

    private static string StateText(VpnState state) => state switch
    {
        VpnState.Connected => "verbunden",
        VpnState.Reconnecting => "wird neu verbunden",
        VpnState.Disconnected => "getrennt",
        VpnState.Error => "Fehler",
        VpnState.Paused => "pausiert",
        _ => "wird gestartet",
    };

    protected override void ExitThreadCore()
    {
        _monitor.Dispose();
        _logForm?.Close();
        _tray.Visible = false;
        _tray.Dispose();
        base.ExitThreadCore();
    }
}
