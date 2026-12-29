using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>Was mit einem Kunden oder Arbeitsplatz zusammen verschwindet.</summary>
/// <param name="Minuten">Erfasste Zeit. Sie gehört zum Kunden, ein einzelner Arbeitsplatz nimmt keine mit.</param>
public sealed record Umfang(int Arbeitsplaetze, int Meldungen, int Offene, int Minuten = 0, int Termine = 0);

/// <summary>Löscht Kunden, PCs und Arbeitsplätze endgültig, samt allem, was daran hängt. Abgelaufenes löscht <see cref="Loeschung"/>.</summary>
public sealed class Zugangsloeschung(Datenbank datenbank, TimeProvider uhr) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <returns>Null, wenn es den Kunden nicht gibt.</returns>
    public Umfang? KundeUmfang(string name) {
        using var db = datenbank.Oeffnen();
        return db.Wert<long>("SELECT id FROM kunden WHERE name = $name", ("$name", name)) is > 0 and var id ? KundeUmfangZu(db, id) : null;
    }

    public Umfang GeraetUmfang(long id) {
        using var db = datenbank.Oeffnen();
        return UmfangZu(db, "a.geraet_id", id);
    }

    public Umfang ArbeitsplatzUmfang(long id) {
        using var db = datenbank.Oeffnen();
        return UmfangZu(db, "a.id", id);
    }

    /// <summary>Löscht den Kunden mit allen Arbeitsplätzen und Meldungen. Seine Schlüssel und der Kundencode gelten sofort nicht mehr.</summary>
    /// <returns>Was gelöscht wurde, oder null, wenn es den Kunden nicht gibt.</returns>
    public Umfang? KundeLoeschen(string name) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT id FROM kunden WHERE name = $name", ("$name", name)) is not (> 0 and var id)) {
            return null;
        }
        var umfang = KundeUmfangZu(db, id);
        ArbeitsplaetzeEntfernen(db, "a.kunde_id", id);
        db.Ausfuehren("DELETE FROM kunden WHERE id = $id", ("$id", id));
        tx.Commit();
        return umfang;
    }

    /// <summary>Löscht den PC mit allen seinen Benutzern und deren Meldungen.</summary>
    public bool GeraetLoeschen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        ArbeitsplaetzeEntfernen(db, "a.geraet_id", id);
        var geloescht = db.Ausfuehren("DELETE FROM geraete WHERE id = $id", ("$id", id));
        tx.Commit();
        return geloescht == 1;
    }

    /// <returns>Falsch, wenn es den Arbeitsplatz nicht gibt.</returns>
    public bool ArbeitsplatzLoeschen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var umfang = ArbeitsplaetzeEntfernen(db, "a.id", id);
        tx.Commit();
        return umfang.Arbeitsplaetze > 0;
    }

    /// <summary>Nach dem Löschen: entfernt die Reste auch aus dem Schreibprotokoll der Datenbank.</summary>
    public bool ResteEntfernen() => datenbank.WalLeeren();

    private Umfang ArbeitsplaetzeEntfernen(SqliteConnection db, string spalte, long id) {
        var umfang = UmfangZu(db, spalte, id);
        Loeschung.MeldungenEntfernen(db, Jetzt, $"arbeitsplatz_id IN (SELECT a.id FROM arbeitsplaetze a WHERE {spalte} = $id)", ("$id", id));
        db.Ausfuehren($"DELETE FROM arbeitsplaetze AS a WHERE {spalte} = $id", ("$id", id));
        return umfang;
    }

    private static Umfang KundeUmfangZu(SqliteConnection db, long id) => UmfangZu(db, "a.kunde_id", id) with {
        Minuten = (int)db.Wert<long>("SELECT COALESCE(SUM(minuten), 0) FROM zeiten WHERE kunde_id = $id", ("$id", id)),
        Termine = (int)db.Wert<long>("SELECT COUNT(*) FROM termine WHERE kunde_id = $id", ("$id", id)),
    };

    private static Umfang UmfangZu(SqliteConnection db, string spalte, long id) => db.Zeilen($"""
        SELECT COUNT(DISTINCT a.id) FILTER (WHERE a.intern = 0), COUNT(m.id), COUNT(m.id) FILTER (WHERE m.status <> 'Erledigt')
        FROM arbeitsplaetze a LEFT JOIN meldungen m ON m.arbeitsplatz_id = a.id WHERE {spalte} = $id
        """, z => new Umfang(z.GetInt32(0), z.GetInt32(1), z.GetInt32(2)), ("$id", id))[0];
}
