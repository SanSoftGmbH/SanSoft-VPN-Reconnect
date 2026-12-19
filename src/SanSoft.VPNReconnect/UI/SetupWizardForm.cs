using System.Net;
using System.Net.Sockets;

namespace SanSoft.VPNReconnect.UI;

/// <summary>
/// Einrichtungsassistent: führt in vier Schritten durch alle Einstellungen.
/// 1. VPN-Verbindung  2. Prüfziel (mit Test)  3. Prüfung und Neuverbindung  4. Allgemein + Zusammenfassung
/// Übernommen wird erst mit „Fertig stellen“.
/// </summary>
internal sealed class SetupWizardForm : Form
{
    private sealed record Page(string Title, string Description, Control Content);

    private readonly AppSettings _original;
    private readonly List<Page> _pages = new();
    private int _index = -1;

    private readonly Label _headerTitle;
    private readonly Label _headerText;
    private readonly Label _headerStep;
    private readonly Panel _pageHost;
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _finish;

    // Schritt 1: VPN
    private readonly RadioButton _vpnAuto;
    private readonly RadioButton _vpnFixed;
    private readonly ListView _vpnList;

    // Schritt 2: Prüfziel
    private readonly TextBox _target;
    private readonly Button _testTarget;
    private readonly Label _testResult;

    // Schritt 3: Prüfung
    private readonly NumericUpDown _interval;
    private readonly NumericUpDown _pings;
    private readonly NumericUpDown _timeout;
    private readonly NumericUpDown _reconnectWait;
    private readonly NumericUpDown _maxBackoff;
    private readonly TextBox _internetProbes;
    private readonly Label _detection;
    private readonly CheckBox _reconnectDisconnected;

    // Schritt 4: Allgemein
    private readonly CheckBox _notify;
    private readonly CheckBox _autostart;
    private readonly CheckBox _wizardOnStart;
    private readonly TextBox _summary;

    public AppSettings Result { get; private set; }
    public bool AutostartEnabled => _autostart.Checked;

