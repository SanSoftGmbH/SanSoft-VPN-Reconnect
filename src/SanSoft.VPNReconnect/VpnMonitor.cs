using System.Diagnostics;
using System.Net.NetworkInformation;

namespace SanSoft.VPNReconnect;

public enum VpnState { Starting, Connected, Reconnecting, Disconnected, Error, Paused }

public enum ToastKind { Info, Success, Warning, Error }

public sealed record MonitorStatus(
    VpnState State,
    string? VpnName,
    string? Target,
    long? RoundtripMs,
    string Detail,
    DateTime? ConnectedSince,
    int Reconnects);

/// <summary>
/// Überwacht die VPN-Verbindung – ausgelegt auf möglichst kurze Ausfälle (Telefonie):
///
/// Normalbetrieb: ein Ping je <see cref="AppSettings.CheckIntervalMs"/> auf das Prüfziel.
/// Einzelne verlorene Pings werden toleriert; erst <see cref="AppSettings.FailureThreshold"/>
/// in Folge gelten als Ausfall (Standard ≈ 3 s).
///
/// Ausfall: Solange das Internet weg ist (Internet-Prüfziele antworten nicht), wird im
/// Halbsekundentakt gewartet statt sinnlos zu wählen. Sobald es zurück ist: erst kurz schauen,
/// ob sich der Tunnel selbst erholt hat, sonst sofort trennen und neu verbinden.
/// Fehlgeschlagene Versuche werden zuerst schnell (1, 2, 3, 5 … s), dann seltener wiederholt.
/// Jede Netzwerkänderung in Windows weckt die Schleife sofort auf.
///
/// Ereignisse werden im UI-Thread ausgelöst.
/// </summary>
public sealed class VpnMonitor : IDisposable
{
    private static readonly int[] RetryDelaysSeconds = { 1, 2, 3, 5, 10, 20, 30, 60 };

    private readonly LogBuffer _log;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    private AppSettings _settings = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private TaskCompletionSource _wake = NewWake();

    private volatile bool _paused;
    private volatile bool _forceReconnect;
    private int _reconnects;
    private DateTime? _connectedSince;

    // Aussetzer-Zählung
    private int _misses;
    private Stopwatch? _outage;

    // Merker für automatische Erkennung und um das Protokoll nicht zu fluten
    private IReadOnlyList<VpnEntry> _entries = Array.Empty<VpnEntry>();
    private DateTime _entriesRead = DateTime.MinValue;
    private VpnEntry? _lastEntry;
    private string? _lastAutoTarget;
    private string? _lastProblem;

    // Ein Prüfziel zählt erst, wenn es seit dem Start mindestens einmal geantwortet hat.
    private string? _verifiedTarget;
    private string? _unverifiedWarned;

    // Internet-Prüfziele: erst wenn eines einmal geantwortet hat, wird auf sie gewartet.
    private bool _internetProbeVerified;
    private bool _internetProbeWarned;

    public VpnMonitor(LogBuffer log) => _log = log;

    public MonitorStatus Status { get; private set; } =
        new(VpnState.Starting, null, null, null, "Wird gestartet …", null, 0);

