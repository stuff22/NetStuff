using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Eine neue Funktion bzw. Änderung: was sie tut und wo man sie findet.</summary>
public sealed record ChangeEntry(string Title, string Text, On On = On.All);

/// <summary>
/// Plattformen, auf denen ein Eintrag erscheint. Der App Store verlangt, dass eine App nicht für andere Plattformen wirbt
/// (Guideline 2.3.10), und niemand braucht Hinweise auf Funktionen, die es auf dem eigenen Gerät nicht gibt.
/// </summary>
[Flags]
public enum On { Windows = 1, Mac = 2, Ios = 4, Apple = Mac | Ios, Desktop = Windows | Mac, All = Windows | Mac | Ios }

/// <summary>Eine Version im Changelog. Datum null = noch nicht veröffentlicht.</summary>
public sealed record ChangeVersion(string Version, DateTime? Date, string Headline, params ChangeEntry[] Entries);

/// <summary>
/// „Neues“: Changelog mit Erklärungen der neuen Funktionen. BEI JEDER NEUEN VERSION OBEN ERGÄNZEN
/// (und die Texte in Assets/lang/en.json übersetzen) – die Seite „Neues“ und der Hinweis nach einem Update lesen von hier.
/// </summary>
public static class Changelog
{
    public static readonly ChangeVersion[] Versions =
    {
        new("1.3.0", null, "Überwachung mit Verlauf und Meldungen, Befehle sprechen",
            new ChangeEntry("Überwachung: Verlauf und Ausfallliste",
                "Die Überwachung merkt sich jetzt 90 Tage lang Antwortzeiten und Ausfälle – auch über einen Neustart hinweg. Das Diagramm zeigt wahlweise 24 Stunden, 7, 30 oder 90 Tage, der Reiter „Ausfälle“ listet Beginn, Ende, Dauer und Ursache, und alles lässt sich als CSV-Datei für Excel speichern. Zeiten, in denen Net-Stuff nicht überwacht hat, zählen nicht als Ausfall. Der Verlauf bleibt auf diesem Gerät."),
            new ChangeEntry("Überwachung: Meldung per E-Mail und Webhook",
                "Im Reiter „Meldungen und Start“ legen Sie fest, wohin Ausfälle gemeldet werden: per E-Mail über Ihren eigenen Mailserver oder an einen Webhook (Microsoft Teams, Slack, Discord, ntfy oder eigene Systeme). Fallen mehrere Geräte gleichzeitig aus, kommt eine gemeinsame Meldung. Ist auch das Internet weg, sendet Net-Stuff die Meldungen nach, sobald die Verbindung wieder steht. Standardmäßig ist beides ausgeschaltet.", On.Desktop),
            new ChangeEntry("Überwachung: Meldung per E-Mail und Webhook",
                "Im Reiter „Meldungen und Start“ legen Sie fest, wohin Ausfälle gemeldet werden: per E-Mail über Ihren eigenen Mailserver oder an einen Webhook (Microsoft Teams, Slack, Discord, ntfy oder eigene Systeme). Überwacht und gemeldet wird, solange Net-Stuff im Vordergrund ist. Standardmäßig ist beides ausgeschaltet.", On.Ios),
            new ChangeEntry("Überwachung läuft im Infobereich weiter",
                "Läuft die Überwachung, zeigt ein Symbol neben der Uhr mit einem farbigen Punkt, ob alles erreichbar ist. Auf Wunsch läuft die Überwachung weiter, wenn Sie das Fenster schließen, und beginnt beim Start von Net-Stuff von selbst. Beide Häkchen finden Sie im Reiter „Meldungen und Start“.", On.Windows),
            new ChangeEntry("Überwachung läuft in der Menüleiste weiter",
                "Läuft die Überwachung, zeigt ein Symbol in der Menüleiste mit einem farbigen Punkt, ob alles erreichbar ist. Auf Wunsch läuft die Überwachung weiter, wenn Sie das Fenster schließen, und beginnt beim Start von Net-Stuff von selbst. Beide Häkchen finden Sie im Reiter „Meldungen und Start“.", On.Mac),
            new ChangeEntry("Netzwerkscanner: UniFi-Anmeldung",
                "Im Netzwerkscanner unter „UniFi-Anmeldung“ mit einem API-Schlüssel oder einem lokalen Konto anmelden: Der Scan übernimmt dann Gerätenamen, MAC-Adressen und Modelle aus Ihrer UniFi-Konsole. Net-Stuff liest nur. Die Anmeldung liegt verschlüsselt in Ihrem Windows-Konto und wird nur an genau diese Konsole gesendet.", On.Windows),
            new ChangeEntry("Sprachsteuerung (Strg+Umschalt+K)",
                "Mikrofonknopf drücken und sagen, was Sie wollen: „ping Fritzbox“, „Netzwerk scannen“, „Zertifikat it-stuff punkt at“ oder eine IP-Adresse wie „zehn punkt null punkt null punkt eins“. Net-Stuff kennt Ihre Favoriten, SSH-Hosts, überwachten Geräte und zuletzt verwendeten Adressen. Der Befehl erscheint zuerst im Eingabefeld und startet erst mit Enter. Die Erkennung läuft vollständig auf Ihrem PC.", On.Windows),
            new ChangeEntry("Sprachsteuerung: Mikrofon wählen",
                "Unter Einstellungen → Sprachsteuerung legen Sie fest, welches Mikrofon Net-Stuff verwendet – unabhängig vom Windows-Standard. „Mikrofon testen“ zeigt den Pegel, damit Sie sofort sehen, ob Ton ankommt.", On.Windows),
            new ChangeEntry("Sprachsteuerung",
                "In der Befehlszeile auf das Mikrofon tippen und sagen, was Sie wollen: „ping Fritzbox“, „Netzwerk scannen“ oder „Zertifikat it-stuff punkt at“. Der Befehl erscheint zuerst im Eingabefeld und startet erst, wenn Sie den Vorschlag antippen. Die Erkennung läuft vollständig auf Ihrem Gerät.", On.Ios)),

        new("1.2.0", new DateTime(2026, 12, 31), "Befehlszeile und Scan-Vergleich",
            new ChangeEntry("VPN & Datenschutz (System)",
                "Ein Symbol oben rechts zeigt, ob gerade ein VPN-Tunnel aktiv ist (WireGuard, OpenVPN, Mullvad, NordVPN und viele mehr). Das neue Werkzeug „VPN & Datenschutz“ zeigt auf Knopfdruck, was im Internet von Ihnen sichtbar ist (öffentliche IP, Provider, ungefährer Standort), über welchen Weg Ihre DNS-Anfragen laufen, und prüft auf DNS- und IPv6-Lecks. Externe Dienste werden nur beim Klick auf „Prüfen“ abgefragt."),
            new ChangeEntry("Befehlszeile (Strg+K, am Mac ⌘K)",
                "Kurz eintippen, was Sie wollen: „ping fritzbox“, „zertifikat it-stuff.at“ oder „netzwerk scannen“. Net-Stuff kennt Ihre Favoriten, SSH-Hosts und überwachten Geräte beim Namen. Öffnen über die Tastenkombination oder den Knopf in der Werkzeugleiste."),
            new ChangeEntry("Netzwerkscanner: Vergleich mit dem letzten Scan",
                "Nach jedem vollständigen Scan steht in der Spalte „Änderung“, welche Geräte neu sind, fehlen, wieder da sind, eine andere IP-Adresse haben oder einen neuen offenen Port. Die Scans bleiben nur auf diesem Gerät."),
            new ChangeEntry("SSH: Schnellverbindung kennt gespeicherte Hosts",
                "Der Name eines gespeicherten Hosts genügt – Net-Stuff verbindet mit der gespeicherten Anmeldung."),
            new ChangeEntry("iPhone: bessere Lesbarkeit und größere Knöpfe",
                "Ergebnisse nutzen jetzt die volle Breite, Knöpfe und Felder sind groß genug zum Tippen, und Knopfleisten brechen um statt abgeschnitten zu werden.", On.Apple),
            new ChangeEntry("Bedienung mit VoiceOver",
                "Eingabefelder, Symbolknöpfe, Diagramme und Gerätekarten haben jetzt Namen, die VoiceOver vorliest.", On.Apple)),

        new("1.1.15", null, "Schutz vor Datenverlust und Abfragen nur auf Wunsch",
            new ChangeEntry("Schutz vor Datenverlust",
                "Ist eine Datei mit Favoriten, Verlauf, Monitoren, WoL-Geräten oder SSH-Hosts beschädigt, lädt Net-Stuff jetzt die letzte Sicherung und hebt die beschädigte Datei auf, statt sie zu überschreiben. Hat das Cloud-Laufwerk eine Datei noch nicht geladen, werden Ihre Änderungen später zusammengeführt. Hinweise dazu stehen in den Einstellungen beim Speicherort."),
            new ChangeEntry("Einstellungen öffnen auch bei defekter Festplatte",
                "Antwortet ein Laufwerk nicht, blockierte es bisher die Einstellungen und den ersten Start. Net-Stuff überspringt es jetzt nach zwei Sekunden."),
            new ChangeEntry("Überwachung: Warnung bei ungültigem Zertifikat",
                "Die HTTP-Prüfung meldet jetzt, wenn das Zertifikat einer Website abgelaufen ist, nicht zum Namen passt oder nicht vertrauenswürdig ist. Selbst signierte Zertifikate im eigenen Netz werden nur angezeigt."),
            new ChangeEntry("Netzwerkscanner: Router-Kennwort nur verschlüsselt",
                "Net-Stuff erkennt zuerst den Router und sendet das Kennwort erst danach, und zwar nur über https. Bietet ein OpenWrt- oder MikroTik-Router kein https an, lässt sich die unverschlüsselte Anmeldung bei den Router-Einstellungen im Netzwerkscanner erlauben.", On.Apple),
            new ChangeEntry("Übersicht: öffentliche IP auf Knopfdruck",
                "Die Übersicht fragt die öffentliche IP-Adresse, den Provider und den ungefähren Standort nicht mehr von selbst bei externen Diensten ab, sondern über „Öffentliche IP abfragen“. Wer es wie bisher möchte, setzt das Häkchen „Beim Öffnen automatisch abfragen“."),
            new ChangeEntry("iPhone/iPad: Speicherort wechseln",
                "Rückfragen erscheinen jetzt auch auf iPhone und iPad. Damit lässt sich der Speicherort in den Einstellungen wieder auf „Nur auf diesem Gerät“ stellen, und beim ersten Start fragt Net-Stuff, wo die Daten liegen sollen.", On.Ios),
            new ChangeEntry("Mac: Menüleiste und schnellerer Start",
                "Alle Werkzeuge sind auch über die Menüleiste erreichbar, die Einstellungen mit ⌘ und Komma. Die App ist vorab kompiliert und startet dadurch schneller.", On.Mac)),

        new("1.1.14", new DateTime(2026, 12, 4), "Vorbereitung für den App Store",
            new ChangeEntry("Mac: LLDP/CDP und DHCP-Test nur außerhalb des App Store",
                "Beide brauchen am Mac einen Paketmitschnitt mit Administratorrechten. Das erlaubt Apple im Mac App Store nicht – dort sind sie ausgeblendet.", On.Mac),
            new ChangeEntry("Berechtigungen auf Deutsch und Englisch",
                "Die Erklärungen bei den Abfragen „Lokales Netzwerk“ und „Standort“ erscheinen jetzt in der Sprache des Systems.", On.Apple)),

        new("1.1.13", new DateTime(2026, 12, 4), "System-Check für Mac und iPhone/iPad",
            new ChangeEntry("System-Check (bisher PC-System-Check)",
                "Heißt jetzt System-Check und prüft auf jedem Gerät, was dort wichtig ist. Mac: macOS-Version und Support, Arbeitsspeicher, Speicherplatz, Systemintegritätsschutz, Gatekeeper, Firewall, letztes Systemupdate und Stand des Schadsoftware-Schutzes (XProtect), Akku. iPhone/iPad: iOS-Version und Support, Speicherplatz, Gerätecode, Face ID/Touch ID, Ladestand, Stromsparmodus und Temperatur – jeweils mit Anleitung zur Behebung. Was Apple Apps nicht lesen lässt (z. B. FileVault), wird nicht mehr falsch gemeldet, sondern mit dem Ort zum Nachsehen angezeigt.")),

        new("1.1.12", new DateTime(2026, 12, 3), "Empfehlungen im System-Check und diese Seite",
            new ChangeEntry("System-Check: Empfehlungen",
                "Zu jedem gefundenen Problem steht jetzt ganz oben eine konkrete Anleitung zur Behebung – mit Menüpfad oder Befehl, nach Dringlichkeit sortiert. Erkennt der Check die Ursache (z. B. einen geschädigten Intel-Prozessor), steht sie vor den Symptomen."),
            new ChangeEntry("Neues",
                "Diese Seite unter „Einstellungen“ erklärt die neuen Funktionen jeder Version. Nach einem Update öffnet sie sich einmal von selbst.")),

        new("1.1.11", new DateTime(2026, 12, 3), "System-Check und vollständiger Blacklist-Check",
            new ChangeEntry("System-Check (System)",
                "Prüft den eigenen Rechner in etwa 20 Sekunden: Windows-Version und Support, Aktivierung, Hardware, Datenträger mit Zustand und BitLocker, Virenschutz, Firewall, Secure Boot, Updates, Bluescreens und Hardwarefehler der letzten 14 Tage, Problemgeräte, Akku, Autostart, Netzwerk und Uhrzeit. Auf dem Mac: FileVault, Systemintegritätsschutz, Gatekeeper, Firewall, Akku und Absturzberichte. Es wird nur gelesen, nichts verändert.", On.Windows),
            new ChangeEntry("System-Check (System)",
                "Prüft das eigene Gerät und zeigt Probleme mit einer Anleitung zur Behebung. Es wird nur gelesen, nichts verändert.", On.Apple),
            new ChangeEntry("Blacklist-Check (DNS & Domains)",
                "Prüft eine IP-Adresse, Domain oder E-Mail-Adresse gegen rund 35 IP- und 4 Domain-Blacklists (Spamhaus, SpamCop, Barracuda, UCEPROTECT, NiX Spam, SURBL, URIBL …). Bei einer Domain werden alle Web- und Mailserver geprüft. Treffer zeigen Grund, Bedeutung und den Link zum Austragen; dazu Reverse-DNS und Provider. Abgeschaltete oder gesperrte Listen werden erkannt und führen nicht zu falschen Treffern.")),

        new("1.1.10", new DateTime(2026, 12, 1), "Cloud-Speicher und SSH-Client",
            new ChangeEntry("Cloud-Speicher (Einstellungen)",
                "Projekte, Favoriten, Verlauf, WoL-Geräte, Monitore, WLAN-Messpunkte, Firmendaten und Logo liegen jetzt im Ordner „Net-Stuff“ Ihres Cloud-Laufwerks (OneDrive, iCloud Drive, Dropbox, Google Drive) und sind damit auf allen Geräten gleich. Windows wählt das Laufwerk beim ersten Start selbst, am Mac und iPhone/iPad wählen Sie den Ordner einmal aus. Wichtig: auf allen Geräten denselben Dienst verwenden.", On.Windows),
            new ChangeEntry("Cloud-Speicher (Einstellungen)",
                "Projekte, Favoriten, Verlauf, WoL-Geräte, Monitore, WLAN-Messpunkte, Firmendaten und Logo liegen jetzt im Ordner „Net-Stuff“ Ihres Cloud-Laufwerks (OneDrive, iCloud Drive, Dropbox, Google Drive) und sind damit auf allen Geräten gleich. Sie wählen den Ordner einmal aus. Wichtig: auf allen Geräten denselben Dienst verwenden.", On.Apple),
            new ChangeEntry("SSH-Client (Erreichbarkeit)",
                "Hosts in Gruppen speichern und per Doppelklick verbinden, mehrere Sitzungen in Reitern. Passwörter und Schlüssel liegen verschlüsselt in einem Tresor mit Master-Passwort – über den Cloud-Speicher auf allen Geräten. Das Terminal kann Farben, vim, htop und mc; neue Server-Schlüssel werden vor dem ersten Verbinden bestätigt."),
            new ChangeEntry("Externe Dienste (Einstellungen)",
                "Unter „Über Net-Stuff“ steht jetzt die vollständige Liste der Dienste, die Net-Stuff anspricht – und wofür.")),

        new("1.1.9", new DateTime(2026, 11, 29), "Löschen auch aus den Aufräum-Vorschlägen",
            new ChangeEntry("Speicher-Checker: Löschen aus „Aufräumen“ und „Versionen“",
                "Vorschläge und ältere Dateiversionen lassen sich direkt löschen (Entf-Taste, Rechtsklick). Als „Nicht löschen“ markierte Einträge und die zu behaltende Version werden dabei übersprungen.", On.Desktop),
            new ChangeEntry("Schmale Bildschirme",
                "Am iPhone und in schmalen Fenstern zeigen alle Werkzeuge Karten statt breiter Tabellen.")),

        new("1.1.8", new DateTime(2026, 11, 29), "Speicher-Checker kann löschen",
            new ChangeEntry("Löschen im Speicher-Checker",
                "Markierte Ordner und Dateien wandern in den Papierkorb – mit Rückfrage. Auf Netzlaufwerken ohne Papierkorb wird erst nach einer zweiten Bestätigung endgültig gelöscht. Duplikate lassen sich gruppenweise bereinigen, die erste Datei jeder Gruppe bleibt erhalten.", On.Desktop)),

        new("1.1.7", new DateTime(2026, 11, 29), "Exif-Checker und Löschvorschläge",
            new ChangeEntry("Exif-Checker (System)",
                "Zeigt die versteckten Metadaten eines Fotos: Kamera, Aufnahmezeit, GPS-Standort auf der Karte, Seriennummern und Bearbeitungsprogramm. Erstellt auf Wunsch eine Kopie ohne Metadaten – praktisch vor dem Versenden."),
            new ChangeEntry("Speicher-Checker: Löschvorschläge",
                "Der Reiter „Aufräumen“ stuft Kandidaten nach Gefahr ein (gefahrlos, prüfen, nicht löschen); „Versionen“ findet mehrere Fassungen derselben Datei und vergleicht sie mit der neuesten.", On.Desktop)),

        new("1.1.6", new DateTime(2026, 11, 26), "Speicher-Checker und besserer Netzwerkscanner",
            new ChangeEntry("Speicher-Checker (System)",
                "Zeigt wie TreeSize, was den Platz belegt – auch auf Netzlaufwerken und NAS-Freigaben: Ordnerbaum, größte Dateien, Dateitypen, alte Dateien und Duplikate. Cloud-Platzhalter werden erkannt und nicht heruntergeladen.", On.Desktop),
            new ChangeEntry("Netzwerkscanner",
                "Ermittelt MAC-Adresse, Modell und Seriennummer zusätzlich über den Router und die Geräte selbst – auch dort, wo die eigene ARP-Tabelle nicht reicht.")),

        new("1.1.5", new DateTime(2026, 11, 25), "E-Mail-Header-Analyse",
            new ChangeEntry("E-Mail-Header (DNS & Domains)",
                "Erklärt den Kopf einer E-Mail in verständlicher Sprache: echter Absender, Zustellweg mit Zeiten und Standorten, SPF/DKIM/DMARC, Spam-Bewertungen und Warnsignale für Phishing. Header einfügen oder eine .eml-Datei öffnen."),
            new ChangeEntry("CMS-Checker: Sitemap",
                "Liest die Sitemap einer Website vollständig aus und zeigt alle Seiten als filterbare, anklickbare Liste.")),

        new("1.1.4", new DateTime(2026, 11, 25), "Net-Stuff für Mac, iPhone und iPad",
            new ChangeEntry("Mac, iPhone und iPad",
                "Net-Stuff gibt es jetzt für macOS und iOS – mit derselben Bedienung auf allen Geräten."),
            new ChangeEntry("CMS-Checker: Schnittstellen",
                "Wertet bei WordPress, Joomla, Shopware, TYPO3 und weiteren Systemen die öffentlichen Schnittstellen aus: Plugins, Inhalte, öffentlich sichtbare Benutzer und offene Endpunkte."),
            new ChangeEntry("Verständliche Fehlermeldungen",
                "Statt technischer Systemtexte erklären alle Werkzeuge Fehler in klarer Sprache.")),
    };

