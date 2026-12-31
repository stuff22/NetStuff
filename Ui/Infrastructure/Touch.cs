namespace NetStuff.Ui.Infrastructure;

/// <summary>Hinweise, die am Computer Maus und Tastatur nennen, für iPhone und iPad umformuliert (deutscher Originaltext → Touch-Fassung, beide in en.json).</summary>
public static class Touch
{
    public static bool Active => OperatingSystem.IsIOS() || UiOptions.Touch;

    private static readonly Dictionary<string, string> Texts = new()
    {
        ["Favoriten speichern Sie mit „★ Favorit“ oben in jedem Werkzeug. Doppelklick startet das Werkzeug mit dem gespeicherten Ziel erneut."] =
            "Favoriten speichern Sie mit „★“ oben in jedem Werkzeug. Eintrag antippen (in Tabellen doppelt), um das Werkzeug mit dem gespeicherten Ziel erneut zu starten.",
        ["Hosts in Gruppen speichern und per Doppelklick verbinden – über den Cloud-Speicher auf allen Geräten. Passwörter und Schlüssel liegen verschlüsselt im Tresor (Master-Passwort)."] =
            "Hosts in Gruppen speichern und mit „Verbinden“ öffnen – über den Cloud-Speicher auf allen Geräten. Passwörter und Schlüssel liegen verschlüsselt im Tresor (Master-Passwort).",
        ["Weckt Geräte per Magic Packet auf. Gespeicherte Geräte lassen sich mit einem Doppelklick starten."] =
            "Weckt Geräte per Magic Packet auf. Gespeicherte Geräte antippen (in Tabellen doppelt), um sie zu starten.",
        ["Geodaten: ip-api.com · Karte: © OpenStreetMap-Mitwirkende · Standorte von Routern sind Näherungswerte. Mausrad: Zoom, Ziehen: verschieben."] =
            "Geodaten: ip-api.com · Karte: © OpenStreetMap-Mitwirkende · Standorte von Routern sind Näherungswerte.",
        ["{0} Schnittstellen · {1} aktiv · Doppelklick auf einen Port zeigt den Live-Traffic"] = "{0} Schnittstellen · {1} aktiv · Port antippen (in Tabellen doppelt) zeigt den Live-Traffic",
        ["oder Bild hierher ziehen"] = "oder Bildadresse eingeben",
    };

    public const string SshHelp = "Host auswählen und „Verbinden“ antippen: Die Sitzung öffnet sich in einem eigenen Reiter. Mehrere Sitzungen gleichzeitig sind möglich. Nach einem Verbindungsabbruch verbindet Enter neu.";

    public static string Text(string text) => Active && text != null && Texts.TryGetValue(text, out var t) ? t : text;
}
