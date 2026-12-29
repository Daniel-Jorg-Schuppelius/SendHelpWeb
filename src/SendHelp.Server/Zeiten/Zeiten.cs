using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="MeldungId">Null ohne Meldung oder wenn deren Frist abgelaufen ist.</param>
/// <param name="Tag">Kalendertag beim Betreuer.</param>
/// <param name="AbgerechnetUm">Wann der Eintrag als abgerechnet markiert wurde. Danach lässt er sich nicht mehr ändern.</param>
/// <param name="Wofuer">Schreibt der Betreuer. Der Meldungstext kommt nie von selbst hierher.</param>
/// <param name="Beginn">Uhrzeit beim Betreuer. Null, wenn nur die Dauer feststeht.</param>
/// <param name="Kennung">Bleibt für immer dieselbe und wird nie noch einmal vergeben, anders als die Nummer.</param>
public sealed record Zeiteintrag(
    long Id, long KundeId, string Kunde, Guid? MeldungId, DateOnly Tag, int Minuten, string? Wofuer, DateTime? AbgerechnetUm, TimeOnly? Beginn, string Kennung) {
    /// <summary>Wer gearbeitet hat. Null bei Zeiten von früher, als es mehrere Betreuer gab und keiner eingetragen wurde.</summary>
    public long? BetreuerId { get; init; }
    public string? Betreuer { get; init; }

    /// <summary>Seine Adresse in workDiary.</summary>
    public string? BetreuerMail { get; init; }
}

/// <summary>Erfasste Arbeitszeit je Kunde, als Grundlage für die Rechnung.</summary>
public sealed class Zeiten(Datenbank datenbank) {
    public const int MinutenHoechstens = 24 * 60;
    public const int WofuerZeichen = 200;
    private const string TagFormat = "yyyy-MM-dd";
    private const string UhrFormat = "HH:mm";

    private const string Spalten = "SELECT z.*, k.name AS kunde, b.name AS betreuer, b.mail AS betreuer_mail FROM zeiten z JOIN kunden k ON k.id = z.kunde_id LEFT JOIN betreuer b ON b.id = z.betreuer_id ";

    /// <param name="betreuer">Wer gearbeitet hat.</param>
    public void Eintragen(long kunde, Guid? meldung, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn = null, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("""
            INSERT INTO zeiten (kunde_id, meldung_id, tag, minuten, wofuer, beginn, kennung, betreuer_id)
            VALUES ($kunde, $meldung, $tag, $minuten, $wofuer, $beginn, lower(hex(randomblob(8))), $wer)
            """, ("$beginn", Uhrtext(beginn)), ("$wer", betreuer),
            ("$kunde", kunde), ("$meldung", meldung?.ToString()), ("$tag", Tagestext(tag)), ("$minuten", minuten),
            ("$wofuer", string.IsNullOrWhiteSpace(wofuer) ? null : wofuer.Trim()));
    }

