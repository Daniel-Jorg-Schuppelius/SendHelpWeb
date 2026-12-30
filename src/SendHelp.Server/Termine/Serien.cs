using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

public enum Takt { Woche, ZweiWochen, Monat, MonatWochentag, Quartal, Halbjahr, Jahr }

/// <param name="Beginn">Erster Termin in Ortszeit. Alle weiteren werden von hier aus gezählt, damit der 31. nach dem Februar der 31. bleibt.</param>
/// <param name="Verschieben">Fällt ein Termin auf einen freien Tag, rückt er auf den nächsten Tag mit Service.</param>
/// <param name="Bis">Letzter möglicher Tag, oder null ohne Ende.</param>
/// <param name="Naechste">Nummer des ersten noch nicht eingetragenen Termins.</param>
public sealed record Serie(
    long Id, long KundeId, DateTime Beginn, int Minuten, Terminart Art, string? Titel, string? Notiz, Takt Takt, bool Verschieben, DateOnly? Bis, int Naechste) {

    /// <summary>Der Tag nach dem Kalender, noch ohne Rücksicht auf Feiertage.</summary>
    public DateOnly Tag(int nr) {
        var erster = DateOnly.FromDateTime(Beginn);
        return Takt switch {
            Takt.Woche => erster.AddDays(7 * nr),
            Takt.ZweiWochen => erster.AddDays(14 * nr),
            Takt.MonatWochentag => GleicherWochentag(erster, nr),
            Takt.Quartal => erster.AddMonths(3 * nr),
            Takt.Halbjahr => erster.AddMonths(6 * nr),
            Takt.Jahr => erster.AddYears(nr),
            _ => erster.AddMonths(nr),
        };
    }

    /// <summary>Der zweite Dienstag bleibt der zweite Dienstag. Aus einem fünften wird der letzte, denn den fünften hat nicht jeder Monat.</summary>
    private static DateOnly GleicherWochentag(DateOnly erster, int monate) {
        var monat = new DateOnly(erster.Year, erster.Month, 1).AddMonths(monate);
        var tag = monat.AddDays(((int)erster.DayOfWeek - (int)monat.DayOfWeek + 7) % 7).AddDays((erster.Day - 1) / 7 * 7);
        return tag.Month == monat.Month ? tag : tag.AddDays(-7);
    }

    /// <summary>Wochentage hat der Betreuer selbst gewählt, dort zählen nur Feiertage und Urlaub als frei.</summary>
    private bool NachWochentag => Takt is Takt.Woche or Takt.ZweiWochen or Takt.MonatWochentag;

    /// <returns>Beginn in UTC, oder null, wenn der Termin ausfällt, weil bis zum nächsten alles frei ist.</returns>
    public DateTime? Um(int nr, Servicezeiten zeiten) {
        var tag = Tag(nr);
        // Den ersten hat der Betreuer genau so gewollt.
        if (Verschieben && nr > 0 && (NachWochentag ? zeiten.Frei(tag) is not null : !zeiten.IstServicetag(tag))) {
            var naechster = Tag(nr + 1);
            do {
                tag = tag.AddDays(1);
            } while (tag < naechster && !zeiten.IstServicetag(tag));
            // Auch nicht über das Ende der Reihe hinaus: Der letzte Termin fiele sonst auf einen Tag nach dem genannten Ende.
            if (tag >= naechster || tag > Bis) {
                return null;
            }
        }
        return zeiten.Utc(tag.ToDateTime(TimeOnly.FromDateTime(Beginn)));
    }
}

/// <summary>
/// Wiederkehrende Termine. Jeder steht für sich in der Terminliste, damit er sich einzeln verlegen, absagen und abhaken lässt;
/// eingetragen wird gut ein Jahr im Voraus.
/// </summary>
public sealed class Serien(Datenbank datenbank, Servicezeiten zeiten, TimeProvider uhr) {
    /// <summary>Etwas mehr als ein Jahr, damit auch bei jährlichen immer der nächste dasteht.</summary>
    private const int TageVoraus = 400;
    private const string OrtFormat = "yyyy-MM-dd'T'HH:mm";

    private DateOnly Heute => DateOnly.FromDateTime(zeiten.Ortszeit(uhr.GetUtcNow().UtcDateTime));

    public Serie? Lesen(long id) {
        using var db = datenbank.Oeffnen();
        return Lesen(db, id);
    }

    /// <summary>Alle weiteren Termine, die diese Reihe bekäme.</summary>
    public List<DateTime> Vorschau(DateTime beginn, Takt takt, bool verschieben, DateOnly? bis) {
        var s = new Serie(0, 0, zeiten.Ortszeit(beginn), 0, Terminart.VorOrt, null, null, takt, verschieben, bis, 1);
        return [.. Faellige(s).Where(f => f.Um is not null).Select(f => f.Um!.Value)];
    }

