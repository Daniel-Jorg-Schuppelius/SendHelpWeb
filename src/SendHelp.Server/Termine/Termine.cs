using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

[System.Text.Json.Serialization.JsonConverter(typeof(Vertrag.KleinbuchstabenConverter<Terminart>))]
public enum Terminart { VorOrt, Fernwartung, Telefon }

/// <param name="Titel">Schreibt der Betreuer, der Kunde sieht ihn nicht.</param>
/// <param name="Mitgeteilt">Der Kunde hat diesen Termin in seiner Meldung gesehen und muss von einer Absage erfahren.</param>
/// <param name="Mitteilbar">Es gibt noch eine offene Meldung, in der der Kunde etwas davon lesen kann.</param>
/// <param name="SerieId">Gehört zu einer Reihe wiederkehrender Termine.</param>
/// <param name="Meldungstext">Dient als Titel, solange es die Meldung gibt, und wird nie in den Termin kopiert.</param>
public sealed record Termin(
    long Id, long KundeId, string Kunde, Guid? MeldungId, DateTime Beginn, int Minuten, Terminart Art,
    string? Titel, string? Notiz, bool Mitgeteilt, bool Erledigt, bool Mitteilbar, string? Meldungstext, long? SerieId) {
    /// <summary>Wessen Termin es ist. Null bei Terminen von früher, als es mehrere Betreuer gab und keiner eingetragen wurde.</summary>
    public long? BetreuerId { get; init; }
    public string? Betreuer { get; init; }

    public DateTime Ende => Beginn.AddMinutes(Minuten);
    public string? Worum => Titel ?? Meldungstext;
}

/// <summary>Vereinbarte Termine, mit oder ohne Meldung.</summary>
public sealed class Termine(Datenbank datenbank, TimeProvider uhr) {
    public const int TitelZeichen = 200;
    public const int MinutenHoechstens = 24 * 60;

    /// <summary>So lange vorher steht er mit Ton im Leitstand.</summary>
    public static readonly TimeSpan Vorlauf = TimeSpan.FromMinutes(15);

    private const string Spalten = """
        SELECT t.*, k.name AS kunde, k.fremd_id AS kunde_fremd, b.name AS betreuer, b.mail AS betreuer_mail, m.text AS meldungstext,
               m.id IS NOT NULL AND m.herkunft IS NULL AND m.status <> 'Erledigt' AS mitteilbar
        FROM termine t JOIN kunden k ON k.id = t.kunde_id LEFT JOIN meldungen m ON m.id = t.meldung_id LEFT JOIN betreuer b ON b.id = t.betreuer_id
        """ + " ";

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <param name="id">Null legt einen neuen an.</param>
    /// <param name="betreuer">Wessen Termin es ist. Null lässt beim Ändern den bisherigen stehen.</param>
    /// <returns>Die Nummer, oder null, wenn es den Termin, den Kunden oder dessen Meldung nicht gibt.</returns>
    public long? Speichern(long? id, long kunde, Guid? meldung, DateTime beginn, int minuten, Terminart art, string? titel, string? notiz, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(id is null ? """
            INSERT INTO termine (kunde_id, meldung_id, beginn, minuten, art, titel, notiz, betreuer_id)
            SELECT id, $meldung, $beginn, $minuten, $art, $titel, $notiz, $wer FROM kunden WHERE id = $kunde AND ($meldung IS NULL OR EXISTS
                (SELECT 1 FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id WHERE m.id = $meldung AND a.kunde_id = $kunde))
            RETURNING id
            """ : """
            UPDATE termine SET beginn = $beginn, minuten = $minuten, art = $art, titel = $titel, notiz = $notiz, betreuer_id = COALESCE($wer, betreuer_id)
            WHERE id = $id RETURNING id
            """, z => (long?)z.GetInt64(0), ("$wer", betreuer),
            ("$id", id), ("$kunde", kunde), ("$meldung", meldung?.ToString()), ("$beginn", beginn.Millisekunden()), ("$minuten", minuten),
            ("$art", art.ToString()), ("$titel", Leer(titel)), ("$notiz", Leer(notiz))).FirstOrDefault();
    }

