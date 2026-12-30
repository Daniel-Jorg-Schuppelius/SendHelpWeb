using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using SendHelp.Server.Vertrag;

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

    /// <summary>Wann ein angebundenes Programm die Zeit zuerst als übernommen gemeldet hat.</summary>
    public DateTime? UebernommenUm { get; init; }
}

/// <summary>Erfasste Arbeitszeit je Kunde, als Grundlage für die Rechnung.</summary>
public sealed class Zeiten(Datenbank datenbank, TimeProvider uhr) {
    public const int MinutenHoechstens = 24 * 60;
    public const int WofuerZeichen = 200;
    private const string TagFormat = "yyyy-MM-dd";
    private const string UhrFormat = "HH:mm";

    /// <summary>Tage. So lange erfährt ein angebundenes Programm, dass eine Zeit gelöscht wurde.</summary>
    public const int EntferntMerken = 365;

    private const string Spalten = "SELECT z.*, k.name AS kunde, k.fremd_id AS kunde_fremd, k.projekt, b.name AS betreuer, b.mail AS betreuer_mail FROM zeiten z JOIN kunden k ON k.id = z.kunde_id LEFT JOIN betreuer b ON b.id = z.betreuer_id ";

    /// <param name="betreuer">Wer gearbeitet hat.</param>
    public void Eintragen(long kunde, Guid? meldung, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn = null, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        Eintragen(db, kunde, meldung, tag, minuten, wofuer, beginn, betreuer);
        tx.Commit();
    }

    /// <summary>Innerhalb einer Transaktion, die noch mehr tut, etwa die Uhr dazu löscht.</summary>
    internal static void Eintragen(SqliteConnection db, long kunde, Guid? meldung, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn, long? betreuer) {
        db.Ausfuehren("""
            INSERT INTO zeiten (kunde_id, meldung_id, tag, minuten, wofuer, beginn, kennung, betreuer_id, stand)
            VALUES ($kunde, $meldung, $tag, $minuten, $wofuer, $beginn, lower(hex(randomblob(8))), $wer, $stand)
            """, ("$beginn", Uhrtext(beginn)), ("$wer", betreuer), ("$stand", NaechsterStand(db)),
            ("$kunde", kunde), ("$meldung", meldung?.ToString()), ("$tag", Tagestext(tag)), ("$minuten", minuten),
            ("$wofuer", string.IsNullOrWhiteSpace(wofuer) ? null : wofuer.Trim()));
    }

    /// <summary>Jede Änderung bekommt einen eigenen Stand. Zwei Zeiten mit demselben könnte ein Abruf in Seiten nicht trennen.</summary>
    internal static long NaechsterStand(SqliteConnection db) => db.Wert<long>("UPDATE zaehler SET zeiten = zeiten + 1 RETURNING zeiten");

