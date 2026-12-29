# Net-Stuff – Angaben für App Store Connect (iOS/iPadOS und macOS)

Stand: 26. Dezember 2026, Version 1.1.15 (macOS Build 15, iOS Build 16) – Pakete müssen am Mac noch gebaut werden.
Beide Plattformen laufen unter **einem** App-Eintrag (gleiche Bundle-ID `at.itstuff.netstuff`), jede Plattform
hat aber eigene Versionsseite, Screenshots und Prüfung.

---

## 1. Upload (Transporter)

| Plattform | Datei |
|---|---|
| macOS | `Desktop/bin/appstore/Net-Stuff-1.1.15-15.pkg` |
| iOS/iPadOS | `iOS/bin.nosync/appstore/Net-Stuff-iOS-1.1.15-16.ipa` |

Nach dem Upload erscheint bei jedem Build in TestFlight „Fehlende Compliance“ – siehe Abschnitt 5.

---

## 2. App-Informationen (gelten für beide Plattformen)

| Feld | Wert |
|---|---|
| Name | Net-Stuff |
| Untertitel (max. 30 Zeichen) | DE: `Netzwerk-Werkzeugkasten` · EN: `Network diagnostics toolkit` |
| Primäre Kategorie | Entwickler-Tools (passt zu `LSApplicationCategoryType` am Mac) |
| Sekundäre Kategorie | Dienstprogramme |
| Inhaltsrechte | „Enthält keine Inhalte Dritter, für die Rechte erforderlich sind“ (Kartendaten © OpenStreetMap-Mitwirkende, Lizenz ODbL, in der App genannt) |
| Altersfreigabe | Fragebogen überall „Keine“ / „Nein“ → **4+**. „Uneingeschränkter Webzugriff“: **Nein** (kein Browser; die App ruft nur vom Nutzer eingegebene Adressen für Prüfungen ab) |
| Datenschutzrichtlinie-URL | https://www.it-stuff.at/datenschutzerklaerung/#apps (vorher ergänzen, siehe Abschnitt 8) |
| Support-URL | https://www.it-stuff.at/apps/support/ |
| Marketing-URL | https://www.it-stuff.at/apps/net-stuff/ |
| Copyright | 2026 iT-Stuff – Christoph Schlechta |
| Primärsprache | Deutsch (weitere: Englisch – die App enthält jetzt beide Sprachordner) |

---

## 3. App-Datenschutz („Datenschutz-Nutzungsangaben“)

Antwort: **„Nein, wir erheben keine Daten von dieser App“** → Ergebnis „Keine Daten erfasst“.

Begründung (Apples Definition von „erheben“: Daten verlassen das Gerät so, dass du oder ein Partner länger als für die
Echtzeit-Anfrage darauf zugreifen kannst):
- kein eigener Server, kein Konto, keine Analyse, keine Werbung, kein Tracking, keine Absturz-SDKs;
- Projekte, Verlauf, Einstellungen und SSH-Tresor liegen lokal bzw. im **eigenen** Cloud-Laufwerk des Nutzers;
- Anfragen an Dritte (ip-api.com, Cloudflare, OpenStreetMap, RDAP/Whois, DNS-Resolver …) gehen direkt vom Gerät, nur
  wenn der Nutzer das jeweilige Werkzeug startet, und dienen nur der Beantwortung dieser Anfrage.

Tracking: **Nein.** Das Privacy Manifest (`PrivacyInfo.xcprivacy`) in beiden Paketen sagt dasselbe.

---

## 4. Preise und Verfügbarkeit

Deine Entscheidung. **Achtung bei einer kostenpflichtigen App:** ip-api.com ist ohne Lizenz nur für nicht-kommerzielle
Nutzung erlaubt (siehe Abschnitt 9).

---

## 5. Exportkontrolle (Verschlüsselung)

Beide Pakete enthalten `ITSAppUsesNonExemptEncryption = true`. App Store Connect fragt deshalb pro Build:

