using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>Alle Fristen in Tagen. Die Diagnose zählt ab "erledigt", das Höchstalter ab dem Eingang. Das Bild verschwindet schon beim Erledigen.</summary>
public sealed class Loeschfristen {
    /// <summary>Ab dem Eingang und auch bei offenen Meldungen, falls jemand das Erledigen vergisst.</summary>
    public int BildHoechstens { get; set; } = 90;
    public int Diagnose { get; set; } = 30;
    public int DiagnoseHoechstens { get; set; } = 90;

    /// <summary>Ab dem letzten Statuswechsel, auch bei offenen Meldungen.</summary>
    public int Meldung { get; set; } = 365;

    /// <summary>Ab der letzten Verbindung und nur ohne Meldungen. Ein laufender Client verbindet sich täglich.</summary>
    public int Arbeitsplatz { get; set; } = 365;

    /// <summary>Erfasste Zeiten, ab dem Tag der Arbeit. Drei Jahre, damit sich eine Rechnung noch erklären lässt.</summary>
    public int Zeit { get; set; } = 1095;

    /// <summary>Termine, ab ihrem Beginn.</summary>
    public int Termin { get; set; } = 365;

    /// <summary>Zugriffsprotokoll mit den Adressen der Besucher. Mindestens zwei, denn der laufende Tag muss bleiben.</summary>
    public int Zugriff { get; set; } = 30;

    public string? Fehler() => Zugriff < 2 ? "Das Zugriffsprotokoll braucht mindestens zwei Tage." : Zeit < 1 || Termin < 1 || Diagnose < 1 || Meldung < 1 || BildHoechstens < 1 || DiagnoseHoechstens < 1 || Arbeitsplatz < 1
        ? "Löschfristen müssen mindestens einen Tag betragen." : null;
}

public sealed record Geloescht(int Bilder, int Diagnosen, int Meldungen, int Sitzungen, int Arbeitsplaetze = 0, int Zeiten = 0, int Termine = 0, int Geraete = 0) {
    public bool Etwas => this != new Geloescht(0, 0, 0, 0);
}