    public Zeiteintrag? Eintrag(long id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + "WHERE z.id = $id", Lesen, ("$id", id)).FirstOrDefault();
    }

    /// <summary>Ändert den Eintrag und hängt ihn in derselben Transaktion um. Geht eines nicht, bleibt alles beim Alten.</summary>
    /// <returns>Was dagegen spricht, oder null.</returns>
    public string? Aendern(long id, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn, long kunde, long? betreuer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (!Aendern(db, id, tag, minuten, wofuer, beginn)) {
            return "Der Eintrag ist schon abgerechnet.";
        }
        if (!Umhaengen(db, id, kunde, betreuer)) {
            return "Diesen Kunden oder Betreuer gibt es nicht mehr.";
        }
        tx.Commit();
        return null;
    }

    /// <returns>Falsch, wenn es den Eintrag nicht gibt oder er schon abgerechnet ist.</returns>
    public bool Aendern(long id, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geaendert = Aendern(db, id, tag, minuten, wofuer, beginn);
        tx.Commit();
        return geaendert;
    }

    private static bool Aendern(SqliteConnection db, long id, DateOnly tag, int minuten, string? wofuer, TimeOnly? beginn) =>
        db.Ausfuehren("UPDATE zeiten SET tag = $tag, minuten = $minuten, wofuer = $wofuer, beginn = $beginn, stand = $stand WHERE id = $id AND abgerechnet_um IS NULL",
            ("$beginn", Uhrtext(beginn)), ("$id", id), ("$tag", Tagestext(tag)), ("$minuten", minuten), ("$wofuer", string.IsNullOrWhiteSpace(wofuer) ? null : wofuer.Trim()),
            ("$stand", NaechsterStand(db))) == 1;

    /// <summary>Korrigiert, bei wem und von wem gearbeitet wurde. Der Bezug zu einer Meldung des alten Kunden fällt dabei weg.</summary>
    /// <returns>Falsch, wenn es Eintrag, Kunde oder Betreuer nicht gibt oder der Eintrag schon abgerechnet ist.</returns>
    public bool Umhaengen(long id, long kunde, long? betreuer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geaendert = Umhaengen(db, id, kunde, betreuer);
        tx.Commit();
        return geaendert;
    }

    private static bool Umhaengen(SqliteConnection db, long id, long kunde, long? betreuer) =>
        db.Ausfuehren("""
            UPDATE zeiten SET meldung_id = CASE WHEN kunde_id = $kunde THEN meldung_id END, kunde_id = $kunde, betreuer_id = $wer, stand = $stand
            WHERE id = $id AND abgerechnet_um IS NULL AND EXISTS (SELECT 1 FROM kunden WHERE id = $kunde)
              AND ($wer IS NULL OR EXISTS (SELECT 1 FROM betreuer WHERE id = $wer))
            """, ("$id", id), ("$kunde", kunde), ("$wer", betreuer), ("$stand", NaechsterStand(db))) == 1;

    /// <summary>Nimmt die noch nicht abgerechneten Zeiten zu Meldungen mit, die zu einem anderen Kunden gewandert sind.</summary>
    /// <param name="meldungen">Bedingung auf die Spalte meldung_id.</param>
    internal static void ZuKunde(SqliteConnection db, long kunde, string meldungen, params (string Name, object? Wert)[] werte) {
        foreach (var id in db.Zeilen($"SELECT id FROM zeiten WHERE abgerechnet_um IS NULL AND kunde_id <> $ziel AND meldung_id {meldungen}", z => z.GetInt64(0), [("$ziel", kunde), .. werte])) {
            db.Ausfuehren("UPDATE zeiten SET kunde_id = $kunde, stand = $stand WHERE id = $id", ("$id", id), ("$kunde", kunde), ("$stand", NaechsterStand(db)));
        }
    }

    /// <summary>
    /// Gibt Zeiten einen neuen Stand, an denen sich selbst nichts geändert hat, wohl aber etwas, das mit ihnen ausgeliefert
    /// wird: Name, Projekt oder Verknüpfung des Kunden, Name oder Adresse des Betreuers, die Meldung. Ohne das erführe ein
    /// angebundenes Programm davon nie, denn es fragt nur nach neueren Ständen.
    /// </summary>
    /// <param name="bedingung">Bedingung auf zeiten.</param>
    internal static void Anstossen(SqliteConnection db, string bedingung, params (string Name, object? Wert)[] werte) {
        db.Ausfuehren($"""
            UPDATE zeiten SET stand = (SELECT zeiten FROM zaehler) + nr.n
            FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY stand) AS n FROM zeiten WHERE {bedingung}) nr
            WHERE zeiten.id = nr.id
            """, werte);
        db.Ausfuehren("UPDATE zaehler SET zeiten = MAX(zeiten, COALESCE((SELECT MAX(stand) FROM zeiten), 0))");
    }

    /// <returns>Falsch, wenn es den Eintrag nicht gibt oder er schon abgerechnet ist.</returns>
    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        // Ein angebundenes Programm hat die Zeit vielleicht schon. Es erfährt beim nächsten Abruf, dass sie weg ist.
        var geloescht = db.Ausfuehren("""
            INSERT INTO zeiten_entfernt (stand, kennung, um) SELECT $stand, kennung, $um FROM zeiten WHERE id = $id AND abgerechnet_um IS NULL
            """, ("$id", id), ("$stand", NaechsterStand(db)), ("$um", uhr.GetUtcNow().UtcDateTime.Millisekunden())) == 1
            && db.Ausfuehren("DELETE FROM zeiten WHERE id = $id AND abgerechnet_um IS NULL", ("$id", id)) == 1;
        tx.Commit();
        return geloescht;
    }

    /// <param name="um">Null nimmt die Markierung zurück. Schon Abgerechnetes behält seinen Zeitpunkt.</param>
    public void Abrechnen(IEnumerable<long> ids, DateTime? um) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        foreach (var id in ids) {
            db.Ausfuehren("UPDATE zeiten SET abgerechnet_um = CASE WHEN $um IS NULL THEN NULL ELSE COALESCE(abgerechnet_um, $um) END, stand = $stand WHERE id = $id",
                ("$id", id), ("$um", um?.Millisekunden()), ("$stand", NaechsterStand(db)));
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
            db.Ausfuehren("UPDATE zeiten SET beginn = $beginn, stand = $stand WHERE id = $id AND beginn IS NULL",
                ("$id", id), ("$beginn", Uhrtext(beginn)), ("$stand", NaechsterStand(db)));
        }
        tx.Commit();
    }

    /// <summary>
    /// Für ein angebundenes Programm: alle Zeiten, die sich seit einem Stand geändert haben, die älteste Änderung zuerst.
    /// Stand 0 liefert alles. Gelöschte kommen nur mit ihrer Kennung.
    /// </summary>
    public AnbindungZeiten Seit(long seit, int hoechstens = 500) {
        using var db = datenbank.Oeffnen();
        // Zähler und Zeilen müssen zusammenpassen, sonst ginge eine Änderung dazwischen verloren.
        using var tx = db.BeginTransaction(deferred: true);
        var stand = db.Wert<long>("SELECT zeiten FROM zaehler");
        var zeilen = db.Zeilen($"{Spalten}WHERE z.stand > $seit ORDER BY z.stand LIMIT {hoechstens + 1}", z => {
            var e = Lesen(z);
            return new AnbindungZeit(e.Kennung, z.GetInt64(z.GetOrdinal("stand")), false, e.KundeId, e.Kunde, z.TextOderNull("kunde_fremd"), z.TextOderNull("projekt"),
                e.BetreuerId, e.Betreuer, e.BetreuerMail, e.Tag, Uhrtext(e.Beginn), e.Minuten, e.Wofuer, e.MeldungId, e.AbgerechnetUm, e.UebernommenUm);
        }, ("$seit", seit));
        zeilen.AddRange(db.Zeilen($"SELECT stand, kennung FROM zeiten_entfernt WHERE stand > $seit ORDER BY stand LIMIT {hoechstens + 1}",
            z => new AnbindungZeit(z.GetString(1), z.GetInt64(0), true), ("$seit", seit)));
        zeilen = [.. zeilen.OrderBy(z => z.Stand).Take(hoechstens + 1)];
        var weitere = zeilen.Count > hoechstens;
        if (weitere) {
            zeilen.RemoveAt(hoechstens);
            stand = zeilen[^1].Stand;
        }
        return new AnbindungZeiten(stand, weitere, zeilen);
    }

    /// <summary>
    /// Das angebundene Programm hat diese Zeiten. Das ist etwas anderes als abgerechnet und sperrt nichts: Eine spätere
    /// Änderung bekommt einen neuen Stand und kommt beim nächsten Abruf wieder.
    /// </summary>
    /// <returns>Wie viele der Kennungen es gibt.</returns>
    public int Uebernommen(IEnumerable<string> kennungen, DateTime um) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var anzahl = kennungen.Distinct().Sum(k => db.Ausfuehren("UPDATE zeiten SET uebernommen_um = COALESCE(uebernommen_um, $um) WHERE kennung = $kennung",
            ("$kennung", k), ("$um", um.Millisekunden())));
        tx.Commit();
        return anzahl;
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
        // Neue Spalten nur hinten: Wer die Datei schon weiterverarbeitet, findet die bisherigen an ihrem Platz.
        var text = new StringBuilder("Datum;Kunde;Minuten;Stunden;Wofür;Betreuer;Beginn;Abgerechnet am;Zu einer Meldung\r\n");
        foreach (var z in zeiten) {
            text.Append(z.Tag.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(';').Append(Feld(z.Kunde)).Append(';')
                .Append(z.Minuten).Append(';').Append((z.Minuten / 60m).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')).Append(';')
                .Append(Feld(z.Wofuer ?? "")).Append(';').Append(Feld(z.Betreuer ?? "")).Append(';').Append(Uhrtext(z.Beginn)).Append(';')
                .Append(z.AbgerechnetUm?.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(';').Append(z.MeldungId is null ? "nein" : "ja").Append("\r\n");
        }
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>Beginnt ein Text wie eine Formel, würde Excel ihn ausführen. Der Apostroph davor verhindert das.</summary>
    internal static string Feld(string text) =>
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
        Betreuer = z.TextOderNull("betreuer"), BetreuerMail = z.TextOderNull("betreuer_mail"), UebernommenUm = z.ZeitOderNull("uebernommen_um"),
    };
}
