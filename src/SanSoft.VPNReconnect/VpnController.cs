using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace SanSoft.VPNReconnect;

/// <summary>Eine in Windows eingerichtete VPN-Verbindung (Eintrag im Telefonbuch rasphone.pbk).</summary>
public sealed record VpnEntry(string Name, string PhonebookPath, bool AllUsers, string Server = "", string Protocol = "")
{
    public override string ToString() => AllUsers ? $"{Name} (alle Benutzer)" : Name;
}

public sealed record RasdialResult(int ExitCode, string Output)
{
    public bool Success => ExitCode == 0;

    /// <summary>Kurzer, lesbarer Fehlertext für Protokoll und Benachrichtigung.</summary>
    public string Describe()
    {
        var known = ExitCode switch
        {
            -1 => "rasdial hat nicht rechtzeitig geantwortet",
            623 => "VPN-Eintrag nicht gefunden",
            628 or 629 => "Verbindung vom Server getrennt",
            691 => "Anmeldedaten abgelehnt bzw. nicht gespeichert",
            703 => "Anmeldedaten nicht gespeichert – bitte einmal über die Taskleiste verbinden und speichern",
            720 or 812 => "Anmeldung vom Server abgelehnt (Richtlinie)",
            800 => "VPN-Server nicht erreichbar",
            809 => "VPN-Server antwortet nicht (Firewall/NAT, UDP 500/4500)",
            868 => "Servername nicht auflösbar (DNS / keine Internetverbindung)",
            13801 => "IKE: Zertifikat des Servers ungültig",
            13806 => "IKE: kein gültiges Computerzertifikat",
            13843 or 13868 => "IKE: Richtlinien passen nicht zusammen",
            _ => null,
        };
        var lastLine = Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                             .LastOrDefault(l => !l.StartsWith("Weitere Hilfe", StringComparison.OrdinalIgnoreCase)
                                              && !l.StartsWith("For more help", StringComparison.OrdinalIgnoreCase));
        var text = known ?? lastLine ?? "unbekannter Fehler";
        return $"Fehler {ExitCode}: {text}";
    }
}

/// <summary>Zugriff auf die Windows-VPN-Verbindungen: auflisten, Status, verbinden, trennen, Ping.</summary>
public static class VpnController
{
    private static IEnumerable<(string Path, bool AllUsers)> Phonebooks()
    {
        yield return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Network\Connections\Pbk\rasphone.pbk"), false);
        yield return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Microsoft\Network\Connections\Pbk\rasphone.pbk"), true);
    }

