using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>Ein Termin, den ein angebundenes Programm führt, etwa ein Einsatz in workDiary. Hier lässt er sich nur ansehen.</summary>
/// <param name="FremdId">Kennung im anderen Programm.</param>
/// <param name="Quelle">Name der Anbindung, von der er stammt.</param>
/// <param name="Adresse">Öffnet ihn im anderen Programm.</param>
public sealed record Fremdtermin(
    long Id, string FremdId, string Quelle, long? BetreuerId, string? Betreuer, long? KundeId, string? Kunde, DateTime Beginn, int Minuten, string? Titel, string? Adresse) {
    public DateTime Ende => Beginn.AddMinutes(Minuten);
}

/// <summary>
/// Termine aus angebundenen Programmen. Ändern kann sie nur, wer sie angelegt hat: So gibt es nie zwei Fassungen
/// desselben Termins. Hier dienen sie der Wochenansicht und der Warnung vor Überschneidungen.
/// </summary>
public sealed class Fremdtermine(Datenbank datenbank) {
    public const int AdresseZeichen = 500;

    private const string Spalten = """
        SELECT f.id, f.fremd_id, a.name AS quelle, f.betreuer_id, b.name AS betreuer, f.kunde_id, k.name AS kunde, f.beginn, f.minuten, f.titel, f.adresse
        FROM fremdtermine f JOIN anbindungen a ON a.id = f.anbindung_id LEFT JOIN betreuer b ON b.id = f.betreuer_id LEFT JOIN kunden k ON k.id = f.kunde_id
        """ + " ";

    /// <summary>Legt an oder ersetzt, was diese Anbindung unter derselben Kennung schon gebracht hat.</summary>
    /// <returns>Was nicht stimmt, oder null.</returns>
    public string? Speichern(long anbindung, string fremdId, long? betreuer, long? kunde, DateTime beginn, int minuten, string? titel, string? adresse) {
        (titel, adresse) = (Leer(titel), Leer(adresse));
        if (fremdId.Length is 0 or > Anbindungsendpunkte.FremdIdZeichen) {
            return $"Die Kennung braucht 1 bis {Anbindungsendpunkte.FremdIdZeichen} Zeichen.";
        }
        if (minuten is < 1 or > Termine.MinutenHoechstens || beginn.Year is < 2000 or > 2100) {
            return "beginn oder minuten stimmen nicht.";
        }
        if (titel?.Length > Termine.TitelZeichen) {
            return "titel ist zu lang.";
        }
        // Die Adresse wird ein Link in der Webübersicht. Etwas anderes als eine Webadresse hat dort nichts zu suchen.
        if (adresse is not null && (adresse.Length > AdresseZeichen || !Uri.TryCreate(adresse, UriKind.Absolute, out var ziel) || ziel.Scheme is not ("https" or "http"))) {
            return "adresse muss mit https:// beginnen.";
        }
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (betreuer is not null && db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE id = $id", ("$id", betreuer)) == 0) {
            return "Diesen Betreuer gibt es nicht.";
        }
        if (kunde is not null && db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE id = $id", ("$id", kunde)) == 0) {
            return "Diesen Kunden gibt es nicht.";
        }
        db.Ausfuehren("""
            INSERT INTO fremdtermine (anbindung_id, fremd_id, betreuer_id, kunde_id, beginn, minuten, titel, adresse)
            VALUES ($anbindung, $fremd, $wer, $kunde, $beginn, $minuten, $titel, $adresse)
            ON CONFLICT (anbindung_id, fremd_id) DO UPDATE SET betreuer_id = excluded.betreuer_id, kunde_id = excluded.kunde_id,
                beginn = excluded.beginn, minuten = excluded.minuten, titel = excluded.titel, adresse = excluded.adresse
            """, ("$anbindung", anbindung), ("$fremd", fremdId), ("$wer", betreuer), ("$kunde", kunde), ("$beginn", beginn.Millisekunden()),
            ("$minuten", minuten), ("$titel", titel), ("$adresse", adresse));
        tx.Commit();
        return null;
    }

    public bool Loeschen(long anbindung, string fremdId) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM fremdtermine WHERE anbindung_id = $anbindung AND fremd_id = $fremd", ("$anbindung", anbindung), ("$fremd", fremdId)) == 1;
    }

    public Fremdtermin? Lesen(long anbindung, string fremdId) =>
        Holen("f.anbindung_id = $anbindung AND f.fremd_id = $fremd", ("$anbindung", anbindung), ("$fremd", fremdId)).FirstOrDefault();

    /// <summary>Alles, was diese Anbindung gebracht hat, zum Abgleichen.</summary>
    public List<Fremdtermin> VonAnbindung(long anbindung) => Holen("f.anbindung_id = $anbindung", ("$anbindung", anbindung));

    public List<Fremdtermin> Zwischen(DateTime von, DateTime bis) =>
        Holen("f.beginn >= $von AND f.beginn < $bis", ("$von", von.Millisekunden()), ("$bis", bis.Millisekunden()));

    /// <summary>Was bei diesem Betreuer in der Zeit schon liegt. Termine ohne Betreuer gelten für alle.</summary>
    public List<Fremdtermin> Ueberschneidungen(DateTime beginn, int minuten, long? betreuer) =>
        Holen("f.beginn < $bis AND f.beginn + f.minuten * 60000 > $von AND ($wer IS NULL OR f.betreuer_id IS NULL OR f.betreuer_id = $wer)",
            ("$von", beginn.Millisekunden()), ("$bis", beginn.AddMinutes(minuten).Millisekunden()), ("$wer", betreuer));

    private List<Fremdtermin> Holen(string bedingung, params (string, object?)[] werte) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen($"{Spalten}WHERE {bedingung} ORDER BY f.beginn, f.id", Lesen, werte);
    }

    private static string? Leer(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static Fremdtermin Lesen(SqliteDataReader z) => new(
        z.GetInt64(0), z.GetString(1), z.GetString(2), z.IsDBNull(3) ? null : z.GetInt64(3), z.TextOderNull("betreuer"), z.IsDBNull(5) ? null : z.GetInt64(5),
        z.TextOderNull("kunde"), z.Zeit("beginn"), z.GetInt32(8), z.TextOderNull("titel"), z.TextOderNull("adresse"));
}