    /// <summary>Macht einen Termin zum ersten einer Reihe.</summary>
    public void Beginnen(long termin, Takt takt, bool verschieben, DateOnly? bis) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        Beginnen(db, termin, takt, verschieben, bis);
        tx.Commit();
    }

    /// <summary>Überträgt einen schon geänderten Termin auf alle folgenden seiner Reihe. Vergangene und erledigte bleiben, wie sie sind.</summary>
    /// <param name="vorher">Beginn vor der Änderung.</param>
    /// <param name="takt">Null beendet die Reihe mit diesem Termin.</param>
    public void AbHierAendern(long termin, DateTime vorher, Takt? takt, bool verschieben, DateOnly? bis) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (Stelle(db, termin) is not { } stelle) {
            return;
        }
        var (s, nr, beginn) = stelle;
        var ort = zeiten.Ortszeit(beginn);
        if (takt == s.Takt && ort.Date == zeiten.Ortszeit(vorher).Date) {
            // Derselbe Rhythmus: Einzeln abgesagte bleiben abgesagt.
            db.Ausfuehren("""
                UPDATE serien SET (minuten, art, titel, notiz, betreuer_id) = (SELECT minuten, art, titel, notiz, betreuer_id FROM termine WHERE id = $termin),
                    beginn = $beginn, verschieben = $verschieben, bis = $bis WHERE id = $id
                """, ("$termin", termin), ("$id", s.Id), ("$beginn", Ort(s.Beginn.Date + ort.TimeOfDay)), ("$verschieben", verschieben ? 1 : 0), ("$bis", Tagestext(bis)));
            s = Lesen(db, s.Id)!;
            foreach (var folgende in db.Zeilen("SELECT serie_nr FROM termine WHERE serie_id = $id AND serie_nr > $nr AND erledigt = 0",
                         z => z.GetInt32(0), ("$id", s.Id), ("$nr", nr))) {
                if (s.Um(folgende, zeiten) is { } um && (s.Bis is null || s.Tag(folgende) <= s.Bis)) {
                    db.Ausfuehren("""
                        UPDATE termine SET beginn = $um, (minuten, art, titel, notiz, betreuer_id) = (SELECT minuten, art, titel, notiz, betreuer_id FROM serien WHERE id = $id)
                        WHERE serie_id = $id AND serie_nr = $nr
                        """, ("$id", s.Id), ("$nr", folgende), ("$um", um.Millisekunden()));
                } else {
                    db.Ausfuehren("DELETE FROM termine WHERE serie_id = $id AND serie_nr = $nr", ("$id", s.Id), ("$nr", folgende));
                }
            }
            // Wurde das Ende vorgezogen, geht es nach einer späteren Verlängerung dort weiter.
            var ende = nr + 1;
            while (ende < s.Naechste && (s.Bis is null || s.Tag(ende) <= s.Bis)) {
                ende++;
            }
            db.Ausfuehren("UPDATE serien SET naechste = $ende WHERE id = $id", ("$id", s.Id), ("$ende", ende));
            Eintragen(db, s with { Naechste = ende });
        } else {
            Beenden(db, s, nr + 1);
            if (takt is { } neu) {
                Beginnen(db, termin, neu, verschieben, bis);
            }
        }
        tx.Commit();
    }

    /// <summary>Sagt einen Termin und alle folgenden ab.</summary>
    public void AbHierAbsagen(long termin) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (Stelle(db, termin) is { } stelle) {
            Beenden(db, stelle.Serie, stelle.Nr);
        }
        tx.Commit();
    }

    /// <summary>Trägt ein, was seit dem letzten Mal in das kommende Jahr gerückt ist.</summary>
    public void Fortschreiben() {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        foreach (var s in db.Zeilen("SELECT * FROM serien WHERE bis IS NULL OR bis >= $heute", Lesen, ("$heute", Zeiten.Tagestext(Heute)))) {
            Eintragen(db, s);
        }
        tx.Commit();
    }

    private static void Beenden(SqliteConnection db, Serie s, int abNr) {
        db.Ausfuehren("DELETE FROM termine WHERE serie_id = $id AND serie_nr >= $nr AND erledigt = 0", ("$id", s.Id), ("$nr", abNr));
        db.Ausfuehren("UPDATE serien SET bis = $bis, naechste = MIN(naechste, $nr) WHERE id = $id",
            ("$id", s.Id), ("$nr", abNr), ("$bis", Zeiten.Tagestext(s.Tag(abNr).AddDays(-1))));
    }

    private void Beginnen(SqliteConnection db, long termin, Takt takt, bool verschieben, DateOnly? bis) {
        var beginn = db.Zeilen("SELECT beginn FROM termine WHERE id = $id", z => z.Zeit("beginn"), ("$id", termin));
        if (beginn.Count == 0) {
            return;
        }
        var id = db.Wert<long>("""
            INSERT INTO serien (kunde_id, beginn, minuten, art, titel, notiz, takt, verschieben, bis, naechste, betreuer_id)
            SELECT kunde_id, $beginn, minuten, art, titel, notiz, $takt, $verschieben, $bis, 1, betreuer_id FROM termine WHERE id = $id RETURNING id
            """, ("$id", termin), ("$beginn", Ort(zeiten.Ortszeit(beginn[0]))), ("$takt", takt.ToString()), ("$verschieben", verschieben ? 1 : 0), ("$bis", Tagestext(bis)));
        db.Ausfuehren("UPDATE termine SET serie_id = $serie, serie_nr = 0 WHERE id = $id", ("$serie", id), ("$id", termin));
        Eintragen(db, Lesen(db, id)!);
    }

    private void Eintragen(SqliteConnection db, Serie s) {
        var naechste = s.Naechste;
        var jetzt = uhr.GetUtcNow().UtcDateTime;
        foreach (var (nr, um) in Faellige(s)) {
            naechste = nr + 1;
            // Vergangenes nachzutragen hülfe niemandem, es stünde nur als vergessen da.
            if (um is { } beginn && beginn > jetzt) {
                db.Ausfuehren("""
                    INSERT OR IGNORE INTO termine (kunde_id, beginn, minuten, art, titel, notiz, serie_id, serie_nr, betreuer_id)
                    SELECT kunde_id, $beginn, minuten, art, titel, notiz, id, $nr, betreuer_id FROM serien WHERE id = $id
                    """, ("$id", s.Id), ("$nr", nr), ("$beginn", beginn.Millisekunden()));
            }
        }
        db.Ausfuehren("UPDATE serien SET naechste = $naechste WHERE id = $id", ("$id", s.Id), ("$naechste", naechste));
    }

    private IEnumerable<(int Nr, DateTime? Um)> Faellige(Serie s) {
        var ende = Heute.AddDays(TageVoraus);
        for (var nr = s.Naechste; s.Tag(nr) is var tag && tag <= ende && (s.Bis is null || tag <= s.Bis); nr++) {
            yield return (nr, s.Um(nr, zeiten));
        }
    }

    private static (Serie Serie, int Nr, DateTime Beginn)? Stelle(SqliteConnection db, long termin) =>
        db.Zeilen("SELECT serie_id, serie_nr, beginn FROM termine WHERE id = $id AND serie_id IS NOT NULL",
            z => (Id: z.GetInt64(0), Nr: z.GetInt32(1), Beginn: z.Zeit("beginn")), ("$id", termin)) is [var t] ? (Lesen(db, t.Id)!, t.Nr, t.Beginn) : null;

    private static Serie? Lesen(SqliteConnection db, long id) => db.Zeilen("SELECT * FROM serien WHERE id = $id", Lesen, ("$id", id)).FirstOrDefault();

    private static Serie Lesen(SqliteDataReader z) => new(
        z.GetInt64(0), z.GetInt64(1), DateTime.ParseExact(z.Text("beginn"), OrtFormat, CultureInfo.InvariantCulture), z.GetInt32(z.GetOrdinal("minuten")),
        Enum.Parse<Terminart>(z.Text("art")), z.TextOderNull("titel"), z.TextOderNull("notiz"), Enum.Parse<Takt>(z.Text("takt")),
        z.GetInt64(z.GetOrdinal("verschieben")) != 0, Zeiten.TagLesen(z.TextOderNull("bis")), z.GetInt32(z.GetOrdinal("naechste")));

    private static string Ort(DateTime ort) => ort.ToString(OrtFormat, CultureInfo.InvariantCulture);

    private static string? Tagestext(DateOnly? tag) => tag is { } t ? Zeiten.Tagestext(t) : null;
}

/// <summary>Hält die Reihen gut ein Jahr im Voraus gefüllt.</summary>
public sealed class Serienpflege(Serien serien, ILogger<Serienpflege> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var takt = new PeriodicTimer(TimeSpan.FromHours(6));
        do {
            try {
                serien.Fortschreiben();
            } catch (Exception e) when (e is not OperationCanceledException) {
                log.LogError(e, "Wiederkehrende Termine ließen sich nicht eintragen, neuer Versuch in sechs Stunden");
            }
        } while (await takt.WaitForNextTickAsync(stoppingToken));
    }
}