    public SetupWizardForm(AppSettings current, bool autostartEnabled, Icon icon)
    {
        _original = current;
        Result = current.Clone();

        Text = $"{AppInfo.Name} – Einrichtungsassistent";
        Icon = icon;
        Font = SystemFonts.MessageBoxFont ?? Font;
        // FixedSingle statt FixedDialog: FixedDialog blendet das Fenster-Icon in der Titelleiste aus
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(LogicalToDeviceUnits(640), LogicalToDeviceUnits(520));

        // ---- Kopfbereich ----
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = SystemColors.Window,
            Padding = new Padding(LogicalToDeviceUnits(16), LogicalToDeviceUnits(12), LogicalToDeviceUnits(16), LogicalToDeviceUnits(12)),
            ColumnCount = 2,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _headerTitle = new Label { AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 3, FontStyle.Bold) };
        _headerStep = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Right | AnchorStyles.Top };
        _headerText = new Label { AutoSize = true, MaximumSize = new Size(LogicalToDeviceUnits(600), 0), Margin = new Padding(0, LogicalToDeviceUnits(4), 0, 0) };
        header.Controls.Add(_headerTitle, 0, 0);
        header.Controls.Add(_headerStep, 1, 0);
        header.Controls.Add(_headerText, 0, 1);
        header.SetColumnSpan(_headerText, 2);
        var headerLine = new Label { Dock = DockStyle.Top, Height = 1, BorderStyle = BorderStyle.Fixed3D };

        // ---- Fußbereich: links „Standardwerte“, rechts die Navigation ----
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ColumnCount = 2,
            Padding = new Padding(LogicalToDeviceUnits(10)),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var reset = new Button { Text = "Standardwerte", AutoSize = true, MinimumSize = ButtonSize(), Anchor = AnchorStyles.Left };
        reset.Click += (_, _) => ResetToDefaults();
        var navigation = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = ButtonSize() };
        _finish = new Button { Text = "Fertig stellen", AutoSize = true, MinimumSize = ButtonSize() };
        _next = new Button { Text = "Weiter >", AutoSize = true, MinimumSize = ButtonSize() };
        _back = new Button { Text = "< Zurück", AutoSize = true, MinimumSize = ButtonSize() };
        cancel.Margin = new Padding(LogicalToDeviceUnits(12), 3, 0, 3);
        navigation.Controls.AddRange(new Control[] { _back, _next, _finish, cancel });
        footer.Controls.Add(reset, 0, 0);
        footer.Controls.Add(navigation, 1, 0);
        var footerLine = new Label { Dock = DockStyle.Bottom, Height = 1, BorderStyle = BorderStyle.Fixed3D };

        _pageHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(LogicalToDeviceUnits(16)) };

        Controls.Add(_pageHost);
        Controls.Add(footerLine);
        Controls.Add(footer);
        Controls.Add(headerLine);
        Controls.Add(header);
        CancelButton = cancel;

        _back.Click += (_, _) => ShowPage(_index - 1);
        _next.Click += (_, _) => { if (ValidatePage()) ShowPage(_index + 1); };
        _finish.Click += (_, _) => Finish();

        // ---- Schritt 1: VPN-Verbindung ----
        _vpnAuto = new RadioButton { Text = "Automatisch erkennen", AutoSize = true };
        _vpnFixed = new RadioButton { Text = "Diese VPN-Verbindung verwenden:", AutoSize = true };
        _vpnList = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Dock = DockStyle.Fill,
        };
        _vpnList.Columns.Add("Name", LogicalToDeviceUnits(170));
        _vpnList.Columns.Add("Server", LogicalToDeviceUnits(170));
        _vpnList.Columns.Add("Protokoll", LogicalToDeviceUnits(90));
        _vpnList.Columns.Add("Status", LogicalToDeviceUnits(110));
        _vpnList.SelectedIndexChanged += (_, _) => { if (!_filling && _vpnList.SelectedItems.Count > 0) _vpnFixed.Checked = true; };
        _vpnList.DoubleClick += (_, _) => { if (ValidatePage()) ShowPage(_index + 1); };
        var refresh = new Button { Text = "Aktualisieren", AutoSize = true };
        refresh.Click += (_, _) => FillVpnList(SelectedVpnName() ?? _original.VpnName);

        var page1 = Stack(
            _vpnAuto,
            Hint("Nimmt die einzige vorhandene VPN-Verbindung, sonst die gerade verbundene. Empfohlen, wenn die Verbindung nicht auf allen Arbeitsplätzen gleich heißt."),
            _vpnFixed);
        page1.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page1.Controls.Add(_vpnList);
        page1.Controls.Add(refresh);
        refresh.Anchor = AnchorStyles.Left;
        _pages.Add(new Page("VPN-Verbindung",
            "Welche Windows-VPN-Verbindung soll überwacht und bei Bedarf neu aufgebaut werden?", page1));

        // ---- Schritt 2: Prüfziel ----
        _target = new TextBox { Width = LogicalToDeviceUnits(300), PlaceholderText = "leer = DNS-Server der VPN-Verbindung" };
        _testTarget = new Button { Text = "Testen", AutoSize = true, Margin = new Padding(LogicalToDeviceUnits(8), 0, 0, 0) };
        _testTarget.Click += async (_, _) => await TestTargetAsync();
        _testResult = new Label { AutoSize = true, MaximumSize = new Size(LogicalToDeviceUnits(590), 0), Margin = new Padding(0, LogicalToDeviceUnits(8), 0, LogicalToDeviceUnits(8)) };
        var useDns = new LinkLabel { Text = "DNS-Server der VPN-Verbindung eintragen", AutoSize = true };
        useDns.LinkClicked += (_, _) => UseDnsServer();
        var targetRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        targetRow.Controls.Add(_target);
        targetRow.Controls.Add(_testTarget);

        _pages.Add(new Page("Prüfziel",
            "Ein Rechner hinter dem VPN, der regelmäßig angepingt wird. Antwortet er nicht mehr, gilt die Verbindung als hängend.",
            Stack(
                new Label { Text = "IP-Adresse oder Name:", AutoSize = true },
                targetRow,
                _testResult,
                useDns,
                Hint("Am besten die Telefonanlage – es geht ja darum, ob das Telefon funktioniert. " +
                     "Das Ziel muss nur über das VPN erreichbar sein und Ping beantworten."),
                Hint("Schutz vor Fehlalarm: Ein Prüfziel, das seit dem Start noch nie geantwortet hat, führt nie zum Trennen. " +
                     "Dann wird nur der Verbindungsstatus geprüft."))));

        // ---- Schritt 3: Prüfung und Neuverbindung ----
        _interval = Number(250, 60000);
        _interval.Increment = 250;
        _pings = Number(1, 30);
        _timeout = Number(200, 10000);
        _timeout.Increment = 100;
        _reconnectWait = Number(5, 120);
        _maxBackoff = Number(5, 3600);
        _maxBackoff.Increment = 5;
        _internetProbes = new TextBox { Width = LogicalToDeviceUnits(200), PlaceholderText = "leer = nicht prüfen" };
        _reconnectDisconnected = new CheckBox { Text = "Getrennte Verbindung automatisch wieder aufbauen", AutoSize = true };
        _detection = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, LogicalToDeviceUnits(6), 0, LogicalToDeviceUnits(6)) };
        foreach (var n in new[] { _interval, _pings, _timeout }) n.ValueChanged += (_, _) => UpdateDetection();

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 3 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AddNumberRow(grid, "Prüftakt:", _interval, "ms – ein Ping auf das Prüfziel pro Takt");
        AddNumberRow(grid, "Aussetzer-Toleranz:", _pings, "verlorene Pings in Folge bis zum Ausfall");
        AddNumberRow(grid, "Ping-Timeout:", _timeout, "ms je Ping");
        AddNumberRow(grid, "Wartezeit nach Neuverbindung:", _reconnectWait, "s, bis das Prüfziel antworten muss");
        AddNumberRow(grid, "Längster Abstand bei Fehlern:", _maxBackoff, "s – Versuche: 1, 2, 3, 5, 10 … s");
        // Das Textfeld ist breiter als die Zahlenfelder: über Spalte 2 und 3 legen,
        // sonst wird Spalte 2 so breit, dass die Erklärungen rechts abgeschnitten werden.
        var probesRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _internetProbes.Margin = new Padding(0, 3, 10, 3);
        probesRow.Controls.Add(_internetProbes);
        probesRow.Controls.Add(new Label { Text = "vor dem Neuverbinden prüfen", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 6, 0, 0) });
        grid.Controls.Add(new Label { Text = "Internet-Prüfziele:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
        grid.Controls.Add(probesRow);
        grid.SetColumnSpan(probesRow, 2);

        var defaults = new LinkLabel { Text = "Empfohlene Werte für Telefonie wiederherstellen", AutoSize = true };
        defaults.LinkClicked += (_, _) => ApplyTimings(new AppSettings());

        var page3 = Stack(grid, _detection, defaults, _reconnectDisconnected,
            Hint("Kurze Aussetzer unterhalb der Toleranz werden überbrückt, ohne neu zu verbinden. " +
                 "Bei einem Ausfall wartet die App, bis eines der Internet-Prüfziele antwortet, und verbindet dann sofort neu – " +
                 "hat sich der Tunnel bis dahin selbst erholt, bleibt die Verbindung unangetastet."),
            Hint("Ohne Haken baut die App ein absichtlich getrenntes VPN nicht wieder auf, sondern meldet nur „getrennt“."));
        _pages.Add(new Page("Prüfung und Neuverbindung",
            "Wie schnell ein Ausfall erkannt und die Verbindung wiederhergestellt wird. Für Telefonie gilt: so kurz wie möglich.",
            page3));

        // ---- Schritt 4: Allgemein ----
        _notify = new CheckBox { Text = "Benachrichtigungen unten rechts anzeigen", AutoSize = true };
        _autostart = new CheckBox { Text = "Beim Anmelden an Windows starten", AutoSize = true };
        _wizardOnStart = new CheckBox { Text = "Diesen Assistenten beim ersten Start anzeigen", AutoSize = true };
        _summary = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
        };
        var page4 = Stack(_notify, _autostart, _wizardOnStart,
            new Label { Text = "Zusammenfassung:", AutoSize = true, Margin = new Padding(0, LogicalToDeviceUnits(10), 0, LogicalToDeviceUnits(4)) });
        page4.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page4.Controls.Add(_summary);
        _notify.CheckedChanged += (_, _) => UpdateSummary();
        _autostart.CheckedChanged += (_, _) => UpdateSummary();
        _pages.Add(new Page("Allgemein",
            "Benachrichtigungen und Autostart. Mit „Fertig stellen“ werden die Einstellungen gespeichert und sofort übernommen.", page4));

        // ---- Werte übernehmen ----
        ApplyValues(current);
        _autostart.Checked = autostartEnabled;

        ShowPage(0);
    }

    /// <summary>Füllt alle Felder (außer Autostart) mit den Werten aus <paramref name="s"/>.</summary>
    private void ApplyValues(AppSettings s)
    {
        FillVpnList(s.VpnName);
        _vpnAuto.Checked = s.VpnName.Length == 0;
        _vpnFixed.Checked = s.VpnName.Length > 0;
        _target.Text = s.TargetHost;
        ApplyTimings(s);
        _reconnectDisconnected.Checked = s.ReconnectWhenDisconnected;
        _notify.Checked = s.ShowNotifications;
        _wizardOnStart.Checked = s.ShowWizardOnFirstStart;
    }

    /// <summary>Setzt alle Felder auf die Standardwerte zurück; gespeichert wird erst mit „Fertig stellen“.</summary>
    private void ResetToDefaults()
    {
        var source = File.Exists(AppSettings.DefaultSettingsPath)
            ? "die vom Administrator vorgegebenen Standardwerte (appsettings.json)"
            : "die eingebauten Standardwerte";
        var answer = MessageBox.Show(this,
            $"Alle Einstellungen in diesem Assistenten auf {source} zurücksetzen?{Environment.NewLine}{Environment.NewLine}" +
            "Der Autostart bleibt unverändert. Gespeichert wird erst mit „Fertig stellen“.",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        ApplyValues(AppSettings.LoadDefaults());
        SetTestResult(null, "Mit „Testen“ prüfen, ob das Ziel jetzt antwortet.");
        if (_index == _pages.Count - 1) UpdateSummary();
    }

    // ---------------------------------------------------------------- Navigation

    private void ShowPage(int index)
    {
        if (index < 0 || index >= _pages.Count) return;
        _index = index;
        var page = _pages[index];
        _pageHost.SuspendLayout();
        _pageHost.Controls.Clear();
        page.Content.Dock = DockStyle.Fill;
        _pageHost.Controls.Add(page.Content);
        _pageHost.ResumeLayout();

        _headerTitle.Text = page.Title;
        _headerText.Text = page.Description;
        _headerStep.Text = $"Schritt {index + 1} von {_pages.Count}";
        _back.Enabled = index > 0;
        _next.Enabled = index < _pages.Count - 1;
        AcceptButton = index < _pages.Count - 1 ? _next : _finish;

        if (index == _pages.Count - 1) UpdateSummary();
        if (index == 1 && _testResult.Text.Length == 0) _testResult.Text = "Mit „Testen“ prüfen, ob das Ziel jetzt antwortet.";
    }

    private bool ValidatePage()
    {
        if (_index == 0 && _vpnFixed.Checked && _vpnList.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "Bitte eine VPN-Verbindung auswählen oder „Automatisch erkennen“ wählen.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        return true;
    }

    private void Finish()
    {
        if (!ValidatePage()) return;
        if (_vpnFixed.Checked && SelectedVpnName() is null)
        {
            ShowPage(0);
            ValidatePage();
            return;
        }
        Result = BuildResult();
        DialogResult = DialogResult.OK;
    }

    private AppSettings BuildResult()
    {
        var r = _original.Clone();
        r.VpnName = _vpnFixed.Checked ? SelectedVpnName() ?? "" : "";
        r.TargetHost = _target.Text.Trim();
        r.CheckIntervalMs = (int)_interval.Value;
        r.FailureThreshold = (int)_pings.Value;
        r.PingTimeoutMs = (int)_timeout.Value;
        r.InternetProbeHosts = _internetProbes.Text.Trim();
        r.ReconnectWaitSeconds = (int)_reconnectWait.Value;
        r.MaxBackoffSeconds = (int)_maxBackoff.Value;
        r.ReconnectWhenDisconnected = _reconnectDisconnected.Checked;
        r.ShowNotifications = _notify.Checked;
        r.ShowWizardOnFirstStart = _wizardOnStart.Checked;
        r.Normalize();
        return r;
    }

    private void UpdateSummary()
    {
        var r = BuildResult();
        var lines = new[]
        {
            $"VPN-Verbindung:        {(r.VpnName.Length > 0 ? r.VpnName : "automatisch erkennen")}",
            $"Prüfziel:              {(r.TargetHost.Length > 0 ? r.TargetHost : "DNS-Server der VPN-Verbindung")}",
            $"Prüftakt:              ein Ping alle {r.CheckIntervalMs} ms (Timeout {r.PingTimeoutMs} ms)",
            $"Ausfall erkannt nach:  {r.FailureThreshold} verlorenen Pings, ≈ {r.EstimatedDetectionSeconds():0.#} s",
            $"Internet-Prüfziele:    {(r.InternetProbeHosts.Length > 0 ? r.InternetProbeHosts : "keine (sofort wiederholt verbinden)")}",
            $"Nach Neuverbindung:    bis zu {r.ReconnectWaitSeconds} s auf das Prüfziel warten",
            $"Bei Fehlern:           Abstand bis höchstens {r.MaxBackoffSeconds} s",
            $"Getrenntes VPN:        {(r.ReconnectWhenDisconnected ? "automatisch wieder aufbauen" : "nur melden")}",
            $"Benachrichtigungen:    {(r.ShowNotifications ? "ein" : "aus")}",
            $"Autostart:             {(_autostart.Checked ? "ein" : "aus")}",
            "",
            $"Gespeichert wird in: {AppSettings.UserSettingsPath}",
        };
        _summary.Text = string.Join(Environment.NewLine, lines);
    }

    // ---------------------------------------------------------------- Schritt 3

    private void ApplyTimings(AppSettings s)
    {
        _interval.Value = Math.Clamp(s.CheckIntervalMs, 250, 60000);
        _pings.Value = Math.Clamp(s.FailureThreshold, 1, 30);
        _timeout.Value = Math.Clamp(s.PingTimeoutMs, 200, 10000);
        _reconnectWait.Value = Math.Clamp(s.ReconnectWaitSeconds, 5, 120);
        _maxBackoff.Value = Math.Clamp(s.MaxBackoffSeconds, 5, 3600);
        _internetProbes.Text = s.InternetProbeHosts;
        UpdateDetection();
    }

    private void UpdateDetection()
    {
        var seconds = (double)_pings.Value * (double)Math.Max(_interval.Value, _timeout.Value) / 1000.0;
        _detection.Text = $"→ Ein Ausfall wird nach etwa {seconds:0.#} s erkannt.";
        _detection.ForeColor = seconds <= 5 ? TrayIcons.Green : seconds <= 15 ? TrayIcons.Orange : TrayIcons.Red;
    }

    // ---------------------------------------------------------------- Schritt 1

    private bool _filling;

    private void FillVpnList(string selectName)
    {
        _filling = true;
        try { FillVpnListCore(selectName); }
        finally { _filling = false; }
    }

    private void FillVpnListCore(string selectName)
    {
        // Liste zuerst vollständig aufbauen und erst dann in die ListView übernehmen:
        // Zwischen BeginUpdate/EndUpdate puffert WinForms neue Einträge, ein Durchsuchen
        // von Items findet sie dort nicht (führte zu doppelten Einträgen „nicht gefunden“).
        var items = new List<ListViewItem>();
        foreach (var e in VpnController.GetEntries())
        {
            bool up = VpnController.IsInterfaceUp(e.Name);
            var item = new ListViewItem(new[]
            {
                e.Name + (e.AllUsers ? " (alle Benutzer)" : ""),
                e.Server,
                e.Protocol,
                up ? "verbunden" : "getrennt",
            }) { Tag = e.Name };
            if (up) item.ForeColor = TrayIcons.Green;
            items.Add(item);
        }

        bool IsSelected(ListViewItem i) => string.Equals(i.Tag as string, selectName, StringComparison.OrdinalIgnoreCase);

        if (selectName.Length > 0 && !items.Any(IsSelected))
        {
            items.Add(new ListViewItem(new[] { selectName, "", "", "nicht gefunden" })
            {
                Tag = selectName,
                ForeColor = TrayIcons.Red,
            });
        }

        _vpnList.BeginUpdate();
        _vpnList.Items.Clear();
        _vpnList.Items.AddRange(items.ToArray());
        _vpnList.EndUpdate();

        var selected = items.FirstOrDefault(IsSelected);
        if (selected is not null)
        {
            selected.Selected = true;
            selected.Focused = true;
            selected.EnsureVisible();
        }
    }

    private string? SelectedVpnName() =>
        _vpnList.SelectedItems.Count > 0 ? _vpnList.SelectedItems[0].Tag as string : null;

    /// <summary>Die VPN-Verbindung, für die Schritt 2 testet: gewählt, sonst die verbundene bzw. einzige.</summary>
    private string? EffectiveVpnName()
    {
        if (_vpnFixed.Checked) return SelectedVpnName();
        var entries = VpnController.GetEntries();
        return entries.FirstOrDefault(e => VpnController.IsInterfaceUp(e.Name))?.Name
               ?? (entries.Count == 1 ? entries[0].Name : null);
    }

    // ---------------------------------------------------------------- Schritt 2

    private void UseDnsServer()
    {
        var vpn = EffectiveVpnName();
        var dns = vpn is null ? null : VpnController.GetVpnDnsServer(vpn);
        if (dns is null)
        {
            SetTestResult(false, "Kein DNS-Server gefunden – die VPN-Verbindung muss dafür verbunden sein.");
            return;
        }
        _target.Text = dns;
        SetTestResult(null, $"DNS-Server von „{vpn}“ eingetragen: {dns}. Mit „Testen“ prüfen, ob er auf Ping antwortet.");
    }

    private async Task TestTargetAsync()
    {
        var host = _target.Text.Trim();
        if (host.Length == 0)
        {
            var vpn = EffectiveVpnName();
            host = vpn is null ? "" : VpnController.GetVpnDnsServer(vpn) ?? "";
            if (host.Length == 0)
            {
                SetTestResult(false, "Kein Prüfziel eingetragen, und die VPN-Verbindung liefert gerade keinen DNS-Server (nicht verbunden?).");
                return;
            }
        }

        _testTarget.Enabled = false;
        UseWaitCursor = true;
        SetTestResult(null, $"Teste {host} …");
        try
        {
            IPAddress? address;
            if (!IPAddress.TryParse(host, out address))
            {
                try
                {
                    var all = await Dns.GetHostAddressesAsync(host);
                    address = all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault();
                }
                catch (SocketException)
                {
                    address = null;
                }
                if (address is null)
                {
                    SetTestResult(false, $"„{host}“ lässt sich nicht auflösen. Ist das VPN verbunden und der Name richtig? " +
                                         "Alternativ die IP-Adresse eintragen.");
                    return;
                }
            }

            long? best = null;
            int ok = 0;
            const int count = 4;
            for (int i = 0; i < count; i++)
            {
                var rtt = await VpnController.PingAsync(address.ToString(), (int)_timeout.Value);
                if (rtt is not null) { ok++; best = best is null ? rtt : Math.Min(best.Value, rtt.Value); }
            }

            var name = address.ToString() == host ? host : $"{host} ({address})";
            if (ok > 0)
                SetTestResult(true, $"{name} antwortet: {ok} von {count} Pings, beste Antwortzeit {best} ms.");
            else
                SetTestResult(false, $"{name} antwortet nicht auf Ping ({count} Versuche). Mögliche Ursachen: VPN nicht verbunden, " +
                                     "Ping am Ziel gesperrt oder keine Route durchs VPN zu diesem Netz.");
        }
        finally
        {
            UseWaitCursor = false;
            _testTarget.Enabled = true;
        }
    }

    private void SetTestResult(bool? success, string text)
    {
        _testResult.Text = (success switch { true => "✓ ", false => "✗ ", _ => "" }) + text;
        _testResult.ForeColor = success switch
        {
            true => TrayIcons.Green,
            false => TrayIcons.Red,
            _ => SystemColors.ControlText,
        };
    }

    // ---------------------------------------------------------------- Hilfen

    private Size ButtonSize() => new(LogicalToDeviceUnits(88), 0);

    private TableLayoutPanel Stack(params Control[] controls)
    {
        var t = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var c in controls)
        {
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c);
        }
        return t;
    }

    private Label Hint(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(LogicalToDeviceUnits(590), 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(LogicalToDeviceUnits(18), 0, 0, LogicalToDeviceUnits(8)),
    };

    private NumericUpDown Number(int min, int max) => new()
    {
        Minimum = min,
        Maximum = max,
        Width = LogicalToDeviceUnits(80),
        TextAlign = HorizontalAlignment.Right,
    };

    private void AddNumberRow(TableLayoutPanel grid, string label, Control input, string hint)
    {
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
        input.Margin = new Padding(0, 3, 10, 3);
        grid.Controls.Add(input);
        // Breite begrenzen: zu lange Erklärungen umbrechen statt rechts abgeschnitten zu werden
        grid.Controls.Add(new Label
        {
            Text = hint,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = SystemColors.GrayText,
            MaximumSize = new Size(LogicalToDeviceUnits(300), 0),
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Seiten, die gerade nicht angezeigt werden, hängen nicht am Formular
            foreach (var page in _pages)
                if (page.Content.Parent is null) page.Content.Dispose();
        }
        base.Dispose(disposing);
    }
}