    /// <summary>Alle eingerichteten VPN-Verbindungen (Typ 2 im Telefonbuch).</summary>
    public static IReadOnlyList<VpnEntry> GetEntries()
    {
        var result = new List<VpnEntry>();
        foreach (var (path, allUsers) in Phonebooks())
        {
            if (!File.Exists(path)) continue;
            string? current = null;
            bool isVpn = false;
            string server = "", protocol = "";

            void Flush()
            {
                if (current is not null && isVpn &&
                    !result.Any(e => e.Name.Equals(current, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(new VpnEntry(current, path, allUsers, server, protocol));
                }
            }

            try
            {
                foreach (var raw in File.ReadLines(path))
                {
                    var line = raw.Trim();
                    if (line.Length > 2 && line[0] == '[' && line[^1] == ']')
                    {
                        Flush();
                        current = line[1..^1];
                        isVpn = false;
                        server = protocol = "";
                    }
                    else if (current is null)
                    {
                        continue;
                    }
                    else if (line.StartsWith("Type=", StringComparison.OrdinalIgnoreCase))
                    {
                        isVpn = line[5..].Trim() == "2"; // RASET_Vpn
                    }
                    else if (server.Length == 0 && line.StartsWith("PhoneNumber=", StringComparison.OrdinalIgnoreCase))
                    {
                        server = line[12..].Trim();
                    }
                    else if (line.StartsWith("VpnStrategy=", StringComparison.OrdinalIgnoreCase))
                    {
                        protocol = line[12..].Trim() switch
                        {
                            "1" or "2" => "PPTP",
                            "3" or "4" => "L2TP/IPsec",
                            "5" or "6" => "SSTP",
                            "7" or "8" => "IKEv2",
                            _ => "Automatisch",
                        };
                    }
                }
                Flush();
            }
            catch (IOException)
            {
                // Telefonbuch gerade gesperrt -> beim nächsten Durchlauf erneut
            }
        }
        return result;
    }

    /// <summary>Netzwerkadapter einer RAS-Verbindung; Windows benennt ihn nach der VPN-Verbindung.</summary>
    public static NetworkInterface? FindInterface(string vpnName) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.Name.Equals(vpnName, StringComparison.OrdinalIgnoreCase));

    public static bool IsInterfaceUp(string vpnName) =>
        FindInterface(vpnName)?.OperationalStatus == OperationalStatus.Up;

    // VPN-Verbindungen, deren Adapter schon einmal unter ihrem Namen gefunden wurde
    private static readonly HashSet<string> KnownAdapterNames = new(StringComparer.OrdinalIgnoreCase);

    static VpnController()
    {
        // rasdial gibt seine Meldungen in der OEM-Codepage aus (z. B. 850)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// Verbunden laut Windows? Über den Netzwerkadapter, der wie die VPN-Verbindung heißt.
    /// Ist er (noch) nie aufgetaucht, ersatzweise über die Liste von rasdial. Hat es ihn schon gegeben,
    /// heißt „kein Adapter“ einfach „getrennt“ – so wird bei einem Ping pro Sekunde nicht ständig rasdial gestartet.
    /// </summary>
    public static async Task<bool> IsConnectedAsync(string vpnName, CancellationToken ct)
    {
        var nic = FindInterface(vpnName);
        if (nic is not null)
        {
            lock (KnownAdapterNames) KnownAdapterNames.Add(vpnName);
            return nic.OperationalStatus == OperationalStatus.Up;
        }
        lock (KnownAdapterNames)
        {
            if (KnownAdapterNames.Contains(vpnName)) return false;
        }

        var list = await RunRasdialAsync(ct);
        return list.Output.Split('\n', StringSplitOptions.TrimEntries)
                   .Any(l => l.Equals(vpnName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Erster IPv4-DNS-Server der VPN-Verbindung (Ersatz-Prüfziel).</summary>
    public static string? GetVpnDnsServer(string vpnName)
    {
        try
        {
            return FindInterface(vpnName)?.GetIPProperties().DnsAddresses
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Verbindet über die RAS-API mit den gespeicherten Anmeldedaten (inkl. EAP).
    /// rasdial.exe scheidet hier aus: Es kann gespeicherte EAP-Daten nicht nutzen (Fehler 703).
    /// </summary>
    public static Task<RasdialResult> ConnectAsync(VpnEntry entry, CancellationToken ct) =>
        Task.Run(() => RasNative.Dial(entry), ct);

    public static Task<RasdialResult> DisconnectAsync(VpnEntry entry, CancellationToken ct) =>
        RunRasdialAsync(ct, entry.Name, "/DISCONNECT");

    /// <summary>Ping; liefert die Antwortzeit in ms oder null.</summary>
    public static async Task<long?> PingAsync(string host, int timeoutMs)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, timeoutMs);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (Exception ex) when (ex is PingException or SocketException or ArgumentException)
        {
            return null;
        }
    }

    public static async Task<RasdialResult> RunRasdialAsync(CancellationToken ct, params string[] args)
    {
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo("rasdial.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oem,
            StandardErrorEncoding = oem,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("rasdial.exe konnte nicht gestartet werden.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            return new RasdialResult(-1, "Zeitüberschreitung");
        }

        return new RasdialResult(process.ExitCode, ((await stdout) + (await stderr)).Trim());
    }
}
