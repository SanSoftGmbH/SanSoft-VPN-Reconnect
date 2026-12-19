using System.Text.Json;

namespace SanSoft.VPNReconnect;

/// <summary>
/// Einstellungen. Reihenfolge beim Laden:
/// 1. %APPDATA%\SanSoft\VPNReconnect\settings.json (vom Benutzer gespeichert)
/// 2. appsettings.json neben der EXE (vom Administrator verteilte Standardwerte)
/// 3. eingebaute Standardwerte
/// </summary>
public sealed class AppSettings
{
    /// <summary>Name der Windows-VPN-Verbindung; leer = automatisch erkennen.</summary>
    public string VpnName { get; set; } = "";

    /// <summary>Host hinter dem VPN (z. B. Telefonanlage); leer = DNS-Server der VPN-Verbindung.</summary>
    public string TargetHost { get; set; } = "";

    // Standardwerte auf Telefonie ausgelegt: ein Ausfall soll so kurz wie möglich sein,
    // damit ein laufendes VoIP-Gespräch eine kurze Internet-Unterbrechung übersteht.

    /// <summary>Abstand zwischen zwei Pings auf das Prüfziel (ms). Es wird jeweils ein einzelner Ping gesendet.</summary>
    public int CheckIntervalMs { get; set; } = 1000;

    /// <summary>So viele Pings in Folge dürfen ausbleiben, bevor die Verbindung als ausgefallen gilt.</summary>
    public int FailureThreshold { get; set; } = 3;

    public int PingTimeoutMs { get; set; } = 1000;

    /// <summary>
    /// Öffentliche Ziele (kommagetrennt), mit denen während eines Ausfalls geprüft wird, ob das Internet
    /// wieder da ist. Erst dann wird neu verbunden. Leer = nicht prüfen, sofort wiederholt verbinden.
    /// </summary>
    public string InternetProbeHosts { get; set; } = "1.1.1.1, 8.8.8.8";

    /// <summary>Wie lange nach dem Verbindungsaufbau auf das Prüfziel gewartet wird (s).</summary>
    public int ReconnectWaitSeconds { get; set; } = 15;

    /// <summary>Längster Abstand zwischen fehlgeschlagenen Verbindungsversuchen (s).</summary>
    public int MaxBackoffSeconds { get; set; } = 60;

    public bool ReconnectWhenDisconnected { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;

    /// <summary>Einrichtungsassistent beim ersten Start öffnen (solange keine Benutzereinstellungen gespeichert sind).</summary>
    public bool ShowWizardOnFirstStart { get; set; } = true;

    public static bool UserSettingsExist => File.Exists(UserSettingsPath);

    public static string UserSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SanSoft", "VPNReconnect", "settings.json");

    public static string DefaultSettingsPath => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static AppSettings Load(LogBuffer log)
    {
        foreach (var path in new[] { UserSettingsPath, DefaultSettingsPath })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
                if (settings is null) continue;
                settings.Normalize();
                log.Info($"Einstellungen geladen: {path}");
                return settings;
            }
            catch (Exception ex)
            {
                log.Error($"Einstellungen in {path} nicht lesbar: {ex.Message}");
            }
        }

        log.Info("Keine Einstellungsdatei gefunden, Standardwerte werden verwendet.");
        return new AppSettings();
    }

    /// <summary>
    /// Standardwerte ohne die Benutzereinstellungen: appsettings.json neben der EXE (vom Administrator),
    /// sonst die eingebauten Werte.
    /// </summary>
    public static AppSettings LoadDefaults()
    {
        try
        {
            if (File.Exists(DefaultSettingsPath)
                && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(DefaultSettingsPath), JsonOptions) is { } settings)
            {
                settings.Normalize();
                return settings;
            }
        }
        catch (Exception)
        {
            // Unlesbare appsettings.json wird beim Start bereits protokolliert; hier eingebaute Werte nehmen.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(Path.GetDirectoryName(UserSettingsPath)!);
        File.WriteAllText(UserSettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;

    public void Normalize()
    {
        VpnName = (VpnName ?? "").Trim();
        TargetHost = (TargetHost ?? "").Trim();
        InternetProbeHosts = (InternetProbeHosts ?? "").Trim();
        CheckIntervalMs = Math.Clamp(CheckIntervalMs, 250, 60000);
        FailureThreshold = Math.Clamp(FailureThreshold, 1, 30);
        PingTimeoutMs = Math.Clamp(PingTimeoutMs, 200, 10000);
        ReconnectWaitSeconds = Math.Clamp(ReconnectWaitSeconds, 5, 120);
        MaxBackoffSeconds = Math.Clamp(MaxBackoffSeconds, 5, 3600);
    }

    /// <summary>Die Internet-Prüfziele als Liste.</summary>
    public string[] GetInternetProbeHosts() =>
        InternetProbeHosts.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Ungefähre Zeit, bis ein Ausfall erkannt wird (s).</summary>
    public double EstimatedDetectionSeconds() =>
        FailureThreshold * Math.Max(CheckIntervalMs, PingTimeoutMs) / 1000.0;

    /// <summary>Setzt die Zeitwerte auf die für Telefonie empfohlenen Standardwerte zurück.</summary>
    public void ResetTimings()
    {
        var d = new AppSettings();
        CheckIntervalMs = d.CheckIntervalMs;
        FailureThreshold = d.FailureThreshold;
        PingTimeoutMs = d.PingTimeoutMs;
        InternetProbeHosts = d.InternetProbeHosts;
        ReconnectWaitSeconds = d.ReconnectWaitSeconds;
        MaxBackoffSeconds = d.MaxBackoffSeconds;
    }
}