/// <summary>Löscht stündlich, was seine Frist überschritten hat, und zwar auch aus den freien Seiten der Datei.</summary>
public sealed class Loeschung(Datenbank datenbank, Loeschfristen fristen, Zugriffsprotokoll zugriffe, TimeProvider uhr, ILogger<Loeschung> log) : BackgroundService {
    /// <summary>Tage. Länger läuft kein Empfänger ohne einen einzigen Abruf, und ein neu gestarteter fängt von vorn an.</summary>
    private const int EntferntMerken = 30;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var takt = new PeriodicTimer(TimeSpan.FromHours(1));
        do {
            // Für sich, damit ein Fehler in der Datenbank die Adressen nicht über ihre Frist hinaus liegen lässt.
            try {
                zugriffe.Aufraeumen();
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                log.LogError(e, "Alte Zugriffsprotokolle ließen sich nicht löschen, neuer Versuch in einer Stunde");
            }
            try {
                if (Loeschen() is { Etwas: true } g) {
                    log.LogInformation("Fristen abgelaufen, gelöscht: {Bilder} Bilder, {Diagnosen} Diagnosen, {Meldungen} Meldungen, {Sitzungen} Sitzungen, {Arbeitsplaetze} Arbeitsplätze, {Zeiten} Zeiten, {Termine} Termine, {Geraete} PCs",
                        g.Bilder, g.Diagnosen, g.Meldungen, g.Sitzungen, g.Arbeitsplaetze, g.Zeiten, g.Termine, g.Geraete);
                }
            } catch (Exception e) when (e is not OperationCanceledException) {
                log.LogError(e, "Das Löschen ist gescheitert und wird in einer Stunde wiederholt");
            }
        } while (await takt.WaitForNextTickAsync(stoppingToken));
    }

    internal Geloescht Loeschen() {
        var jetzt = uhr.GetUtcNow().UtcDateTime;
        (string, object?) Vor(string name, int tage) => (name, jetzt.AddDays(-tage).Millisekunden());
        const string erledigtVor = "status = 'Erledigt' AND status_um <= ";

        using var db = datenbank.Oeffnen();
        Geloescht ergebnis;
        using (var tx = db.BeginTransaction()) {
            // Der Empfänger zeigt Bild und AnyDesk-Ziele an. Ein neuer Stand sagt ihm, dass sie weg sind; nur bei
            // offenen Meldungen, Erledigtes hat er nicht mehr in der Liste.
            db.Ausfuehren("""
                UPDATE meldungen SET stand = (SELECT stand FROM zaehler) + nr.n
                FROM (SELECT m.id, ROW_NUMBER() OVER (ORDER BY m.stand) AS n
                      FROM meldungen m LEFT JOIN screenshots s ON s.meldung_id = m.id
                      WHERE m.status <> 'Erledigt' AND (s.meldung_id IS NOT NULL AND m.eingegangen_um <= $bild
                                                        OR m.diagnose IS NOT NULL AND m.eingegangen_um <= $diagnose)) nr
                WHERE meldungen.id = nr.id
                """, Vor("$bild", fristen.BildHoechstens), Vor("$diagnose", fristen.DiagnoseHoechstens));
            db.Ausfuehren("UPDATE zaehler SET stand = MAX(stand, COALESCE((SELECT MAX(stand) FROM meldungen), 0))");
            // Erledigte haben ihr Bild schon verloren. Hier geht es um Bestände aus Versionen, die es noch sieben Tage aufhoben.
            var bilder = db.Ausfuehren("""
                DELETE FROM screenshots WHERE meldung_id IN
                    (SELECT id FROM meldungen WHERE status = 'Erledigt' OR eingegangen_um <= $hoechstens)
                """, Vor("$hoechstens", fristen.BildHoechstens));
            var diagnosen = db.Ausfuehren($"""
                UPDATE meldungen SET diagnose = NULL, kurz = NULL WHERE diagnose IS NOT NULL AND ({erledigtVor} $diagnose OR eingegangen_um <= $hoechstens)
                """, Vor("$diagnose", fristen.Diagnose), Vor("$hoechstens", fristen.DiagnoseHoechstens));
            var meldungen = MeldungenEntfernen(db, jetzt, "status_um <= $meldung", Vor("$meldung", fristen.Meldung));
            // Gesperrte bleiben: Mit der Zeile verschwände die Sperre, und derselbe Benutzer könnte sich neu anmelden.
            var plaetze = db.Ausfuehren("""
                DELETE FROM arbeitsplaetze WHERE zuletzt_um <= $platz AND (gesperrt = 0 OR intern = 1)
                    AND NOT EXISTS (SELECT 1 FROM meldungen m WHERE m.arbeitsplatz_id = arbeitsplaetze.id)
                """, Vor("$platz", fristen.Arbeitsplatz));
            // Erst wenn kein Benutzer mehr daran hängt. Auch ein PC ohne Benutzer meldet sich täglich.
            var geraete = db.Ausfuehren("""
                DELETE FROM geraete WHERE zuletzt_um <= $platz
                    AND NOT EXISTS (SELECT 1 FROM arbeitsplaetze a WHERE a.geraet_id = geraete.id)
                """, Vor("$platz", fristen.Arbeitsplatz));
            Inventar.Aufraeumen(db);
            Aenderungen.Aufraeumen(db, jetzt);
            db.Ausfuehren("DELETE FROM codes WHERE gueltig_bis <= $jetzt", ("$jetzt", jetzt.Millisekunden()));
            db.Ausfuehren("DELETE FROM entfernt WHERE um <= $entfernt", Vor("$entfernt", EntferntMerken));
            db.Ausfuehren("DELETE FROM zeiten_entfernt WHERE um <= $entfernt", Vor("$entfernt", Zeiten.EntferntMerken));
            var sitzungen = db.Ausfuehren("DELETE FROM sitzungen WHERE gueltig_bis <= $jetzt", ("$jetzt", jetzt.Millisekunden()));
            var zeiten = db.Ausfuehren("DELETE FROM zeiten WHERE tag <= $zeit", ("$zeit", Zeiten.Tagestext(DateOnly.FromDateTime(jetzt.AddDays(-fristen.Zeit)))));
            // Was nach seiner Frist verschwindet, soll ein angebundenes Programm behalten dürfen: ohne Löschhinweis.
            var terminstand = db.Wert<long>("SELECT termine FROM zaehler");
            var termine = db.Ausfuehren("DELETE FROM termine WHERE beginn <= $termin", Vor("$termin", fristen.Termin));
            db.Ausfuehren("DELETE FROM termine_entfernt WHERE stand > $stand", ("$stand", terminstand));
            db.Ausfuehren("DELETE FROM termine_entfernt WHERE um <= $entfernt", Vor("$entfernt", Zeiten.EntferntMerken));
            db.Ausfuehren("DELETE FROM fremdtermine WHERE beginn <= $termin", Vor("$termin", fristen.Termin));
            // Beendete Reihen, von denen kein Termin mehr übrig ist.
            db.Ausfuehren("DELETE FROM serien WHERE bis < $heute AND NOT EXISTS (SELECT 1 FROM termine t WHERE t.serie_id = serien.id)",
                ("$heute", Zeiten.Tagestext(DateOnly.FromDateTime(jetzt))));
            ergebnis = new Geloescht(bilder, diagnosen, meldungen, sitzungen, plaetze, zeiten, termine, geraete);
            tx.Commit();
        }
        // Immer, denn auch die Verwaltung löscht, und ihr Versuch kann an einem Leser gescheitert sein.
        datenbank.WalLeeren();
        return ergebnis;
    }

    /// <summary>
    /// Löscht Meldungen samt Verlauf, Alarmen und Bild und merkt sich ihre Ids für laufende Empfänger.
    /// </summary>
    internal static int MeldungenEntfernen(SqliteConnection db, DateTime jetzt, string bedingung, params (string Name, object? Wert)[] werte) {
        db.Ausfuehren($"""
            INSERT INTO entfernt (stand, meldung_id, um)
            SELECT (SELECT stand FROM zaehler) + ROW_NUMBER() OVER (ORDER BY stand), id, $um FROM meldungen WHERE {bedingung}
            """, [("$um", jetzt.Millisekunden()), .. werte]);
        db.Ausfuehren("UPDATE zaehler SET stand = MAX(stand, COALESCE((SELECT MAX(stand) FROM entfernt), 0))");
        // Ihre Zeiten verlieren den Bezug zur Meldung. Das soll auch ein angebundenes Programm erfahren.
        Zeiten.Anstossen(db, $"meldung_id IN (SELECT id FROM meldungen WHERE {bedingung})", werte);
        return db.Ausfuehren($"DELETE FROM meldungen WHERE {bedingung}", werte);
    }
}
