using SendHelp.Server.Alarm;

namespace SendHelp.Server;

/// <param name="Gut">Null, wenn es noch nichts zu beurteilen gibt.</param>
public sealed record Betriebspunkt(string Name, bool? Gut, string Text, DateTime? Um = null);

/// <summary>Ob alles bereitsteht, was im Ernstfall gebraucht wird: Empfänger, Anruf, E-Mail und Sicherung.</summary>
public sealed class Betrieb(
    Empfaengerzugaenge empfaenger, Alarmspeicher speicher, ITelefon telefon, IMailversand mail, IConfiguration konfiguration, IHostEnvironment umgebung, TimeProvider uhr) {

    /// <summary>Gesichert wird jede Nacht. Ein Ausfall soll am nächsten Vormittag auffallen.</summary>
    private static readonly TimeSpan SicherungHoechstens = TimeSpan.FromHours(34);

    public DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public bool Verbunden(EmpfaengerZeile e) => !e.Gesperrt && e.ZuletztUm > Jetzt - Alarmierung.Getrennt;

    public IReadOnlyList<Betriebspunkt> Pruefen() {
        var aktive = empfaenger.Liste().Where(e => !e.Gesperrt).ToList();
        return [
            aktive.Exists(Verbunden) ? new("Empfänger", true, "Verbunden")
                : aktive.Count == 0 ? new("Empfänger", false, "Keiner eingerichtet")
                : new("Empfänger", false, "Nicht verbunden", aktive.Max(e => e.ZuletztUm)),
            Alarmweg("Anruf", telefon.Eingerichtet, "anruf"),
            Alarmweg("E-Mail", mail.Eingerichtet, "mail"),
            Sicherung(),
        ];
    }

    private Betriebspunkt Alarmweg(string name, bool eingerichtet, string art) =>
        !eingerichtet ? new(name, false, "Nicht eingerichtet")
        : speicher.Ergebnis(art) is { } e ? new(name, e.Geklappt, e.Text, e.Um)
        : new(name, null, "Seit der Einrichtung noch nicht benutzt");

    /// <summary>Das Sicherungsskript setzt nach jeder geprüften Sicherung den Zeitstempel dieser Datei neben der Datenbank.</summary>
    private Betriebspunkt Sicherung() {
        var pfad = Path.Combine(umgebung.ContentRootPath, konfiguration["Datenbank"] ?? "daten/sendhelp.db");
        var datei = new FileInfo(Path.Combine(Path.GetDirectoryName(pfad)!, "letzte-sicherung"));
        return !datei.Exists ? new("Sicherung", null, "Noch keine Rückmeldung")
            : Jetzt - datei.LastWriteTimeUtc > SicherungHoechstens ? new("Sicherung", false, "Überfällig, zuletzt", datei.LastWriteTimeUtc)
            : new("Sicherung", true, "Gesichert und geprüft", datei.LastWriteTimeUtc);
    }
}