1. „Welche Art von Verschlüsselungsalgorithmen verwendet deine App?“ →
   **„Standard-Verschlüsselungsalgorithmen anstelle von oder zusätzlich zur Verschlüsselung in Apples Betriebssystem“**
   (SSH-Client: SSH.NET/BouncyCastle; Passwort-Tresor: AES; SNMPv3; TLS-Prüfungen).
2. „Wird deine App im App Store in Frankreich angeboten?“ → je nach Verfügbarkeit. Bei **Ja** verlangt Apple ggf. die
   französische Deklaration (ANSSI) – dann Verfügbarkeit Frankreich vorerst abwählen oder die Deklaration einreichen.

Keine eigenen (proprietären) Algorithmen. Dies ist eine Einschätzung, keine Rechtsberatung.

---

## 6. App-Review-Informationen

| Feld | Wert |
|---|---|
| Anmeldung erforderlich | **Nein** (kein Konto, kein Login) |
| Kontakt | Christoph Schlechta · office@it-stuff.at · Telefonnummer eintragen |
| Anhang | Bildschirmaufnahme vom echten iPhone (Guideline 2.1, siehe Notizen) |

### Notizen für die Prüfung (Englisch, in „Notes“ einfügen)

```
1. SCREEN RECORDING
Recorded on a physical iPhone with the latest iOS, starting with the app launch: [LINK]
Net-Stuff has no accounts, no login, no user-generated content shared with others and no in-app purchases,
so there are no such flows to show.

2. PURPOSE AND AUDIENCE
Net-Stuff is a network diagnostics toolkit for IT technicians, network administrators and technically
interested users. It replaces many separate tools with one app: checking whether hosts and services are
reachable, finding devices on the local network, diagnosing DNS, mail and website problems, measuring
internet speed, checking the health of the device (System Check) and creating a PDF/HTML report of the
results for a customer or project.

3. HOW TO USE (no login, no sample files needed)
Every tool is in the sidebar (on iPhone: menu button). Enter a target and tap/click the start button.
- Overview (shown at launch): network interfaces, gateway and DNS servers, read from the device. "Check public IP"
  asks ipify.org and ip-api.com for the public IP address and provider; this only happens on request (or at launch if the
  user ticks "Check automatically when opened"; off by default).
- Ping: enter "apple.com" -> Start.
- Traceroute & Map: enter "apple.com" -> Start; the route is shown on a map.
- Network Scanner: Start -> lists devices on the local network with open services. Requires the Local
  Network permission; please tap "Allow" when asked.
- DNS Checker / Mail Check / SSL/TLS Checker / HTTP Header: enter "apple.com" -> Start.
- Speed test: Start -> download, upload and latency.
- System Check: "Check system" -> OS version, storage, passcode/Face ID (iOS) or Gatekeeper/firewall/updates
  (macOS), battery, network and clock. Read-only, nothing is changed.
- Exif Checker: pick a photo (system photo picker, no library access needed).
- SSH Client: optional, connects only to servers the user enters. Passwords are kept in a local vault
  protected by a master password chosen by the user. Not needed for review.
- Projects & Reports: create a project, tap "+ Add to report" in any tool, then export as PDF.
- Settings: language (German/English), appearance, optional storage in a folder of the user's own cloud
  drive (iCloud Drive, OneDrive ...) to share projects between their devices.

macOS only:
- Wi-Fi Scanner / Wi-Fi Survey: macOS only reveals Wi-Fi names (SSID/BSSID) with Location permission; the
  app asks for it and does not use or store the location itself.
- Disk Usage: analyses only folders the user selects in the standard open dialog (App Sandbox).
- The app runs fully in the App Sandbox and never requests administrator/root privileges.

4. EXTERNAL SERVICES
The app has no backend, no accounts, no analytics, no ads and no tracking. Requests go directly from the
device, and only when the user runs the corresponding tool:
- ip-api.com: approximate location of router/mail server IP addresses (Traceroute map, Email Header); provider and
  approximate location of the device's own public IP address (Overview, "Check public IP")
- api.ipify.org, api6.ipify.org: the device's public IP address (Overview, "Check public IP")
- speed.cloudflare.com: speed test
- tile.openstreetmap.org: map tiles
- rdap.org and public Whois servers (IANA, DENIC, Verisign, ARIN ...): domain/IP registration data
- standards-oui.ieee.org, wireshark.org: MAC address vendor list
- time.apple.com, pool.ntp.org: clock comparison (System Check)
- Public DNS resolvers (Cloudflare, Google, Quad9, OpenDNS, AdGuard, DNS4EU, Control D) for DNS comparison;
  DNS blocklists (Spamhaus, SpamCop, Barracuda and others) for the mail and blacklist check
- Public iPerf3 test servers, only if the user selects one
- Otherwise only hosts, websites and devices the user enters.
Optional cloud sync uses a folder in the user's own cloud drive; no server of ours is involved.
The full list is also shown in the app under Settings -> About Net-Stuff.

5. REGIONAL DIFFERENCES
None. The app works the same in all regions. The interface is available in German and English.

6. REGULATED INDUSTRY / THIRD-PARTY MATERIAL
Not applicable. Map data © OpenStreetMap contributors (attribution shown in the app).

NOTE ON PLATFORM LIMITATIONS
Some tools are not available on every device: the Wi-Fi scanner, Wi-Fi survey, website copier and disk usage are
Mac only, because iOS/iPadOS does not provide the necessary access. LLDP/CDP and the DHCP test are not offered in
the App Store version, because they would require a packet capture with root privileges. The local
network tools need the Local Network permission, which can also be enabled later in Settings -> Privacy &
Security -> Local Network -> Net-Stuff.
```

