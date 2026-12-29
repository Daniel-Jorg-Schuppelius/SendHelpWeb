using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Dauer">Alles seit dem ersten Start, ohne die Pausen.</param>
/// <param name="OhnePauseSeit">Beginn, solange die Uhr noch nie angehalten wurde. Danach passt die Dauer zu keiner Uhrzeit mehr.</param>
public sealed record Uhrstand(Guid MeldungId, string Kunde, TimeSpan Dauer, bool Laeuft, DateTime? OhnePauseSeit) {
    /// <summary>Auf ganze Minuten gerundet. Ein versehentlicher Klick von wenigen Sekunden zählt nicht.</summary>
    public int Minuten => Math.Min(Zeiten.MinutenHoechstens, (int)Math.Round(Dauer.TotalMinutes, MidpointRounding.AwayFromZero));
}

/// <summary>
/// Die mitlaufende Uhr je Meldung. Es läuft höchstens eine, denn gearbeitet wird immer nur an einer Sache.
/// Sie steht in der Datenbank und überlebt deshalb Neustart, Abmelden und den Wechsel des Computers.
/// </summary>
public sealed class Uhren(Datenbank datenbank, Zeiten zeiten, Servicezeiten service, TimeProvider uhr) {
    private const string Spalten = """
        SELECT u.meldung_id, k.name AS kunde, u.seit, u.summe FROM uhren u JOIN meldungen m ON m.id = u.meldung_id
        JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id
        """;

    private long Jetzt => uhr.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Hält eine andere laufende Uhr an.</summary>
    /// <returns>Falsch, wenn die Meldung erledigt ist oder fehlt.</returns>
    public bool Starten(Guid id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM meldungen WHERE id = $id AND status <> 'Erledigt'", ("$id", id.ToString())) == 0) {
            return false;
        }
        Anhalten(db, "meldung_id <> $id", id);
        db.Ausfuehren("""
            INSERT INTO uhren (meldung_id, seit, summe) VALUES ($id, $jetzt, 0)
            ON CONFLICT (meldung_id) DO UPDATE SET seit = COALESCE(seit, excluded.seit)
            """, ("$id", id.ToString()), ("$jetzt", Jetzt));
        tx.Commit();
        return true;
    }

    public void Anhalten(Guid id) {
        using var db = datenbank.Oeffnen();
        Anhalten(db, "meldung_id = $id", id);
    }

    public Uhrstand? Stand(Guid id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE u.meldung_id = $id", Lesen, ("$id", id.ToString())).FirstOrDefault();
    }

    public Uhrstand? Laufende() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE u.seit IS NOT NULL", Lesen).FirstOrDefault();
    }

    /// <summary>Löscht die Uhr, etwa weil ihre Zeit schon eingetragen ist.</summary>
    public void Verwerfen(Guid id) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM uhren WHERE meldung_id = $id", ("$id", id.ToString()));
    }

    /// <returns>Uhrzeit, zu der die Arbeit begann, wenn die Uhr heute und ohne Pause lief.</returns>
    public TimeOnly? Beginn(Guid id) =>
        Stand(id)?.OhnePauseSeit is { } seit && service.Ortszeit(seit) is var ort && ort.Date == service.Ortszeit(uhr.GetUtcNow().UtcDateTime).Date
            ? TimeOnly.FromDateTime(ort) : null;

    /// <summary>Trägt die gelaufene Zeit ein, wenn eine Meldung ohne das Formular erledigt wird, etwa im Empfänger.</summary>
    public void Abrechnen(Guid id, long kunde) {
        if (Stand(id) is not { } stand) {
            return;
        }
        if (stand.Minuten > 0) {
            zeiten.Eintragen(kunde, id, DateOnly.FromDateTime(service.Ortszeit(uhr.GetUtcNow().UtcDateTime)), stand.Minuten, null, Beginn(id));
        }
        Verwerfen(id);
    }

    private void Anhalten(SqliteConnection db, string welche, Guid id) =>
        db.Ausfuehren($"UPDATE uhren SET summe = summe + MAX(0, $jetzt - seit), seit = NULL WHERE seit IS NOT NULL AND {welche}",
            ("$jetzt", Jetzt), ("$id", id.ToString()));

    private Uhrstand Lesen(SqliteDataReader z) {
        long? seit = z.IsDBNull(2) ? null : z.GetInt64(2);
        return new Uhrstand(Guid.Parse(z.GetString(0)), z.GetString(1),
            TimeSpan.FromMilliseconds(z.GetInt64(3) + (seit is { } s ? Math.Max(0, Jetzt - s) : 0)), seit is not null,
            seit is { } start && z.GetInt64(3) == 0 ? DateTimeOffset.FromUnixTimeMilliseconds(start).UtcDateTime : null);
    }
}
