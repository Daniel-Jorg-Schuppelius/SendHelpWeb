using SendHelp.Server.Vertrag;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

// Rückfragen zu einer Meldung. Den Anfang macht immer der Betreuer, vorher kann der Kunde nichts schreiben.
public sealed partial class Meldungen {
    /// <summary>Mehr wird es bei keiner Meldung. Danach hilft nur noch ein Anruf.</summary>
    public const int NachrichtenHoechstens = 100;

    /// <summary>Wer nachfragt, hat die Meldung gelesen. Ein zugesagter Rückruf bleibt zugesagt.</summary>
    /// <param name="kennung">Dieselbe noch einmal zu senden, legt nichts Neues an.</param>
    public BetreuerMeldung Nachfragen(Guid id, Guid kennung, string text, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var m = BetreuerMeldungZu(db, id);
        if (NachrichtBekannt(db, id, kennung)) {
            return MitGespraech(db, m);
        }
        if (m.Status == MeldungsStatus.Erledigt) {
            throw ApiFehler.Konflikt("Die Meldung ist schon erledigt.");
        }
        if (db.Wert<string>("SELECT herkunft FROM meldungen WHERE id = $id", ("$id", id.ToString())) is not null) {
            throw ApiFehler.Konflikt("Diese Meldung hast du selbst notiert, der Kunde sieht sie nicht.");
        }
        NachrichtSchreiben(db, id, kennung, vomKunden: false, text);
        if (m.Status == MeldungsStatus.Angekommen || m is { Status: MeldungsStatus.Gesehen, BestaetigtPer: Weg.Telefon }) {
            StatusSchreiben(db, id.ToString(), MeldungsStatus.Gesehen, Weg.Pc, null, m.Hinweis, betreuer);
        } else {
            AntwortenGelesen(db, id.ToString());
            NeuerStand(db, id);
        }
        var ergebnis = MitGespraech(db, BetreuerMeldungZu(db, id));
        tx.Commit();
        return ergebnis;
    }

    public MeldungAuskunft Antworten(Arbeitsplatz platz, Guid id, Guid kennung, string text) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var auskunft = AuskunftZu(db, platz, id.ToString());
        if (NachrichtBekannt(db, id, kennung)) {
            return auskunft;
        }
        if (auskunft.Status == MeldungsStatus.Erledigt) {
            throw ApiFehler.Konflikt("Die Meldung ist schon erledigt.");
        }
        if (auskunft.Nachrichten is null) {
            throw ApiFehler.Konflikt("Zu dieser Meldung gibt es keine Rückfrage.");
        }
        if (db.Wert<long>("""
            SELECT COUNT(*) FROM nachrichten n JOIN meldungen m ON m.id = n.meldung_id
            WHERE m.arbeitsplatz_id = $platz AND n.vom_kunden = 1 AND n.um > $ab
            """, ("$platz", platz.Id), ("$ab", (Jetzt - AlarmFenster).Millisekunden())) >= grenzen.AntwortenJeArbeitsplatz) {
            throw ApiFehler.ZuViele("Zu viele Antworten in kurzer Zeit. Bitte anrufen.", (int)AlarmFenster.TotalSeconds);
        }
        NachrichtSchreiben(db, id, kennung, vomKunden: true, text);
        // Wer antwortet, hat die Fragen davor.
        FragenAngekommen(db, id, NachrichtenHoechstens);
        NeuerStand(db, id);
        auskunft = AuskunftZu(db, platz, id.ToString());
        tx.Commit();
        return auskunft;
    }

    public List<Gespraechszeile> Gespraech(Guid id) {
        using var db = datenbank.Oeffnen();
        return Gespraech(db, id);
    }

    private static List<Gespraechszeile> Gespraech(SqliteConnection db, Guid id) =>
        db.Zeilen("SELECT * FROM nachrichten WHERE meldung_id = $id ORDER BY nr",
            z => new Gespraechszeile(NachrichtLesen(z), z.ZeitOderNull("angekommen_um")), ("$id", id.ToString()));

    private static BetreuerMeldung MitGespraech(SqliteConnection db, BetreuerMeldung m) =>
        m.Status == MeldungsStatus.Erledigt || db.Wert<string>("SELECT herkunft FROM meldungen WHERE id = $id", ("$id", m.Id.ToString())) is not null
            ? m : m with { Gespraech = Gespraech(db, m.Id) };

    private void NachrichtSchreiben(SqliteConnection db, Guid id, Guid kennung, bool vomKunden, string text) {
        var bisher = db.Wert<long>("SELECT COALESCE(MAX(nr), 0) FROM nachrichten WHERE meldung_id = $id", ("$id", id.ToString()));
        if (bisher >= NachrichtenHoechstens) {
            throw ApiFehler.Konflikt("Mehr Nachrichten passen nicht zu einer Meldung. Bitte anrufen.");
        }
        db.Ausfuehren("INSERT INTO nachrichten (meldung_id, nr, kennung, um, vom_kunden, text) VALUES ($id, $nr, $kennung, $um, $kunde, $text)",
            ("$id", id.ToString()), ("$nr", bisher + 1), ("$kennung", kennung.ToString()), ("$um", Jetzt.Millisekunden()),
            ("$kunde", vomKunden ? 1 : 0), ("$text", text.Trim()));
    }

    private static bool NachrichtBekannt(SqliteConnection db, Guid id, Guid kennung) =>
        db.Wert<long>("SELECT COUNT(*) FROM nachrichten WHERE meldung_id = $id AND kennung = $kennung", ("$id", id.ToString()), ("$kennung", kennung.ToString())) > 0;

    private int FragenAngekommen(SqliteConnection db, Guid id, int bis) =>
        db.Ausfuehren("UPDATE nachrichten SET angekommen_um = $jetzt WHERE meldung_id = $id AND vom_kunden = 0 AND nr <= $bis AND angekommen_um IS NULL",
            ("$jetzt", Jetzt.Millisekunden()), ("$id", id.ToString()), ("$bis", bis));

    private int AntwortenGelesen(SqliteConnection db, string id) =>
        db.Ausfuehren("UPDATE nachrichten SET angekommen_um = $jetzt WHERE meldung_id = $id AND vom_kunden = 1 AND angekommen_um IS NULL",
            ("$jetzt", Jetzt.Millisekunden()), ("$id", id));

    private static void NeuerStand(SqliteConnection db, Guid id) =>
        db.Ausfuehren("UPDATE meldungen SET stand = $stand WHERE id = $id", ("$stand", NaechsterStand(db)), ("$id", id.ToString()));

    private static Nachricht NachrichtLesen(SqliteDataReader z) =>
        new(z.GetInt32(z.GetOrdinal("nr")), z.Zeit("um"), z.GetInt64(z.GetOrdinal("vom_kunden")) != 0, z.Text("text"));
}
