namespace SendHelp.Server;

public sealed record Aenderung(DateTime Um, string? Betreuer, string Was, string? Ziel);

/// <summary>
/// Was Betreuer in der Webübersicht sperren, löschen, umhängen und einstellen. Das Zugriffsprotokoll zeigt nur Adressen
/// und Pfade; hier steht, was gemeint war. Einträge bleiben ein Jahr und nennen Namen, auch von inzwischen Gelöschtem.
/// </summary>
public sealed class Aenderungen(Datenbank datenbank, TimeProvider uhr) {
    public const int Tage = 365;
    public const int JeSeite = 300;

    /// <param name="betreuer">Null, wenn es niemand Bestimmtes war.</param>
    /// <param name="ziel">Worum es ging, etwa der Name des Kunden oder PCs.</param>
    public void Merken(string? betreuer, string was, string? ziel = null) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("INSERT INTO aenderungen (um, betreuer, was, ziel) VALUES ($um, $wer, $was, $ziel)",
            ("$um", uhr.GetUtcNow().UtcDateTime.Millisekunden()), ("$wer", betreuer), ("$was", was), ("$ziel", ziel is { Length: > 300 } lang ? lang[..300] : ziel));
    }

    /// <param name="suche">Alle Wörter müssen vorkommen, in Betreuer, Vorgang oder Ziel.</param>
    public List<Aenderung> Liste(string? suche = null, int hoechstens = JeSeite) {
        using var db = datenbank.Oeffnen();
        db.CreateFunction("passt", (string text, string gesucht) => Kunden.Passt(text, gesucht));
        return db.Zeilen($"""
            SELECT um, betreuer, was, ziel FROM aenderungen
            {(string.IsNullOrWhiteSpace(suche) ? "" : "WHERE passt(concat_ws(' ', betreuer, was, ziel), $suche)")}
            ORDER BY id DESC LIMIT $n
            """, z => new Aenderung(z.Zeit("um"), z.TextOderNull("betreuer"), z.GetString(2), z.TextOderNull("ziel")), ("$suche", suche?.Trim()), ("$n", hoechstens));
    }

    internal static int Aufraeumen(Microsoft.Data.Sqlite.SqliteConnection db, DateTime jetzt) =>
        db.Ausfuehren("DELETE FROM aenderungen WHERE um < $grenze", ("$grenze", jetzt.AddDays(-Tage).Millisekunden()));
}
