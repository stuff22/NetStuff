using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Eine neue Funktion bzw. Änderung: was sie tut und wo man sie findet.</summary>
public sealed record ChangeEntry(string Title, string Text);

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
        new("1.1.14", new DateTime(2026, 12, 4), "Vorbereitung für den App Store",
            new ChangeEntry("Mac: LLDP/CDP und DHCP-Test nur außerhalb des App Store",
                "Beide brauchen am Mac einen Paketmitschnitt mit Administratorrechten. Das erlaubt Apple im Mac App Store nicht – dort sind sie ausgeblendet. Die Windows-Version ist unverändert."),
            new ChangeEntry("Berechtigungen auf Deutsch und Englisch",
                "Die Erklärungen bei den Abfragen „Lokales Netzwerk“ und „Standort“ erscheinen jetzt in der Sprache des Systems.")),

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
                "Prüft den eigenen Rechner in etwa 20 Sekunden: Windows-Version und Support, Aktivierung, Hardware, Datenträger mit Zustand und BitLocker, Virenschutz, Firewall, Secure Boot, Updates, Bluescreens und Hardwarefehler der letzten 14 Tage, Problemgeräte, Akku, Autostart, Netzwerk und Uhrzeit. Auf dem Mac: FileVault, Systemintegritätsschutz, Gatekeeper, Firewall, Akku und Absturzberichte. Es wird nur gelesen, nichts verändert."),
            new ChangeEntry("Blacklist-Check (DNS & Domains)",
                "Prüft eine IP-Adresse, Domain oder E-Mail-Adresse gegen rund 35 IP- und 4 Domain-Blacklists (Spamhaus, SpamCop, Barracuda, UCEPROTECT, NiX Spam, SURBL, URIBL …). Bei einer Domain werden alle Web- und Mailserver geprüft. Treffer zeigen Grund, Bedeutung und den Link zum Austragen; dazu Reverse-DNS und Provider. Abgeschaltete oder gesperrte Listen werden erkannt und führen nicht zu falschen Treffern.")),

        new("1.1.10", new DateTime(2026, 12, 1), "Cloud-Speicher und SSH-Client",
            new ChangeEntry("Cloud-Speicher (Einstellungen)",
                "Projekte, Favoriten, Verlauf, WoL-Geräte, Monitore, WLAN-Messpunkte, Firmendaten und Logo liegen jetzt im Ordner „Net-Stuff“ Ihres Cloud-Laufwerks (OneDrive, iCloud Drive, Dropbox, Google Drive) und sind damit auf allen Geräten gleich. Windows wählt das Laufwerk beim ersten Start selbst, am Mac und iPhone/iPad wählen Sie den Ordner einmal aus. Wichtig: auf allen Geräten denselben Dienst verwenden."),
            new ChangeEntry("SSH-Client (Erreichbarkeit)",
                "Hosts in Gruppen speichern und per Doppelklick verbinden, mehrere Sitzungen in Reitern. Passwörter und Schlüssel liegen verschlüsselt in einem Tresor mit Master-Passwort – über den Cloud-Speicher auf allen Geräten. Das Terminal kann Farben, vim, htop und mc; neue Server-Schlüssel werden vor dem ersten Verbinden bestätigt."),
            new ChangeEntry("Externe Dienste (Einstellungen)",
                "Unter „Über Net-Stuff“ steht jetzt die vollständige Liste der Dienste, die Net-Stuff anspricht – und wofür.")),

        new("1.1.9", new DateTime(2026, 11, 29), "Löschen auch aus den Aufräum-Vorschlägen",
            new ChangeEntry("Speicher-Checker: Löschen aus „Aufräumen“ und „Versionen“",
                "Vorschläge und ältere Dateiversionen lassen sich direkt löschen (Entf-Taste, Rechtsklick). Als „Nicht löschen“ markierte Einträge und die zu behaltende Version werden dabei übersprungen."),
            new ChangeEntry("Schmale Bildschirme",
                "Am iPhone und in schmalen Fenstern zeigen alle Werkzeuge Karten statt breiter Tabellen.")),

        new("1.1.8", new DateTime(2026, 11, 29), "Speicher-Checker kann löschen",
            new ChangeEntry("Löschen im Speicher-Checker",
                "Markierte Ordner und Dateien wandern in den Papierkorb – mit Rückfrage. Auf Netzlaufwerken ohne Papierkorb wird erst nach einer zweiten Bestätigung endgültig gelöscht. Duplikate lassen sich gruppenweise bereinigen, die erste Datei jeder Gruppe bleibt erhalten.")),

        new("1.1.7", new DateTime(2026, 11, 29), "Exif-Checker auch unter Windows",
            new ChangeEntry("Exif-Checker (System)",
                "Zeigt die versteckten Metadaten eines Fotos: Kamera, Aufnahmezeit, GPS-Standort auf der Karte, Seriennummern und Bearbeitungsprogramm. Erstellt auf Wunsch eine Kopie ohne Metadaten – praktisch vor dem Versenden."),
            new ChangeEntry("Speicher-Checker: Löschvorschläge",
                "Der Reiter „Aufräumen“ stuft Kandidaten nach Gefahr ein (gefahrlos, prüfen, nicht löschen); „Versionen“ findet mehrere Fassungen derselben Datei und vergleicht sie mit der neuesten.")),

        new("1.1.6", new DateTime(2026, 11, 26), "Speicher-Checker und besserer Netzwerkscanner",
            new ChangeEntry("Speicher-Checker (System)",
                "Zeigt wie TreeSize, was den Platz belegt – auch auf Netzlaufwerken und NAS-Freigaben: Ordnerbaum, größte Dateien, Dateitypen, alte Dateien und Duplikate. Cloud-Platzhalter werden erkannt und nicht heruntergeladen."),
            new ChangeEntry("Netzwerkscanner",
                "Ermittelt MAC-Adresse, Modell und Seriennummer zusätzlich über den Router und die Geräte selbst – auch dort, wo die eigene ARP-Tabelle nicht reicht.")),

        new("1.1.5", new DateTime(2026, 11, 25), "E-Mail-Header-Analyse",
            new ChangeEntry("E-Mail-Header (DNS & Domains)",
                "Erklärt den Kopf einer E-Mail in verständlicher Sprache: echter Absender, Zustellweg mit Zeiten und Standorten, SPF/DKIM/DMARC, Spam-Bewertungen und Warnsignale für Phishing. Header einfügen oder eine .eml-Datei öffnen."),
            new ChangeEntry("CMS-Checker: Sitemap",
                "Liest die Sitemap einer Website vollständig aus und zeigt alle Seiten als filterbare, anklickbare Liste.")),

        new("1.1.4", new DateTime(2026, 11, 25), "Net-Stuff für Mac, iPhone und iPad",
            new ChangeEntry("Mac, iPhone und iPad",
                "Alle Werkzeuge gibt es jetzt auch für macOS und iOS – mit derselben Bedienung wie unter Windows."),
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

    /// <summary>Abschnitte für die Seite „Neues“ – neueste Version zuerst.</summary>
    public static List<CheckSection> Sections()
    {
        var current = CurrentVersion;
        return Versions.Select(v =>
        {
            var state = Compare(v.Version, current) switch
            {
                0 => L.T(" · installiert"),
                > 0 => L.T(" · in Vorbereitung"),
                _ => "",
            };
            var title = L.F("Version {0}", v.Version) + (v.Date is { } d ? $" · {d:d}" : "") + state;
            return new CheckSection(title, v.Entries.Select(e => new CheckItem(e.Title, e.Text, Compare(v.Version, current) >= 0 ? Level.Ok : Level.Info)), v.Headline);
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
        bool show = Versions.Any(v => v.Version == current);
        s.LastSeenVersion = current;
        s.SaveLocal();
        return show;
    }
}
