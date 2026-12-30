using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Anfang">Die ersten vier Zeichen, damit man Codes auseinanderhalten kann. Leer bei Codes von vor dem Umbau.</param>
/// <param name="Pcs">Wie viele PCs damit eingerichtet wurden.</param>
public sealed record CodeZeile(long Id, string Anfang, DateTime GueltigBis, int Pcs);

/// <summary>Kundencodes: Damit meldet sich ein PC beim Installieren an. Sie gelten nur kurz.</summary>
public sealed class Kundencodes(Datenbank datenbank, TimeProvider uhr) {
    /// <summary>So lange gilt ein Kundencode, zur Auswahl beim Erzeugen. Der Name steht in Formular und Befehl.</summary>
    public static readonly IReadOnlyList<(string Name, string Text, TimeSpan Dauer)> Dauern = [
        ("1h", "1 Stunde", TimeSpan.FromHours(1)), ("1d", "1 Tag", TimeSpan.FromDays(1)), ("1w", "1 Woche", TimeSpan.FromDays(7)),
        ("4w", "4 Wochen", TimeSpan.FromDays(28))]; // Für die Einrichtung vieler PCs über mehrere Wochen. Der Code lässt sich jederzeit beenden.

    public const string Standard = "1d";

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <returns>Der Text zur Dauer, etwa "1 Tag".</returns>
    public static string Dauertext(string dauer) => Codedauer(dauer).Text;

    private static (string Name, string Text, TimeSpan Dauer) Codedauer(string dauer) =>
        Dauern.FirstOrDefault(d => d.Name == dauer) is { Name: not null } d ? d : throw ApiFehler.Ungueltig("Ein Code gilt 1h, 1d, 1w oder 4w.");

    /// <returns>Der erste Kundencode.</returns>
    public string KundeAnlegen(string name, string dauer = Standard) {
        Codedauer(dauer);
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Den Kunden \"{name}\" gibt es schon.");
        }
        db.Ausfuehren("INSERT INTO kunden (name, code_hash, code_gueltig_bis) VALUES ($name, lower(hex(randomblob(32))), 0)", ("$name", name));
        var code = Speichern(db, name, dauer);
        tx.Commit();
        return code;
    }

    /// <summary>Ein weiterer Code. Die bisherigen gelten bis zu ihrem Ablauf weiter.</summary>
    public string Anlegen(string name, string dauer = Standard) {
        using var db = datenbank.Oeffnen();
        return Speichern(db, name, dauer);
    }

    /// <summary>Alle noch gültigen Codes eines Kunden, der am längsten gültige zuerst.</summary>
    public List<CodeZeile> Gueltige(long kunde) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT c.id, c.anfang, c.gueltig_bis, (SELECT COUNT(*) FROM geraete g WHERE g.code_id = c.id)
            FROM codes c WHERE c.kunde_id = $kunde AND c.gueltig_bis > $jetzt ORDER BY c.gueltig_bis DESC, c.id DESC
            """, z => new CodeZeile(z.GetInt64(0), z.GetString(1), z.Zeit("gueltig_bis"), z.GetInt32(3)), ("$kunde", kunde), ("$jetzt", Jetzt.Millisekunden()));
    }

    /// <summary>Der Code gilt sofort nicht mehr. Damit eingerichtete PCs bleiben angemeldet.</summary>
    public bool Beenden(long kunde, long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM codes WHERE id = $id AND kunde_id = $kunde", ("$id", id), ("$kunde", kunde)) == 1;
    }

    private string Speichern(SqliteConnection db, string name, string dauer) {
        var code = Schluessel.NeuerKundencode();
        var neu = db.Ausfuehren("INSERT INTO codes (kunde_id, anfang, hash, gueltig_bis) SELECT id, $anfang, $hash, $bis FROM kunden WHERE name = $name",
            ("$name", name), ("$anfang", code[..4]), ("$hash", Schluessel.HashKundencode(code)), ("$bis", (Jetzt + Codedauer(dauer).Dauer).Millisekunden()));
        return neu == 1 ? code : throw ApiFehler.Ungueltig($"Den Kunden \"{name}\" gibt es nicht.");
    }

    /// <summary>Der Kunde zu einem gültigen Code, innerhalb der laufenden Anmeldung.</summary>
    internal (long Id, string Name, long Code) KundeZu(SqliteConnection db, string kundencode) {
        var kunde = db.Zeilen("SELECT k.id, k.name, c.id FROM codes c JOIN kunden k ON k.id = c.kunde_id WHERE c.hash = $hash AND c.gueltig_bis > $jetzt AND k.stillgelegt_um IS NULL",
            z => (z.GetInt64(0), z.GetString(1), z.GetInt64(2)),
            ("$hash", Schluessel.HashKundencode(kundencode)), ("$jetzt", Jetzt.Millisekunden()));
        return kunde.Count == 1 ? kunde[0] : throw ApiFehler.KeinZugang("Der Kundencode ist ungültig oder abgelaufen.");
    }
}