    private static string? Leer(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Nimmt die Termine zu Meldungen mit, die zu einem anderen Kunden gewandert sind. Gehört einer davon zu einer Reihe,
    /// wandert die ganze Reihe: Sonst blieben die Folgetermine und alle künftigen beim alten Kunden.
    /// </summary>
    /// <param name="meldungen">Bedingung auf die Spalte meldung_id.</param>
    internal static void ZuKunde(SqliteConnection db, long kunde, string meldungen, params (string Name, object? Wert)[] werte) {
        (string, object?)[] alle = [("$ziel", kunde), .. werte];
        var reihen = $"IN (SELECT serie_id FROM termine WHERE serie_id IS NOT NULL AND meldung_id {meldungen})";
        db.Ausfuehren($"UPDATE serien SET kunde_id = $ziel WHERE kunde_id <> $ziel AND id {reihen}", alle);
        db.Ausfuehren($"UPDATE termine SET kunde_id = $ziel WHERE kunde_id <> $ziel AND (meldung_id {meldungen} OR serie_id {reihen})", alle);
    }

    /// <summary>Neuer Stand für Termine, bei denen sich nur der mitgelieferte Name von Kunde oder Betreuer geändert hat.</summary>
    /// <param name="bedingung">Bedingung auf termine.</param>
    internal static void Anstossen(SqliteConnection db, string bedingung, params (string Name, object? Wert)[] werte) =>
        db.Ausfuehren($"UPDATE termine SET stand = stand WHERE {bedingung}", werte); // Den Stand vergibt der Auslöser termine_anders.

    public void MitgeteiltSetzen(long id) => Setzen(id, "mitgeteilt = 1");

    /// <summary>Hakt ab und trägt in derselben Transaktion die Zeit dazu ein.</summary>
    /// <returns>Falsch, wenn er schon abgehakt war: Ein doppelter Klick trägt die Zeit nicht zweimal ein.</returns>
    public bool Erledigen(long id, Action<SqliteConnection>? dazu = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var neu = db.Ausfuehren("UPDATE termine SET erledigt = 1 WHERE id = $id AND erledigt = 0", ("$id", id)) == 1;
        if (neu) {
            dazu?.Invoke(db);
        }
        tx.Commit();
        return neu;
    }

    /// <summary>Nimmt den Haken zurück. Eine dabei eingetragene Zeit bleibt stehen und lässt sich bei den Zeiten löschen.</summary>
    public void WiederOffen(long id) => Setzen(id, "erledigt = 0");

    private void Setzen(long id, string was) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren($"UPDATE termine SET {was} WHERE id = $id", ("$id", id));
    }

