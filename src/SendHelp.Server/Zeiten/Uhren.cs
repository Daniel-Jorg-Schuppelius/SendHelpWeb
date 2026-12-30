using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Dauer">Alles seit dem ersten Start, ohne die Pausen.</param>
/// <param name="OhnePauseSeit">Beginn, solange die Uhr noch nie angehalten wurde. Danach passt die Dauer zu keiner Uhrzeit mehr.</param>
/// <param name="BetreuerId">Wessen Uhr es ist.</param>
public sealed record Uhrstand(Guid MeldungId, string Kunde, TimeSpan Dauer, bool Laeuft, DateTime? OhnePauseSeit, long BetreuerId) {
    /// <summary>Auf ganze Minuten gerundet. Ein versehentlicher Klick von wenigen Sekunden zählt nicht.</summary>
    public int Minuten => Math.Min(Zeiten.MinutenHoechstens, (int)Math.Round(Dauer.TotalMinutes, MidpointRounding.AwayFromZero));
}

/// <summary>
/// Die mitlaufende Uhr je Meldung und Betreuer. Bei jedem Betreuer läuft höchstens eine, denn gearbeitet wird immer nur an
/// einer Sache. Sie steht in der Datenbank und überlebt deshalb Neustart, Abmelden und den Wechsel des Computers.
/// </summary>
public sealed class Uhren(Datenbank datenbank, Servicezeiten service, TimeProvider uhr) {
    private const string Spalten = """
        SELECT u.meldung_id, k.name AS kunde, u.seit, u.summe, u.betreuer_id FROM uhren u JOIN meldungen m ON m.id = u.meldung_id
        JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id
        """;

    private long Jetzt => uhr.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Hält eine andere laufende Uhr desselben Betreuers an.</summary>
    /// <returns>Falsch, wenn die Meldung erledigt ist oder fehlt.</returns>
    public bool Starten(Guid id, long betreuer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM meldungen WHERE id = $id AND status <> 'Erledigt'", ("$id", id.ToString())) == 0) {
            return false;
        }
        Anhalten(db, "meldung_id <> $id", id, betreuer);
        db.Ausfuehren("""
            INSERT INTO uhren (meldung_id, betreuer_id, seit, summe) VALUES ($id, $wer, $jetzt, 0)
            ON CONFLICT (meldung_id, betreuer_id) DO UPDATE SET seit = COALESCE(seit, excluded.seit)
            """, ("$id", id.ToString()), ("$wer", betreuer), ("$jetzt", Jetzt));
        tx.Commit();
        return true;
    }

    public void Anhalten(Guid id, long betreuer) {
        using var db = datenbank.Oeffnen();
        Anhalten(db, "meldung_id = $id", id, betreuer);
    }

    public Uhrstand? Stand(Guid id, long betreuer) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE u.meldung_id = $id AND u.betreuer_id = $wer", Lesen, ("$id", id.ToString()), ("$wer", betreuer)).FirstOrDefault();
    }

    /// <summary>Die Uhren aller Betreuer an dieser Meldung.</summary>
    public List<Uhrstand> ZurMeldung(Guid id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE u.meldung_id = $id ORDER BY u.betreuer_id", Lesen, ("$id", id.ToString()));
    }

    public Uhrstand? Laufende(long betreuer) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE u.seit IS NOT NULL AND u.betreuer_id = $wer", Lesen, ("$wer", betreuer)).FirstOrDefault();
    }

    /// <summary>Löscht die Uhr, etwa weil ihre Zeit schon eingetragen ist.</summary>
    public void Verwerfen(Guid id, long betreuer) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM uhren WHERE meldung_id = $id AND betreuer_id = $wer", ("$id", id.ToString()), ("$wer", betreuer));
    }

    /// <returns>Uhrzeit, zu der die Arbeit begann, wenn die Uhr heute und ohne Pause lief.</returns>
    public TimeOnly? Beginn(Guid id, long betreuer) => Stand(id, betreuer) is { } stand ? Beginn(stand) : null;

    private TimeOnly? Beginn(Uhrstand stand) =>
        stand.OhnePauseSeit is { } seit && service.Ortszeit(seit) is var ort && ort.Date == service.Ortszeit(uhr.GetUtcNow().UtcDateTime).Date
            ? TimeOnly.FromDateTime(ort) : null;

    /// <summary>
    /// Trägt die gelaufene Zeit ein, wenn eine Meldung ohne das Formular erledigt wird, etwa im Empfänger. Das gilt für die
    /// Uhren aller Betreuer an dieser Meldung, jede zählt für ihren eigenen.
    /// </summary>
    public void Abrechnen(Guid id, long kunde) {
        using var db = datenbank.Oeffnen();
        // Eintragen und Löschen zusammen: Bräche es dazwischen ab, liefe die Uhr weiter und ihre Zeit zählte später noch einmal.
        using var tx = db.BeginTransaction();
        foreach (var stand in db.Zeilen(Spalten + " WHERE u.meldung_id = $id ORDER BY u.betreuer_id", Lesen, ("$id", id.ToString()))) {
            if (stand.Minuten > 0) {
                Zeiten.Eintragen(db, kunde, id, DateOnly.FromDateTime(service.Ortszeit(uhr.GetUtcNow().UtcDateTime)), stand.Minuten, null, Beginn(stand), stand.BetreuerId);
            }
        }
        db.Ausfuehren("DELETE FROM uhren WHERE meldung_id = $id", ("$id", id.ToString()));
        tx.Commit();
    }

    private void Anhalten(SqliteConnection db, string welche, Guid id, long betreuer) =>
        db.Ausfuehren($"UPDATE uhren SET summe = summe + MAX(0, $jetzt - seit), seit = NULL WHERE seit IS NOT NULL AND betreuer_id = $wer AND {welche}",
            ("$jetzt", Jetzt), ("$id", id.ToString()), ("$wer", betreuer));

    private Uhrstand Lesen(SqliteDataReader z) {
        long? seit = z.IsDBNull(2) ? null : z.GetInt64(2);
        return new Uhrstand(Guid.Parse(z.GetString(0)), z.GetString(1),
            TimeSpan.FromMilliseconds(z.GetInt64(3) + (seit is { } s ? Math.Max(0, Jetzt - s) : 0)), seit is not null,
            seit is { } start && z.GetInt64(3) == 0 ? DateTimeOffset.FromUnixTimeMilliseconds(start).UtcDateTime : null, z.GetInt64(4));
    }
}