`[LINK]` durch den Link zur Bildschirmaufnahme ersetzen (oder die Aufnahme als Anhang hochladen und die Zeile anpassen).

---

## 7. Versionsseite (je Plattform)

### Werbetext (max. 170 Zeichen, jederzeit änderbar)

- DE: `Über 25 Netzwerk-Werkzeuge in einer App: Ping, Traceroute mit Karte, Netzwerkscanner, DNS-, Mail- und SSL-Checks, Speedtest, System-Check und Berichte als PDF.`
- EN: `More than 25 network tools in one app: ping, traceroute with map, network scanner, DNS, mail and SSL checks, speed test, system check and PDF reports.`

### Beschreibung – Deutsch

```
Net-Stuff ist der Netzwerk-Werkzeugkasten für IT-Techniker, Administratoren und alle, die wissen wollen, was in ihrem Netzwerk los ist. Statt zehn Einzelprogrammen und Kommandozeile: eine App, verständliche Ergebnisse, fertige Berichte.

ERREICHBARKEIT
• Ping auf mehrere Ziele parallel – mit Verlust, Jitter und Live-Verlauf
• Traceroute mit Weltkarte, Standort und Anbieter jeder Station
• Path-MTU, Port-Scanner, Speedtest und iPerf3
• Überwachung von Servern und Websites mit Benachrichtigung
• SSH-Client mit verschlüsseltem Passwort-Tresor

LOKALES NETZ
• Netzwerkscanner: Geräte mit Name, Typ und offenen Diensten
• SNMP-Browser, Wake-on-LAN, Subnetzrechner (IPv4 und IPv6)
• Mac: WLAN-Scanner mit Kanalempfehlung und WLAN-Ausleuchtung

DNS, MAIL & WEB
• DNS-Checker, Domain-Check, Resolver-Vergleich, Whois/RDAP
• Mail-Check (SPF, DKIM, DMARC, MTA-STS), E-Mail-Header-Analyse, Blacklist-Check
• SSL/TLS-Checker, HTTP-Header, CMS-Erkennung

SYSTEM
• System-Check: Zustand des Geräts auf einen Blick, mit Anleitung zur Behebung
• Exif-Checker: Metadaten und Standort in Fotos finden und entfernen
• Mac: Speicher-Checker zeigt, was den Platz belegt

PROJEKTE & BERICHTE
Messungen pro Kunde oder Standort sammeln und als PDF- oder HTML-Bericht mit eigenem Logo weitergeben. Auf Wunsch über das eigene Cloud-Laufwerk auf allen Geräten gleich.

DATENSCHUTZ
Kein Konto, keine Werbung, kein Tracking. Alle Prüfungen laufen direkt vom Gerät; Daten bleiben auf dem Gerät bzw. im eigenen Cloud-Laufwerk.

Oberfläche auf Deutsch und Englisch.
```