    /// <summary>Aktuelle App-Version (z. B. „1.1.12“) ohne Build-Zusatz.</summary>
    public static string CurrentVersion =>
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(Changelog).Assembly).GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    private static int Compare(string a, string b) =>
        Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) ? va.CompareTo(vb) : string.CompareOrdinal(a, b);

    /// <summary>Einträge, die auf dieser Plattform gelten.</summary>
    private static IEnumerable<ChangeEntry> EntriesHere(ChangeVersion v)
    {
        var here = OperatingSystem.IsIOS() ? On.Ios : OperatingSystem.IsMacOS() ? On.Mac : On.Windows;
        return v.Entries.Where(e => (e.On & here) != 0);
    }

    /// <summary>Abschnitte für die Seite „Neues“ – neueste Version zuerst.</summary>
    public static List<CheckSection> Sections()
    {
        var current = CurrentVersion;
        return Versions.Where(v => EntriesHere(v).Any()).Select(v =>
        {
            var state = Compare(v.Version, current) switch
            {
                0 => L.T(" · installiert"),
                > 0 => L.T(" · in Vorbereitung"),
                _ => "",
            };
            var title = L.F("Version {0}", v.Version) + (v.Date is { } d ? $" · {d:d}" : "") + state;
            return new CheckSection(title, EntriesHere(v).Select(e => new CheckItem(e.Title, e.Text, Compare(v.Version, current) >= 0 ? Level.Ok : Level.Info)), v.Headline);
        }).ToList();
    }

    /// <summary>
    /// Nach einem Update „Neues“ einmal zeigen: true, wenn diese Version noch nicht gesehen wurde und einen Eintrag hat.
    /// Merkt sich die Version (Geräteeinstellung).
    /// </summary>
    public static bool ShouldShowAfterUpdate()
    {
        var s = AppSettings.Current;
        var current = CurrentVersion;
        if (s.LastSeenVersion == current) return false;
        bool show = Versions.Any(v => v.Version == current && EntriesHere(v).Any());
        s.LastSeenVersion = current;
        s.SaveLocal();
        return show;
    }
}