    public void Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM termine WHERE id = $id", ("$id", id));
    }

    public Termin? Lesen(long id) => Holen("t.id = $id", ("$id", id)).FirstOrDefault();

    public List<Termin> Zwischen(DateTime von, DateTime bis) =>
        Holen("t.beginn >= $von AND t.beginn < $bis", ("$von", von.Millisekunden()), ("$bis", bis.Millisekunden()));

    /// <summary>Was in dieser Zeit schon liegt.</summary>
    /// <param name="ausserSerie">Reihe, deren Termine gerade alle geändert werden.</param>
    /// <param name="betreuer">Nur dessen Termine und die ohne Betreuer. Null nimmt alle.</param>
    public List<Termin> Ueberschneidungen(DateTime beginn, int minuten, long? ausser, long? ausserSerie = null, long? betreuer = null) =>
        Holen($"t.erledigt = 0 AND t.beginn < $bis AND t.beginn + t.minuten * 60000 > $von AND t.id IS NOT $ausser AND ($serie IS NULL OR t.serie_id IS NOT $serie) AND {Eigene}",
            ("$serie", ausserSerie), ("$wer", betreuer), ("$von", beginn.Millisekunden()), ("$bis", beginn.AddMinutes(minuten).Millisekunden()), ("$ausser", ausser));

    /// <summary>Offene bis zum Ende des Tages, auch vergessene der letzten Woche. Ist nichts dabei, der nächste in den kommenden sieben Tagen.</summary>
    /// <param name="betreuer">Nur dessen Termine und die ohne Betreuer. Null nimmt alle.</param>
    public List<Termin> Anstehend(DateTime tagesende, long? betreuer = null) {
        var liste = Holen($"t.erledigt = 0 AND t.beginn >= $von AND t.beginn < $bis AND {Eigene}", ("$wer", betreuer),
            ("$von", Jetzt.AddDays(-7).Millisekunden()), ("$bis", tagesende.AddDays(7).Millisekunden()));
        var heute = liste.Where(t => t.Beginn < tagesende).ToList();
        return heute.Count > 0 ? heute : [.. liste.Take(1)];
    }

    /// <summary>Nummern der Termine, die gleich beginnen.</summary>
    /// <param name="betreuer">Nur dessen Termine und die ohne Betreuer. Null nimmt alle.</param>
    public List<long> Gleich(long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen($"SELECT id FROM termine t WHERE erledigt = 0 AND beginn > $jetzt AND beginn <= $bis AND {Eigene} ORDER BY beginn", z => z.GetInt64(0),
            ("$wer", betreuer), ("$jetzt", Jetzt.Millisekunden()), ("$bis", (Jetzt + Vorlauf).Millisekunden()));
    }

    /// <summary>Alle offenen eines Kunden, auf Wunsch dahinter die letzten erledigten.</summary>
    /// <param name="jeReihe">Von wiederkehrenden nur den nächsten und was davor vergessen wurde.</param>
    public List<Termin> ZumKunden(long kunde, int erledigte = 0, bool jeReihe = false) => [
        .. Holen($"t.kunde_id = $kunde AND t.erledigt = 0{(jeReihe ? """
             AND (t.serie_id IS NULL OR t.beginn <= COALESCE(
                (SELECT MIN(n.beginn) FROM termine n WHERE n.serie_id = t.serie_id AND n.erledigt = 0 AND n.beginn >= $jetzt), $jetzt))
            """ : "")}", ("$kunde", kunde), ("$jetzt", Jetzt.Millisekunden())),
        .. Holen("t.kunde_id = $kunde AND t.erledigt = 1", ("$kunde", kunde)).AsEnumerable().Reverse().Take(erledigte)];

    /// <summary>Die offenen einer Reihe ab jetzt.</summary>
    public List<Termin> DerReihe(long serie) =>
        Holen("t.serie_id = $serie AND t.erledigt = 0 AND t.beginn >= $jetzt", ("$serie", serie), ("$jetzt", Jetzt.Millisekunden()));

    /// <summary>Was einen Betreuer angeht: seine Termine und die, bei denen keiner steht.</summary>
    private const string Eigene = "($wer IS NULL OR t.betreuer_id IS NULL OR t.betreuer_id = $wer)";

    /// <summary>
    /// Für ein angebundenes Programm: alle Termine, die sich seit einem Stand geändert haben, die älteste Änderung zuerst.
    /// Gelöschte und abgesagte kommen nur mit ihrer Kennung.
    /// </summary>
    /// <param name="adresse">Unter der die Webübersicht erreichbar ist.</param>
    public Vertrag.AnbindungTermine Seit(long seit, string? adresse, int hoechstens = 500) {
        var anfang = (adresse ?? "").TrimEnd('/');
        using var db = datenbank.Oeffnen();
        // Zähler und Zeilen müssen zusammenpassen, sonst ginge eine Änderung dazwischen verloren.
        using var tx = db.BeginTransaction(deferred: true);
        var stand = db.Wert<long>("SELECT termine FROM zaehler");
        var zeilen = db.Zeilen($"{Spalten}WHERE t.stand > $seit ORDER BY t.stand LIMIT {hoechstens + 1}", z => {
            var t = Lesen(z);
            return new Vertrag.AnbindungTermin(z.Text("kennung"), z.GetInt64(z.GetOrdinal("stand")), false, t.KundeId, t.Kunde, z.TextOderNull("kunde_fremd"),
                t.BetreuerId, t.Betreuer, z.TextOderNull("betreuer_mail"), t.Beginn, t.Minuten, t.Art, t.Titel, t.Notiz, t.Erledigt, t.SerieId is not null, t.MeldungId,
                string.Create(CultureInfo.InvariantCulture, $"{anfang}/termin/{t.Id}"));
        }, ("$seit", seit));
        zeilen.AddRange(db.Zeilen($"SELECT stand, kennung FROM termine_entfernt WHERE stand > $seit ORDER BY stand LIMIT {hoechstens + 1}",
            z => new Vertrag.AnbindungTermin(z.GetString(1), z.GetInt64(0), true), ("$seit", seit)));
        zeilen = [.. zeilen.OrderBy(z => z.Stand).Take(hoechstens + 1)];
        var weitere = zeilen.Count > hoechstens;
        if (weitere) {
            zeilen.RemoveAt(hoechstens);
            stand = zeilen[^1].Stand;
        }
        return new Vertrag.AnbindungTermine(stand, weitere, zeilen);
    }

    private List<Termin> Holen(string bedingung, params (string, object?)[] werte) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen($"{Spalten}WHERE {bedingung} ORDER BY t.beginn, t.id", Lesen, werte);
    }

    private static Termin Lesen(SqliteDataReader z) {
        bool Ja(string spalte) => z.GetInt64(z.GetOrdinal(spalte)) != 0;
        return new(z.GetInt64(0), z.GetInt64(1), z.Text("kunde"), z.TextOderNull("meldung_id") is { } id ? Guid.Parse(id) : null, z.Zeit("beginn"),
            z.GetInt32(z.GetOrdinal("minuten")), Enum.Parse<Terminart>(z.Text("art")), z.TextOderNull("titel"), z.TextOderNull("notiz"),
            Ja("mitgeteilt"), Ja("erledigt"), Ja("mitteilbar"), z.TextOderNull("meldungstext"),
            z.IsDBNull(z.GetOrdinal("serie_id")) ? null : z.GetInt64(z.GetOrdinal("serie_id"))) {
            BetreuerId = z.IsDBNull(z.GetOrdinal("betreuer_id")) ? null : z.GetInt64(z.GetOrdinal("betreuer_id")), Betreuer = z.TextOderNull("betreuer"),
        };
    }

    /// <summary>
    /// Für Outlook und andere Kalender. Der Meldungstext bleibt draußen, denn ab hier löscht ihn keine Frist mehr.
    /// </summary>
    public byte[] AlsKalender(params IReadOnlyList<Termin> termine) {
        static string Um(DateTime utc) => utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        static string Text(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal).ReplaceLineEndings("\\n");
        var zeilen = new List<string> {
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//SendHelp//Termine//DE", "METHOD:PUBLISH",
        };
        foreach (var t in termine) {
            zeilen.AddRange(["BEGIN:VEVENT",
                string.Create(CultureInfo.InvariantCulture, $"UID:termin-{t.Id}@sendhelp"), $"DTSTAMP:{Um(Jetzt)}", $"DTSTART:{Um(t.Beginn)}", $"DTEND:{Um(t.Ende)}",
                $"SUMMARY:{Text(t.Titel is null ? t.Kunde : $"{t.Kunde}: {t.Titel}")}"]);
            if (t.Notiz is not null) {
                zeilen.Add($"DESCRIPTION:{Text(t.Notiz)}");
            }
            zeilen.Add("END:VEVENT");
        }
        zeilen.Add("END:VCALENDAR");
        return Encoding.UTF8.GetBytes(string.Concat(zeilen.Select(z => Umbrechen(z) + "\r\n")));
    }

    /// <summary>Der Standard erlaubt höchstens 75 Byte je Zeile, die Fortsetzung beginnt mit einem Leerzeichen.</summary>
    private static string Umbrechen(string zeile) {
        var (text, laenge) = (new StringBuilder(), 0);
        foreach (var zeichen in zeile.EnumerateRunes()) {
            if (laenge + zeichen.Utf8SequenceLength > 75) {
                text.Append("\r\n ");
                laenge = 1;
            }
            text.Append(zeichen);
            laenge += zeichen.Utf8SequenceLength;
        }
        return text.ToString();
    }
}