### Beschreibung – Englisch

```
Net-Stuff is the network toolkit for IT technicians, administrators and anyone who wants to know what is going on in their network. Instead of ten separate tools and the command line: one app, clear results, ready-made reports.

REACHABILITY
• Ping several targets in parallel – with loss, jitter and live chart
• Traceroute with world map, location and provider of every hop
• Path MTU, port scanner, speed test and iPerf3
• Monitoring of servers and websites with notifications
• SSH client with encrypted password vault

LOCAL NETWORK
• Network scanner: devices with name, type and open services
• SNMP browser, Wake-on-LAN, subnet calculator (IPv4 and IPv6)
• Mac: Wi-Fi scanner with channel recommendation and Wi-Fi survey

DNS, MAIL & WEB
• DNS checker, domain check, resolver comparison, Whois/RDAP
• Mail check (SPF, DKIM, DMARC, MTA-STS), email header analysis, blacklist check
• SSL/TLS checker, HTTP headers, CMS detection

SYSTEM
• System Check: the state of your device at a glance, with instructions to fix problems
• Exif checker: find and remove metadata and location in photos
• Mac: disk usage shows what takes up the space

PROJECTS & REPORTS
Collect measurements per customer or site and share them as a PDF or HTML report with your own logo. Optionally the same on all devices via your own cloud drive.

PRIVACY
No account, no ads, no tracking. All checks run directly from your device; data stays on the device or in your own cloud drive.

Interface in German and English.
```

### Schlüsselwörter (max. 100 Zeichen, mit Komma, ohne Leerzeichen)

- DE: `ping,traceroute,netzwerk,scanner,dns,wlan,ssl,portscan,whois,speedtest,snmp,ssh,subnetz,mail,ip`
- EN: `ping,traceroute,network,scanner,dns,wifi,ssl,port,whois,speedtest,snmp,ssh,subnet,mail,ip,admin`

### Neuerungen in dieser Version

- DE: `Mehr Schutz vor Datenverlust: Beschädigte Dateien werden aus einer Sicherung wiederhergestellt. Die öffentliche IP wird nur noch auf Knopfdruck abgefragt. Mac: Menüleiste mit allen Werkzeugen und schnellerer Start. System-Check für Mac und iPhone/iPad: prüft Betriebssystem-Version, Speicherplatz, Sicherheit (Gerätecode, Face ID, Gatekeeper, Firewall), Updates und Akku – jeweils mit Anleitung zur Behebung. Berechtigungsabfragen jetzt auf Deutsch und Englisch.`
- EN: `Better protection against data loss: damaged files are restored from a backup. The public IP is only checked on request. Mac: menu bar with all tools and faster start. System Check for Mac and iPhone/iPad: checks OS version, storage, security (passcode, Face ID, Gatekeeper, firewall), updates and battery – each with instructions to fix. Permission prompts now in German and English.`

### Screenshots (Pflichtgrößen)

| Gerät | Größe (Hochformat) |
|---|---|
| iPhone 6,9" | 1320 × 2868 oder 1290 × 2796 |
| iPad 13" | 2064 × 2752 oder 2048 × 2732 |
| Mac | 2880 × 1800, 2560 × 1600, 1440 × 900 oder 1280 × 800 |

Nur Funktionen zeigen, die es auf der jeweiligen Plattform gibt (also am Mac **kein** LLDP/CDP oder DHCP-Test,
auf iOS keinen WLAN-Scanner). Keine Windows-Screenshots verwenden.

---

## 8. Datenschutzerklärung – nötige Ergänzung

**Erledigt am 4.12.2026** (Abschnitt 10 angepasst, 10.6 neu). **Offen seit 1.1.15:** In 10.6 bei ip-api.com ergänzen, dass die
Übersicht auf Knopfdruck auch Provider und ungefähren Standort des eigenen Anschlusses abfragt (Text unten ist schon angepasst). Ursprünglicher Stand: Abschnitt 10 nannte nur Microsoft Store und **Mac** App Store und
nicht die Anfragen an externe Dienste. Apple verlangt (Guideline 5.1.1), dass die Richtlinie sagt, welche Daten an
wen gehen. Vorschlag:

