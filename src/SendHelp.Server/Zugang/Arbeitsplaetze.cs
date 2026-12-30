using SendHelp.Server.Vertrag;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

public sealed record Arbeitsplatz(long Id, long KundeId);

public sealed record ArbeitsplatzZeile(
    long Id, string Kunde, string Rechner, string Benutzer, DateTime AngelegtUm, DateTime ZuletztUm, bool Gesperrt);

/// <summary>Arbeitsplätze: ein Benutzer an einem PC. Mit ihrem Schlüssel meldet sich GetHelp bei jeder Anfrage an.</summary>
public sealed class Arbeitsplaetze(Datenbank datenbank, Kundencodes codes, TimeProvider uhr, Grenzwerte grenzen) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<ArbeitsplatzZeile> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT a.id, k.name AS kunde, a.rechner, a.benutzer, a.angelegt_um, a.zuletzt_um, a.gesperrt
            FROM arbeitsplaetze a JOIN kunden k ON k.id = a.kunde_id WHERE a.intern = 0 ORDER BY k.name, a.rechner, a.benutzer
            """,
            z => new ArbeitsplatzZeile(z.GetInt64(0), z.Text("kunde"), z.Text("rechner"), z.Text("benutzer"),
                z.Zeit("angelegt_um"), z.Zeit("zuletzt_um"), z.GetInt64(6) != 0));
    }

    /// <summary>Nimmt einen Benutzer an einem PC aus dem Einsatz oder wieder hinein. Seine Meldungen bleiben.</summary>
    public bool Stilllegen(long id, DateTime? seit) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE arbeitsplaetze SET stillgelegt_um = $um WHERE id = $id AND intern = 0", ("$id", id), ("$um", seit?.Millisekunden())) == 1;
    }

    public bool Sperren(long id, bool gesperrt = true) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE arbeitsplaetze SET gesperrt = $gesperrt WHERE id = $id", ("$id", id), ("$gesperrt", gesperrt ? 1 : 0)) == 1;
    }

    /// <summary>
    /// Hängt einen einzelnen Benutzer ohne eigenen PC-Zugang an einen anderen Kunden, etwa nach einer Registrierung mit dem
    /// falschen Kundencode. Sein Schlüssel bleibt gültig. Benutzer an einem PC mit eigenem Zugang wandern mit dem PC.
    /// </summary>
    /// <returns>Falsch, wenn es Arbeitsplatz oder Kunden nicht gibt.</returns>
    public bool Umhaengen(long id, long kunde) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geaendert = db.Ausfuehren("""
            UPDATE arbeitsplaetze SET kunde_id = $kunde WHERE id = $id AND intern = 0 AND geraet_id IS NULL AND kunde_id <> $kunde
              AND EXISTS (SELECT 1 FROM kunden WHERE id = $kunde)
            """, ("$id", id), ("$kunde", kunde)) == 1;
        if (geaendert) {
            Mitnehmen(db, kunde, "a.id = $id", ("$id", id));
        }
        tx.Commit();
        return geaendert;
    }

    /// <summary>
    /// Nach dem Umhängen von Arbeitsplätzen: Ihre Meldungen bekommen einen neuen Stand, damit Empfänger und angebundene
    /// Programme den neuen Kunden erfahren. Termine und noch nicht abgerechnete Zeiten zu diesen Meldungen wandern mit.
    /// </summary>
    /// <param name="plaetze">Bedingung auf arbeitsplaetze a.</param>
    internal static void Mitnehmen(SqliteConnection db, long kunde, string plaetze, params (string Name, object? Wert)[] werte) {
        var meldungen = $"IN (SELECT m.id FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id WHERE {plaetze})";
        db.Ausfuehren($"""
            UPDATE meldungen SET stand = (SELECT stand FROM zaehler) + nr.n
            FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY stand) AS n FROM meldungen WHERE id {meldungen}) nr
            WHERE meldungen.id = nr.id
            """, werte);
        db.Ausfuehren("UPDATE zaehler SET stand = MAX(stand, COALESCE((SELECT MAX(stand) FROM meldungen), 0))");
        Termine.ZuKunde(db, kunde, meldungen, werte);
        Zeiten.ZuKunde(db, kunde, meldungen, werte);
    }

    /// <summary>Clients bis 0.7 und solche, deren PC beim Installieren den Server nicht erreicht hat, melden sich direkt mit dem Kundencode an.</summary>
    public RegistrierungAntwort Registrieren(string kundencode, string rechner, string benutzer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var kunde = codes.KundeZu(db, kundencode);
        var antwort = Anlegen(db, kunde.Id, kunde.Name, null, rechner, benutzer);
        tx.Commit();
        return antwort;
    }

    /// <param name="geraet">Der Zugang des PCs.</param>
    public RegistrierungAntwort RegistrierenAmGeraet(string geraet, string rechner, string benutzer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var pc = db.Zeilen("SELECT g.id, k.id, k.name FROM geraete g JOIN kunden k ON k.id = g.kunde_id WHERE g.schluessel_hash = $hash AND g.gesperrt = 0 AND g.stillgelegt_um IS NULL AND k.stillgelegt_um IS NULL",
            z => (Id: z.GetInt64(0), KundeId: z.GetInt64(1), Kunde: z.GetString(2)), ("$hash", Schluessel.Hash(geraet)));
        if (pc.Count == 0) {
            throw ApiFehler.KeinZugang("Dieser PC ist nicht angemeldet oder gesperrt.");
        }
        var antwort = Anlegen(db, pc[0].KundeId, pc[0].Kunde, pc[0].Id, rechner, benutzer);
        tx.Commit();
        return antwort;
    }

    private RegistrierungAntwort Anlegen(SqliteConnection db, long kunde, string name, long? geraet, string rechner, string benutzer) {
        // Sonst käme ein gesperrter Benutzer wieder herein, sobald er seine gemerkten Daten löscht.
        if (db.Wert<long>("SELECT COUNT(*) FROM arbeitsplaetze WHERE kunde_id = $kunde AND rechner = $rechner AND benutzer = $benutzer AND (gesperrt = 1 OR stillgelegt_um IS NOT NULL)",
            ("$kunde", kunde), ("$rechner", rechner), ("$benutzer", benutzer)) > 0) {
            throw ApiFehler.KeinZugang("Dieser Arbeitsplatz ist gesperrt.");
        }
        var vorhanden = db.Wert<long>("SELECT COUNT(*) FROM arbeitsplaetze WHERE kunde_id = $kunde AND gesperrt = 0 AND stillgelegt_um IS NULL", ("$kunde", kunde));
        if (vorhanden >= grenzen.ArbeitsplaetzeJeKunde) {
            throw ApiFehler.Konflikt("Für diesen Kunden sind schon zu viele Arbeitsplätze angemeldet.");
        }
        var schluessel = Schluessel.Neu();
        var neu = db.Wert<long>("""
            INSERT INTO arbeitsplaetze (kunde_id, geraet_id, rechner, benutzer, schluessel_hash, angelegt_um, zuletzt_um)
            VALUES ($kunde, $geraet, $rechner, $benutzer, $hash, $jetzt, $jetzt) RETURNING id
            """,
            ("$kunde", kunde), ("$geraet", geraet), ("$rechner", rechner), ("$benutzer", benutzer),
            ("$hash", Schluessel.Hash(schluessel)), ("$jetzt", Jetzt.Millisekunden()));
        Geraetetausch.PlatzhalterAufnehmen(db, kunde, rechner, benutzer, neu);
        if (geraet is not null) {
            db.Ausfuehren("UPDATE geraete SET zuletzt_um = $jetzt WHERE id = $id", ("$jetzt", Jetzt.Millisekunden()), ("$id", geraet));
        }
        return new RegistrierungAntwort(schluessel, name);
    }

    /// <param name="version">Die Version von GetHelp, falls der Client sie nennt.</param>
    public Arbeitsplatz? ZumSchluessel(string schluessel, string? version = null) {
        using var db = datenbank.Oeffnen();
        var hash = Schluessel.Hash(schluessel);
        var treffer = db.Zeilen("""
            SELECT id, kunde_id, zuletzt_um, version FROM arbeitsplaetze a WHERE schluessel_hash = $hash AND gesperrt = 0 AND stillgelegt_um IS NULL
                AND NOT EXISTS (SELECT 1 FROM geraete g WHERE g.id = a.geraet_id AND (g.gesperrt = 1 OR g.stillgelegt_um IS NOT NULL))
                AND NOT EXISTS (SELECT 1 FROM kunden k WHERE k.id = a.kunde_id AND k.stillgelegt_um IS NOT NULL)
            """,
            z => (Platz: new Arbeitsplatz(z.GetInt64(0), z.GetInt64(1)), Zuletzt: z.Zeit("zuletzt_um"), Version: z.TextOderNull("version")), ("$hash", hash));
        if (treffer.Count == 0) {
            return null;
        }
        // Der Client fragt alle zehn Sekunden. Eine Schreibung je Minute reicht für "zuletzt gesehen".
        if (Jetzt - treffer[0].Zuletzt > TimeSpan.FromMinutes(1) || (version is not null && version != treffer[0].Version)) {
            db.Ausfuehren("UPDATE arbeitsplaetze SET zuletzt_um = $jetzt, version = COALESCE($version, version) WHERE schluessel_hash = $hash",
                ("$jetzt", Jetzt.Millisekunden()), ("$version", version), ("$hash", hash));
            db.Ausfuehren("UPDATE geraete SET zuletzt_um = $jetzt WHERE id = (SELECT geraet_id FROM arbeitsplaetze WHERE schluessel_hash = $hash)",
                ("$jetzt", Jetzt.Millisekunden()), ("$hash", hash));
        }
        return treffer[0].Platz;
    }
}
