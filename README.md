# SanSoft VPN-Reconnect

Tray-Anwendung (C#, .NET 10, WinForms), die eine **Windows-VPN-Verbindung** überwacht und sie bei Ausfall oder Hängen automatisch trennt und neu aufbaut. Gedacht für Arbeitsplätze, deren Telefonie über das VPN läuft.

## Funktionsweise

Ausgelegt auf Telefonie: Ein Ausfall soll so kurz sein, dass ein laufendes VoIP-Gespräch z. B. die tägliche Zwangstrennung des Internet-Anschlusses übersteht.

**Normalbetrieb** – ein Ping pro Sekunde (`CheckIntervalMs`) auf das **Prüfziel** (am besten die Telefonanlage; leer = DNS-Server der VPN-Verbindung):

- Welche VPN-Verbindung: eingestellt, oder automatisch die einzige vorhandene bzw. die gerade verbundene (aus `rasphone.pbk`).
- Verbunden laut Windows: über den Netzwerkadapter der VPN-Verbindung.
- **Aussetzer-Toleranz:** Einzelne verlorene Pings werden überbrückt; erst `FailureThreshold` (Standard 3) in Folge gelten als Ausfall – Erkennung nach ≈ 3 s.
- **Schutz vor Fehlalarm:** Ein Prüfziel zählt erst, wenn es seit dem Start mindestens einmal geantwortet hat. Antwortet es nie (Ping gesperrt, nicht auflösbar, keine Route durchs VPN), wird **nie** getrennt – nur der Verbindungsstatus wird geprüft.
- Jede Netzwerkänderung in Windows (Adapter weg/da, neue Adresse) weckt die Prüfung **sofort** auf. Meldet Windows das VPN als getrennt, wird ohne Wartezeit neu verbunden.

**Ausfall** – Wiederherstellung:

1. Hat sich der Tunnel inzwischen selbst erholt (Prüfziel antwortet wieder)? Dann **nicht** neu verbinden – ein Neuaufbau würde ein laufendes Gespräch eher gefährden.
2. Ist das Internet weg (keines der `InternetProbeHosts`, Standard `1.1.1.1, 8.8.8.8`, antwortet), wird im Halbsekundentakt gewartet statt sinnlos zu wählen. Sobald es zurück ist, geht es sofort weiter. Die Internet-Prüfziele werden nur während eines Ausfalls angepingt; leer = nicht prüfen.
3. Trennen (`rasdial /DISCONNECT`), 0,5 s warten, neu verbinden über die **RAS-API** (`RasGetEntryDialParams` + `RasGetEapUserData` → `RasDial`) mit den in Windows gespeicherten Anmeldedaten. Danach wird bis zu `ReconnectWaitSeconds` (15 s) im 0,3-s-Takt auf das Prüfziel gewartet.
4. Fehlgeschlagene Versuche werden erst schnell, dann seltener wiederholt: 1, 2, 3, 5, 10, 20, 30, 60 s (höchstens `MaxBackoffSeconds`).

Jeder Ausfall wird mit seiner Dauer protokolliert und gemeldet („Ausfall: 0,7 s“). Gemessen: VPN per `rasdial /DISCONNECT` getrennt → nach 0,2 s erkannt, nach 0,5 s wieder verbunden.

Warum nicht einfach `rasdial <Name>` zum Verbinden? Bei IKEv2 mit **EAP** (z. B. EAP-MSCHAPv2 zur FortiGate) kann `rasdial.exe` die gespeicherten EAP-Anmeldedaten nicht verwenden und bricht mit Fehler 703 ab – obwohl die Verbindung über die Taskleiste ohne Passworteingabe klappt. Die App holt sich die EAP-Daten wie die Taskleiste selbst. (Hinweis für P/Invoke: `ras.h` packt alle Strukturen mit 4 Byte.)
**Voraussetzung:** Die Anmeldedaten der VPN-Verbindung müssen in Windows gespeichert sein – also so, dass sich das VPN über die Taskleiste ohne Passworteingabe verbinden lässt. Sonst meldet die App Fehler 691 bzw. 703.

### Split-Tunneling und Routen

Windows übernimmt bei IKEv2 mit Split-Tunneling die Routen der FortiGate nicht, sondern setzt nur die Klassennetz-Route der Tunnel-IP (z. B. `172.30.0.0/16`). Interne Netze wie `10.0.0.0/24` sind dann über das VPN **nicht** erreichbar, bis die Route am Profil hinterlegt ist:

```powershell
Add-VpnConnectionRoute -ConnectionName "WoW-VPN" -DestinationPrefix 10.0.0.0/24
```

Das Prüfziel muss über eine dieser Routen erreichbar sein.

## Bedienung

| Element | Bedeutung |
|---|---|
| Tray-Icon grün ✓ | verbunden, Prüfziel antwortet |
| orange ••• | wird gerade neu verbunden |
| rot ✕ | getrennt / Neuverbindung fehlgeschlagen / keine VPN-Verbindung gefunden |
| grau ‖ | Überwachung pausiert |
| Linksklick | Status als Benachrichtigung |
| Doppelklick | Protokoll |
| Rechtsklick | Menü: Status, Jetzt neu verbinden, Pausieren, Protokoll, Einrichtungsassistent, Beenden |

Benachrichtigungen unten rechts sind ein eigenes Fenster (kein Windows-Toast). Sie nehmen keinen Fokus, bleiben stehen, solange die Maus darauf ist, und schließen sich per Klick. Eine neue Benachrichtigung ersetzt die vorige. Angezeigt werden: *Verbindung unterbrochen*, *neu verbunden* und *Neuverbindung fehlgeschlagen* (beim 1. und dann bei jedem 5. Fehlschlag).

Das Protokoll liegt nur im Arbeitsspeicher (die letzten 1000 Einträge) und kann in die Zwischenablage kopiert werden.

## Einstellungen

Alle Einstellungen lassen sich über den **Einrichtungsassistenten** setzen (Tray-Menü → *Einrichtungsassistent …*). Beim ersten Start öffnet er sich automatisch, solange der Benutzer noch nichts gespeichert hat (`ShowWizardOnFirstStart`).

| Schritt | Inhalt |
|---|---|
| 1. VPN-Verbindung | „Automatisch erkennen“ oder eine Verbindung aus der Liste (Name, Server, Protokoll, Status) |
| 2. Prüfziel | IP oder Name, Knopf **Testen** (Namensauflösung + Pings), DNS-Server des VPN übernehmen |
| 3. Prüfung und Neuverbindung | Prüftakt, Aussetzer-Toleranz, Ping-Timeout, Wartezeit nach Neuverbindung, längster Abstand bei Fehlern, Internet-Prüfziele, getrenntes VPN wieder aufbauen; zeigt live, nach wie vielen Sekunden ein Ausfall erkannt wird; Link „Empfohlene Werte für Telefonie“ |
| 4. Allgemein | Benachrichtigungen, Autostart, Assistent beim ersten Start, Zusammenfassung |

Übernommen wird erst mit *Fertig stellen*; die Überwachung startet dann sofort mit den neuen Werten.

Der Knopf **Standardwerte** (unten links, auf jeder Seite) setzt nach Rückfrage alle Felder auf die Standardwerte zurück: die aus `appsettings.json` neben der EXE, falls vorhanden, sonst die eingebauten. Der Autostart bleibt unverändert; gespeichert wird auch hier erst mit *Fertig stellen*.

- `appsettings.json` neben der EXE: Standardwerte für alle Arbeitsplätze (vom Administrator verteilt, Kommentare erlaubt).
- `%APPDATA%\SanSoft\VPNReconnect\settings.json`: wird mit „Fertig stellen“ im Assistenten geschrieben und **hat Vorrang** vor `appsettings.json`.
- Autostart: Haken im Assistenten (Schritt 4) (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, keine Adminrechte nötig).

Für einen einheitlichen Rollout `VpnName` leer lassen (automatische Erkennung) und `TargetHost` auf die IP der Telefonanlage setzen.

## Bauen und verteilen

```powershell
dotnet build -c Release
```

```powershell
dotnet publish src\SanSoft.VPNReconnect -c Release -r win-x64 --self-contained false -o publish
```

Benötigt auf den Arbeitsplätzen die **.NET 10 Desktop Runtime**. Ohne Runtime: `--self-contained true -p:PublishSingleFile=true` (größere EXE).

### GitHub Actions

Der Workflow [`.github/workflows/build.yml`](.github/workflows/build.yml) baut bei jedem Push und Pull Request auf `main` (oder von Hand unter *Actions → Build → Run workflow*) und stellt zwei Downloads bereit:

| Artefakt | Inhalt |
|---|---|
| `SanSoft.VPNReconnect-win-x64` | framework-abhängig, klein; braucht die .NET 10 Desktop Runtime |
| `SanSoft.VPNReconnect-win-x64-selfcontained` | eine einzelne komprimierte EXE (≈ 50 MB), läuft ohne installierte Runtime |

Beide enthalten die `appsettings.json` mit den Standardwerten.

**Release erstellen:** `<Version>` in der `.csproj` anheben, committen und einen Tag `v<Version>` pushen:

```powershell
git tag v1.0.1
```

```powershell
git push origin v1.0.1
```

Der Workflow baut dann mit dieser Versionsnummer und legt unter *Releases* ein Release mit beiden Varianten als ZIP an (`SanSoft.VPNReconnect-<Version>-win-x64.zip` und `…-win-x64-selfcontained.zip`), samt automatisch erzeugten Änderungsnotizen. Tags mit Bindestrich (z. B. `v1.1.0-beta1`) werden als Vorabversion markiert.

## Testen

1. **Normalbetrieb:** VPN verbinden, App starten → Icon grün, im Protokoll „in Ordnung, … antwortet“.
2. **Abbruch:** `rasdial "<VPN-Name>" /disconnect` → spätestens nach einem Intervall orange, dann grün und Benachrichtigung „VPN neu verbunden“.
3. **Hängendes VPN** (der wichtige Fall – Windows meldet weiter „verbunden“). In einer **Administrator**-PowerShell den Verkehr zum Prüfziel sperren:
   ```powershell
   New-NetFirewallRule -DisplayName "VPN-Test Block" -Direction Outbound -RemoteAddress <PBX-IP> -Action Block
   ```
   Die App muss „antwortet nicht – Verbindung hängt“ melden und neu verbinden. Weil die Sperre noch aktiv ist, schlägt der Reconnect fehl („antwortet nach 15 s nicht“), und der Abstand wächst. Danach die Regel entfernen:
   ```powershell
   Remove-NetFirewallRule -DisplayName "VPN-Test Block"
   ```
   Beim nächsten Versuch muss die Verbindung wieder grün werden.
4. **Kein Internet:** WLAN/LAN trennen → rot, Fehler 868/809 im Protokoll. Netz wieder verbinden → automatisch grün.
5. **Telefon:** nach einem Reconnect einen Testanruf machen und prüfen, ob sich das Telefon von selbst wieder an der Anlage anmeldet.
6. **Mehrere VPN-Verbindungen:** mit automatischer Erkennung und keiner verbundenen Verbindung muss die App rot melden und zur Auswahl in den Einstellungen auffordern.