- Überschrift 10: „Apps im Microsoft Store und im App Store von Apple (Mac, iPhone, iPad)“
- in 10.1 „Mac App Store“ → „App Store (Mac, iPhone, iPad)“
- in 10.2 „über Ihren eigenen iCloud- bzw. Microsoft-Account“ → „über einen Ordner in Ihrem eigenen Cloud-Speicher
  (z. B. iCloud Drive, OneDrive, Dropbox, Google Drive)“
- neuer Abschnitt:

> **10.6 Net-Stuff: Verbindungen zu externen Diensten**
> Net-Stuff ist ein Netzwerk-Diagnosewerkzeug. Wenn Sie ein Werkzeug starten, verbindet sich die App direkt von
> Ihrem Gerät mit den dafür nötigen Diensten; dabei sehen diese Ihre IP-Adresse und die geprüfte Adresse. Wir
> erhalten diese Daten nicht. Verwendet werden: ip-api.com (ungefährer Standort von IP-Adressen für Traceroute und
> E-Mail-Header, in der Übersicht auf Knopfdruck auch Provider und ungefährer Standort Ihres eigenen Anschlusses),
> api.ipify.org (eigene öffentliche IP-Adresse, auf Knopfdruck), speed.cloudflare.com (Speedtest),
> tile.openstreetmap.org (Kartenkacheln), rdap.org und öffentliche Whois-Server (Domain- und IP-Registrierung),
> standards-oui.ieee.org und wireshark.org (Herstellerliste für MAC-Adressen), time.windows.com, time.apple.com und
> pool.ntp.org (Uhrzeitvergleich), öffentliche DNS-Resolver und DNS-Blacklists (DNS- und Mail-Prüfung) sowie
> öffentliche iPerf3-Server, wenn Sie einen auswählen. Darüber hinaus verbindet sich die App nur mit den Hosts,
> Websites und Geräten, die Sie selbst eingeben. Passwörter für den SSH-Client werden verschlüsselt in einem
> Tresor gespeichert, der nur mit Ihrem Master-Passwort geöffnet werden kann. Es gibt keine Update-Prüfung, keine
> Nutzungsstatistik und kein Tracking.

---

## 9. Bekannte Punkte, die keine Ablehnung auslösen sollten, aber wichtig sind

1. **ip-api.com Lizenz:** kostenlos nur für nicht-kommerzielle Nutzung und nur per HTTP. Ist Net-Stuff kostenpflichtig
   oder wird es beruflich genutzt, braucht es eine Pro-Lizenz (dann auch HTTPS) oder einen anderen Dienst.
2. **iOS – Multicast-Berechtigung:** Wake-on-LAN an die Broadcast-Adresse und UPnP/SSDP-Abfragen brauchen von Apple
   die Berechtigung `com.apple.developer.networking.multicast` (Antrag im Developer-Portal). Ohne sie können diese
   Teile auf iPhone/iPad fehlschlagen. Für die Prüfung nicht nötig, aber ein Prüfer könnte Wake-on-LAN testen.
3. **Mac App Store – keine MAC-Adressen über ARP:** Die Sandbox sperrt die ARP- und Routingtabelle. Der
   Netzwerkscanner findet Geräte, MAC-Adressen kommen dort nur über die Router-Abfrage oder Geräte-APIs.
4. **Mac App Store – Root-Rechte:** LLDP/CDP und DHCP-Test sind in der Store-Version ausgeblendet (Guideline 2.4.5).
5. **Privacy Manifest:** beide Pakete enthalten `PrivacyInfo.xcprivacy` (Dateizeitstempel C617.1/3B52.1, am Mac
   zusätzlich DDA9.1; Speicherplatz 85F4.1/E174.1; Systemlaufzeit 35F9.1; UserDefaults CA92.1). Auf iOS zeigt der
   System-Check deshalb die Betriebszeit nicht an.