    public Zeiteintrag? Eintrag(long id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + "WHERE z.id = $id", Lesen, ("$id", id)).FirstOrDefault();
    }

    /// <returns>Falsch, wenn es den Eintrag nicht gibt oder er schon abgerechnet ist.</returns>
    public bool Aendern(long id, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn = null) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE zeiten SET tag = $tag, minuten = $minuten, wofuer = $wofuer, beginn = $beginn WHERE id = $id AND abgerechnet_um IS NULL",
            ("$beginn", Uhrtext(beginn)), ("$id", id), ("$tag", Tagestext(tag)), ("$minuten", minuten), ("$wofuer", string.IsNullOrWhiteSpace(wofuer) ? null : wofuer.Trim())) == 1;
    }

    /// <returns>Falsch, wenn es den Eintrag nicht gibt oder er schon abgerechnet ist.</returns>
    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM zeiten WHERE id = $id AND abgerechnet_um IS NULL", ("$id", id)) == 1;
    }

    /// <param name="um">Null nimmt die Markierung zurück. Schon Abgerechnetes behält seinen Zeitpunkt.</param>
    public void Abrechnen(IEnumerable<long> ids, DateTime? um) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        foreach (var id in ids) {
            db.Ausfuehren("UPDATE zeiten SET abgerechnet_um = CASE WHEN $um IS NULL THEN NULL ELSE COALESCE(abgerechnet_um, $um) END WHERE id = $id",
                ("$id", id), ("$um", um?.Millisekunden()));
        }
        tx.Commit();
    }

    /// <summary>Alles von einem Tag, auch Abgerechnetes.</summary>
    public List<Zeiteintrag> AmTag(DateOnly tag) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + "WHERE z.tag = $tag ORDER BY z.id", Lesen, ("$tag", Tagestext(tag)));
    }

    /// <summary>Nur dort, wo noch keine Uhrzeit steht.</summary>
    public void BeginnFestlegen(IEnumerable<(long Id, TimeOnly Beginn)> zeiten) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        foreach (var (id, beginn) in zeiten) {
            db.Ausfuehren("UPDATE zeiten SET beginn = $beginn WHERE id = $id AND beginn IS NULL", ("$id", id), ("$beginn", Uhrtext(beginn)));
        }
        tx.Commit();
    }

    /// <summary>Alles noch nicht Abgerechnete, egal aus welchem Monat.</summary>
    public List<Zeiteintrag> NichtAbgerechnet(long? kunde = null) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + """
            WHERE z.abgerechnet_um IS NULL AND ($kunde IS NULL OR z.kunde_id = $kunde)
            ORDER BY k.name COLLATE NOCASE, z.tag, z.id
            """, Lesen, ("$kunde", kunde));
    }

    public List<Zeiteintrag> ZurMeldung(Guid id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + "WHERE z.meldung_id = $id ORDER BY z.tag, z.id", Lesen, ("$id", id.ToString()));
    }

    /// <param name="monat">Irgendein Tag darin.</param>
    public List<Zeiteintrag> Monat(DateOnly monat, long? kunde = null) {
        var erster = new DateOnly(monat.Year, monat.Month, 1);
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + """
            WHERE z.tag >= $von AND z.tag < $bis AND ($kunde IS NULL OR z.kunde_id = $kunde)
            ORDER BY k.name COLLATE NOCASE, z.tag, z.id
            """, Lesen, ("$von", Tagestext(erster)), ("$bis", Tagestext(erster.AddMonths(1))), ("$kunde", kunde));
    }

    /// <summary>Für Excel: mit BOM und Strichpunkt, sonst stimmen im deutschen Excel weder Umlaute noch Spalten.</summary>
    public static byte[] AlsCsv(IEnumerable<Zeiteintrag> zeiten) {
        var text = new StringBuilder("Datum;Kunde;Minuten;Stunden;Wofür;Betreuer\r\n");
        foreach (var z in zeiten) {
            text.Append(z.Tag.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(';').Append(Feld(z.Kunde)).Append(';')
                .Append(z.Minuten).Append(';').Append((z.Minuten / 60m).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')).Append(';')
                .Append(Feld(z.Wofuer ?? "")).Append(';').Append(Feld(z.Betreuer ?? "")).Append("\r\n");
        }
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>Beginnt ein Text wie eine Formel, würde Excel ihn ausführen. Der Apostroph davor verhindert das.</summary>
    private static string Feld(string text) =>
        $"\"{(text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" : "")}{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    public static string Dauer(int minuten) => string.Create(CultureInfo.InvariantCulture, $"{minuten / 60}:{minuten % 60:00} Std.");

    internal static string Tagestext(DateOnly tag) => tag.ToString(TagFormat, CultureInfo.InvariantCulture);

    public static DateOnly? TagLesen(string? text) =>
        DateOnly.TryParseExact(text, TagFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var tag) ? tag : null;

    internal static string? Uhrtext(TimeOnly? uhr) => uhr?.ToString(UhrFormat, CultureInfo.InvariantCulture);

    public static TimeOnly? UhrLesen(string? text) =>
        TimeOnly.TryParseExact(text, UhrFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var uhr) ? uhr : null;

    private static Zeiteintrag Lesen(SqliteDataReader z) => new(
        z.GetInt64(0), z.GetInt64(1), z.Text("kunde"), z.TextOderNull("meldung_id") is { } id ? Guid.Parse(id) : null,
        TagLesen(z.Text("tag"))!.Value, z.GetInt32(4), z.TextOderNull("wofuer"), z.ZeitOderNull("abgerechnet_um"),
        UhrLesen(z.TextOderNull("beginn")), z.Text("kennung")) {
        BetreuerId = z.IsDBNull(z.GetOrdinal("betreuer_id")) ? null : z.GetInt64(z.GetOrdinal("betreuer_id")),
        Betreuer = z.TextOderNull("betreuer"), BetreuerMail = z.TextOderNull("betreuer_mail"),
    };
}