    public event Action<MonitorStatus>? StatusChanged;
    public event Action<ToastKind, string, string>? Notification;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            _log.Info(value ? "Überwachung pausiert." : "Überwachung fortgesetzt.");
            Wake();
        }
    }

    /// <summary>Startet (oder startet neu, z. B. nach geänderten Einstellungen).</summary>
    public void Start(AppSettings settings)
    {
        Stop();
        _settings = settings.Clone();
        _entriesRead = DateTime.MinValue;
        _lastEntry = null;
        _lastAutoTarget = null;
        _lastProblem = null;
        _verifiedTarget = null;
        _unverifiedWarned = null;
        _internetProbeVerified = false;
        _internetProbeWarned = false;
        _misses = 0;
        _outage = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunAsync(_settings, token));
    }

    public void Stop()
    {
        if (_cts is null) return;
        _cts.Cancel();
        Wake();
        try { _loop?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public void ReconnectNow()
    {
        _log.Info("Neuverbindung manuell angefordert.");
        _forceReconnect = true;
        Wake();
    }

    public void Dispose() => Stop();

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Wake() => Interlocked.Exchange(ref _wake, NewWake()).TrySetResult();

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Wake();

    /// <summary>Wartet, bis die Zeit um ist oder die Schleife aufgeweckt wird (Netzwerkänderung, Menü).</summary>
    private async Task SleepAsync(int milliseconds, CancellationToken ct)
    {
        if (milliseconds <= 0) return;
        var wake = _wake.Task;
        await Task.WhenAny(Task.Delay(milliseconds, ct), wake);
        ct.ThrowIfCancellationRequested();
    }

    // ================================================================ Hauptschleife

    private async Task RunAsync(AppSettings s, CancellationToken ct)
    {
        _log.Info($"Überwachung gestartet: VPN {(s.VpnName.Length > 0 ? $"'{s.VpnName}'" : "automatisch")}, " +
                  $"Prüfziel {(s.TargetHost.Length > 0 ? s.TargetHost : "DNS-Server des VPN")}, " +
                  $"Ping alle {s.CheckIntervalMs} ms, Ausfall nach {s.FailureThreshold} verlorenen Pings (≈ {s.EstimatedDetectionSeconds():0.#} s).");
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var wake = _wake.Task;
                int delayMs;
                try
                {
                    delayMs = await TickAsync(s, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.Error($"Unerwarteter Fehler: {ex.Message}");
                    SetStatus(VpnState.Error, _lastEntry?.Name, null, null, "Fehler: " + ex.Message);
                    delayMs = 5000;
                }
                if (delayMs > 0) await Task.WhenAny(Task.Delay(delayMs, ct), wake);
            }
        }
        catch (OperationCanceledException)
        {
            // beendet
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
    }

    /// <summary>Ein Prüfschritt; liefert die Wartezeit bis zum nächsten in Millisekunden.</summary>
    private async Task<int> TickAsync(AppSettings s, CancellationToken ct)
    {
        var tick = Stopwatch.StartNew();
        int Remaining() => Math.Max(0, s.CheckIntervalMs - (int)tick.ElapsedMilliseconds);

        if (_paused)
        {
            _forceReconnect = false;
            _misses = 0;
            _outage = null;
            SetStatus(VpnState.Paused, _lastEntry?.Name, null, null, "Überwachung pausiert");
            return Math.Max(s.CheckIntervalMs, 1000);
        }

        var entry = ResolveEntry(s);
        if (entry is null)
        {
            SetStatus(VpnState.Error, null, null, null, _lastProblem ?? "Keine VPN-Verbindung");
            return 5000;
        }

        if (_forceReconnect)
        {
            _forceReconnect = false;
            return await RecoverAsync(entry, s, "Neuverbindung manuell angefordert", forceDial: true, ct);
        }

        if (!await VpnController.IsConnectedAsync(entry.Name, ct))
        {
            if (!s.ReconnectWhenDisconnected)
            {
                if (Status.State != VpnState.Disconnected) _log.Info($"VPN '{entry.Name}' ist getrennt (automatischer Aufbau ausgeschaltet).");
                SetStatus(VpnState.Disconnected, entry.Name, null, null, "Getrennt (automatischer Aufbau aus)");
                return Math.Max(s.CheckIntervalMs, 1000);
            }
            return await RecoverAsync(entry, s, "Windows meldet die Verbindung als getrennt", forceDial: true, ct);
        }

        var target = ResolveTarget(s, entry);
        if (target is null)
        {
            ReportConnected(entry, null, null);
            return Remaining();
        }

        var rtt = await VpnController.PingAsync(target, s.PingTimeoutMs);
        if (rtt is not null)
        {
            if (_verifiedTarget != target)
            {
                _verifiedTarget = target;
                _log.Info($"Prüfziel {target} antwortet – ab jetzt gilt ein Ausbleiben als Ausfall.");
            }
            if (_misses > 0)
            {
                _log.Info($"Kurzer Aussetzer überbrückt: {_misses} Ping(s) verloren, {_outage?.Elapsed.TotalSeconds:0.0} s, keine Neuverbindung nötig.");
                _misses = 0;
                _outage = null;
            }
            ReportConnected(entry, target, rtt);
            return Remaining();
        }

        if (_verifiedTarget != target)
        {
            // Ziel hat seit dem Start noch nie geantwortet: falsches Ziel, Ping gesperrt
            // oder keine Route durchs VPN. Niemals deswegen trennen.
            if (_unverifiedWarned != target)
            {
                _unverifiedWarned = target;
                _log.Warn($"Prüfziel {target} hat noch nie geantwortet (Ping gesperrt, nicht auflösbar oder keine Route durchs VPN). " +
                          "Es wird nur der Verbindungsstatus geprüft – bitte ein erreichbares Prüfziel einstellen.");
            }
            ReportConnected(entry, null, null);
            return Remaining();
        }

        _misses++;
        if (_misses == 1)
        {
            _outage = Stopwatch.StartNew();
            _log.Warn($"{target} antwortet nicht – beobachte (Ausfall ab {s.FailureThreshold} verlorenen Pings).");
        }
        if (_misses < s.FailureThreshold)
        {
            SetStatus(VpnState.Connected, entry.Name, target, null,
                $"Aussetzer: {_misses} von {s.FailureThreshold} Pings verloren");
            return Remaining();
        }

        return await RecoverAsync(entry, s, $"{target} antwortet seit {_misses} Pings nicht", forceDial: false, ct);
    }

    private void ReportConnected(VpnEntry entry, string? target, long? rtt)
    {
        if (Status.State != VpnState.Connected || Status.Target != target)
        {
            _connectedSince ??= DateTime.Now;
            if (Status.State != VpnState.Connected)
            {
                _log.Info(target is null
                    ? $"VPN '{entry.Name}' verbunden (kein erreichbares Prüfziel, nur Statusprüfung)."
                    : $"VPN '{entry.Name}' in Ordnung, {target} antwortet ({rtt} ms).");
            }
        }
        _misses = 0;
        SetStatus(VpnState.Connected, entry.Name, target, rtt,
            target is null ? "Verbunden (nur Statusprüfung, kein Prüfziel erreichbar)" : $"Verbunden, {target} antwortet in {rtt} ms");
    }

    // ================================================================ Wiederherstellung

    /// <summary>
    /// Stellt die Verbindung wieder her. Läuft, bis sie steht, pausiert oder beendet wird.
    /// Liefert die Wartezeit bis zum nächsten normalen Prüfschritt.
    /// </summary>
    private async Task<int> RecoverAsync(VpnEntry entry, AppSettings s, string reason, bool forceDial, CancellationToken ct)
    {
        _outage ??= Stopwatch.StartNew();
        _connectedSince = null;
        _log.Warn($"VPN '{entry.Name}': {reason}.");
        Notify(ToastKind.Warning, "VPN-Ausfall erkannt", $"{entry.Name}: {reason}.\nVerbindung wird wiederhergestellt …");

        int attempt = 0;
        bool waitingLogged = false;

        while (!ct.IsCancellationRequested && !_paused)
        {
            // 1. Vielleicht hat sich der Tunnel selbst erholt – dann NICHT neu verbinden
            //    (ein Neuaufbau würde ein laufendes Gespräch eher gefährden).
            if (!forceDial && _verifiedTarget is not null && await VpnController.IsConnectedAsync(entry.Name, ct))
            {
                var selfRtt = await VpnController.PingAsync(_verifiedTarget, Math.Min(s.PingTimeoutMs, 500));
                if (selfRtt is not null)
                {
                    FinishRecovery(entry, _verifiedTarget, selfRtt, "Verbindung hat sich selbst erholt (ohne Neuverbindung)");
                    return s.CheckIntervalMs;
                }
            }

            // 2. Ohne Internet ist Wählen sinnlos (und blockiert lange) – auf das Internet warten.
            if (!await InternetAvailableAsync(s))
            {
                if (!waitingLogged)
                {
                    waitingLogged = true;
                    _log.Warn("Keine Internetverbindung – warte, bis sie zurück ist.");
                }
                SetStatus(VpnState.Reconnecting, entry.Name, null, null,
                    $"Warte auf Internet … (Ausfall seit {_outage!.Elapsed.TotalSeconds:0} s)");
                await SleepAsync(500, ct);
                continue;
            }
            if (waitingLogged)
            {
                _log.Info($"Internet wieder da nach {_outage!.Elapsed.TotalSeconds:0.0} s.");
                waitingLogged = false;
            }

            // 3. Trennen und neu verbinden
            attempt++;
            SetStatus(VpnState.Reconnecting, entry.Name, null, null,
                attempt == 1 ? "Wird neu verbunden …" : $"Wird neu verbunden (Versuch {attempt}) …");
            var (ok, target, rtt, error) = await ReconnectAsync(entry, s, ct);
            if (ok)
            {
                _reconnects++;
                FinishRecovery(entry, target, rtt, attempt == 1 ? "neu verbunden" : $"neu verbunden (Versuch {attempt})");
                return s.CheckIntervalMs;
            }

            int delay = RetryDelaysSeconds[Math.Min(attempt - 1, RetryDelaysSeconds.Length - 1)];
            delay = Math.Min(delay, s.MaxBackoffSeconds);
            _log.Error($"Neuverbindung fehlgeschlagen (Versuch {attempt}): {error}. Nächster Versuch in {delay} s.");
            if (attempt == 1 || attempt % 5 == 0)
                Notify(ToastKind.Error, "VPN-Neuverbindung fehlgeschlagen", $"{entry.Name}: {error}\nNächster Versuch in {delay} s.");
            SetStatus(VpnState.Error, entry.Name, null, null,
                $"Neuverbindung fehlgeschlagen ({attempt}×), nächster Versuch in {delay} s");
            forceDial = true;
            await SleepAsync(delay * 1000, ct); // eine Netzwerkänderung weckt sofort auf
        }

        return s.CheckIntervalMs;
    }

    private void FinishRecovery(VpnEntry entry, string? target, long? rtt, string how)
    {
        var seconds = _outage?.Elapsed.TotalSeconds ?? 0;
        _misses = 0;
        _outage = null;
        _connectedSince = DateTime.Now;
        var detail = target is null ? "Verbunden (nur Statusprüfung)" : $"Verbunden, {target} antwortet in {rtt} ms";
        _log.Info($"VPN '{entry.Name}' {how} – Ausfall insgesamt {seconds:0.0} s.");
        Notify(ToastKind.Success, "VPN wieder verbunden",
            $"{entry.Name}: {how}.\nAusfall: {seconds:0.0} s");
        SetStatus(VpnState.Connected, entry.Name, target, rtt, detail);
    }

    private async Task<(bool Ok, string? Target, long? Rtt, string Error)> ReconnectAsync(
        VpnEntry entry, AppSettings s, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (await VpnController.IsConnectedAsync(entry.Name, ct))
        {
            var d = await VpnController.DisconnectAsync(entry, ct);
            if (!d.Success) _log.Warn($"Trennen: {d.Describe()}");
            await Task.Delay(500, ct);
        }

        var c = await VpnController.ConnectAsync(entry, ct);
        if (!c.Success) return (false, null, null, c.Describe());
        _log.Info($"VPN '{entry.Name}' verbunden nach {sw.Elapsed.TotalSeconds:0.0} s, warte auf Prüfziel …");

        var target = ResolveTarget(s, entry);
        // Nur auf ein Ziel warten, das schon einmal geantwortet hat
        if (target is null || target != _verifiedTarget) return (true, null, null, "");

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < s.ReconnectWaitSeconds)
        {
            var rtt = await VpnController.PingAsync(target, Math.Min(s.PingTimeoutMs, 1000));
            if (rtt is not null) return (true, target, rtt, "");
            await Task.Delay(300, ct);
        }
        return (false, target, null, $"verbunden, aber {target} antwortet nach {s.ReconnectWaitSeconds} s nicht");
    }

    /// <summary>
    /// Ist das Internet erreichbar? Antwortet eines der Internet-Prüfziele, ja.
    /// Sind keine eingestellt oder hat noch nie eines geantwortet, wird nicht gewartet (true).
    /// </summary>
    private async Task<bool> InternetAvailableAsync(AppSettings s)
    {
        var hosts = s.GetInternetProbeHosts();
        if (hosts.Length == 0) return true;

        var results = await Task.WhenAll(hosts.Select(h => VpnController.PingAsync(h, 700)));
        if (results.Any(r => r is not null))
        {
            _internetProbeVerified = true;
            return true;
        }
        if (!_internetProbeVerified)
        {
            if (!_internetProbeWarned)
            {
                _internetProbeWarned = true;
                _log.Warn($"Internet-Prüfziele ({string.Join(", ", hosts)}) haben noch nie geantwortet – es wird ohne Internetprüfung neu verbunden.");
            }
            return true;
        }
        return false;
    }

    // ================================================================ Auflösung

    /// <summary>Welche VPN-Verbindung überwacht wird: eingestellt oder automatisch erkannt.</summary>
    private VpnEntry? ResolveEntry(AppSettings s)
    {
        // Telefonbuch nicht bei jedem Ping lesen
        if ((DateTime.UtcNow - _entriesRead).TotalSeconds > 15 || _entries.Count == 0)
        {
            _entries = VpnController.GetEntries();
            _entriesRead = DateTime.UtcNow;
        }
        var entries = _entries;
        VpnEntry? entry;
        string? problem = null;

        if (s.VpnName.Length > 0)
        {
            entry = entries.FirstOrDefault(e => e.Name.Equals(s.VpnName, StringComparison.OrdinalIgnoreCase));
            if (entry is null) problem = $"VPN-Verbindung '{s.VpnName}' gibt es auf diesem Rechner nicht.";
        }
        else if (entries.Count == 0)
        {
            entry = null;
            problem = "Keine Windows-VPN-Verbindung eingerichtet.";
        }
        else if (entries.Count == 1)
        {
            entry = entries[0];
        }
        else
        {
            entry = entries.FirstOrDefault(e => VpnController.IsInterfaceUp(e.Name))
                    ?? entries.FirstOrDefault(e => e.Name.Equals(_lastEntry?.Name, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                problem = $"{entries.Count} VPN-Verbindungen gefunden, keine verbunden – bitte im Assistenten eine auswählen.";
        }

        if (problem is not null && problem != _lastProblem) _log.Error(problem);
        _lastProblem = problem;

        if (entry is not null && !entry.Name.Equals(_lastEntry?.Name, StringComparison.OrdinalIgnoreCase))
        {
            _log.Info(s.VpnName.Length > 0
                ? $"Überwache VPN-Verbindung '{entry}'."
                : $"VPN-Verbindung automatisch erkannt: '{entry}'.");
        }
        if (entry is not null) _lastEntry = entry;
        return entry;
    }

    /// <summary>Prüfziel: eingestellt oder DNS-Server der VPN-Verbindung.</summary>
    private string? ResolveTarget(AppSettings s, VpnEntry entry)
    {
        if (s.TargetHost.Length > 0) return s.TargetHost;

        var dns = VpnController.GetVpnDnsServer(entry.Name);
        if (dns is not null && dns != _lastAutoTarget)
        {
            _log.Info($"Kein Prüfziel eingestellt – verwende DNS-Server der VPN-Verbindung: {dns}.");
            _lastAutoTarget = dns;
        }
        return dns ?? _lastAutoTarget;
    }

    // ================================================================ Ereignisse

    private void SetStatus(VpnState state, string? vpn, string? target, long? rtt, string detail)
    {
        var status = new MonitorStatus(state, vpn, target, rtt, detail,
            state == VpnState.Connected ? _connectedSince : null, _reconnects);
        var previous = Status;
        Status = status;
        // Bei einem Ping pro Sekunde nur melden, wenn sich etwas Sichtbares ändert
        if (previous.State == status.State && previous.Detail == status.Detail && previous.VpnName == status.VpnName)
            return;
        Post(() => StatusChanged?.Invoke(status));
    }

    private void Notify(ToastKind kind, string title, string message)
    {
        if (!_settings.ShowNotifications) return;
        Post(() => Notification?.Invoke(kind, title, message));
    }

    private void Post(Action action)
    {
        if (_ui is null) action();
        else _ui.Post(_ => action(), null);
    }
}
