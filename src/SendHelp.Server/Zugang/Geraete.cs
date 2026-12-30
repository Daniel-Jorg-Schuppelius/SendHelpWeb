using SendHelp.Server.Vertrag;

namespace SendHelp.Server;

/// <summary>Ein PC, auf dem der Client mit einem Kundencode eingerichtet wurde.</summary>
public sealed record GeraetZeile(long Id, long KundeId, string Rechner, DateTime AngelegtUm, DateTime ZuletztUm, bool Gesperrt, int Benutzer) {
    public bool Stillgelegt { get; init; }
}

/// <summary>Die PCs der Kunden. Jeder hat seit dem Installieren einen eigenen, dauerhaften Schlüssel.</summary>
public sealed class Geraete(Datenbank datenbank, Kundencodes codes, TimeProvider uhr, Grenzwerte grenzen) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<GeraetZeile> ZumKunden(long kunde) => Suchen("g.kunde_id = $wert", kunde);

    public GeraetZeile? Lesen(long id) => Suchen("g.id = $wert", id).FirstOrDefault();

    private List<GeraetZeile> Suchen(string bedingung, long wert) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen($"""
            SELECT g.id, g.kunde_id, g.rechner, g.angelegt_um, g.zuletzt_um, g.gesperrt,
                   (SELECT COUNT(*) FROM arbeitsplaetze a WHERE a.geraet_id = g.id), g.stillgelegt_um IS NOT NULL
            FROM geraete g WHERE {bedingung} ORDER BY g.rechner COLLATE NOCASE, g.id
            """, z => new GeraetZeile(z.GetInt64(0), z.GetInt64(1), z.Text("rechner"), z.Zeit("angelegt_um"), z.Zeit("zuletzt_um"),
                z.GetInt64(5) != 0, z.GetInt32(6)) { Stillgelegt = z.GetInt64(7) != 0 }, ("$wert", wert));
    }

    /// <summary>Sperrt den PC mit allen seinen Benutzern, etwa ein verlorenes Notebook.</summary>
    public bool Sperren(long kunde, long id, bool gesperrt = true) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE geraete SET gesperrt = $gesperrt WHERE id = $id AND kunde_id = $kunde",
            ("$id", id), ("$kunde", kunde), ("$gesperrt", gesperrt ? 1 : 0)) == 1;
    }

    public bool Stilllegen(long kunde, long id, DateTime? seit) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE geraete SET stillgelegt_um = $um WHERE id = $id AND kunde_id = $kunde", ("$id", id), ("$kunde", kunde), ("$um", seit?.Millisekunden())) == 1;
    }

    /// <summary>
    /// Hängt einen PC mit allen seinen Benutzern und deren Meldungen an einen anderen Kunden, etwa wenn er mit dem
    /// falschen Kundencode eingerichtet wurde. Seine Schlüssel bleiben gültig.
    /// </summary>
    /// <returns>Falsch, wenn es PC oder Kunden nicht gibt.</returns>
    public bool Umhaengen(long id, long kunde) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        // Der Code gehörte dem alten Kunden und soll dort nicht weiter einen PC zählen.
        var geaendert = db.Ausfuehren("""
            UPDATE geraete SET kunde_id = $kunde, code_id = NULL WHERE id = $id AND kunde_id <> $kunde AND EXISTS (SELECT 1 FROM kunden WHERE id = $kunde)
            """, ("$id", id), ("$kunde", kunde)) == 1;
        if (geaendert) {
            db.Ausfuehren("UPDATE arbeitsplaetze SET kunde_id = $kunde WHERE geraet_id = $id", ("$id", id), ("$kunde", kunde));
            Arbeitsplaetze.Mitnehmen(db, kunde, "a.geraet_id = $id", ("$id", id));
        }
        tx.Commit();
        return geaendert;
    }

    /// <summary>Tauscht beim Installieren den Kundencode gegen den dauerhaften Zugang dieses PCs.</summary>
    public RegistrierungAntwort Anmelden(string kundencode, string rechner) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var kunde = codes.KundeZu(db, kundencode);
        if (db.Wert<long>("SELECT COUNT(*) FROM geraete WHERE kunde_id = $kunde AND gesperrt = 0", ("$kunde", kunde.Id)) >= grenzen.ArbeitsplaetzeJeKunde) {
            throw ApiFehler.Konflikt("Für diesen Kunden sind schon zu viele PCs angemeldet.");
        }
        var schluessel = Schluessel.Neu();
        db.Ausfuehren("""
            INSERT INTO geraete (kunde_id, code_id, rechner, schluessel_hash, angelegt_um, zuletzt_um)
            VALUES ($kunde, $code, $rechner, $hash, $jetzt, $jetzt)
            """, ("$kunde", kunde.Id), ("$code", kunde.Code), ("$rechner", rechner), ("$hash", Schluessel.Hash(schluessel)), ("$jetzt", Jetzt.Millisekunden()));
        tx.Commit();
        return new RegistrierungAntwort(schluessel, kunde.Name);
    }

    /// <summary>Lebenszeichen eines PCs, an dem sich noch niemand angemeldet hat.</summary>
    public bool MeldetSich(string schluessel) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE geraete SET zuletzt_um = $jetzt WHERE schluessel_hash = $hash AND gesperrt = 0 AND stillgelegt_um IS NULL AND NOT EXISTS (SELECT 1 FROM kunden k WHERE k.id = kunde_id AND k.stillgelegt_um IS NOT NULL)",
            ("$jetzt", Jetzt.Millisekunden()), ("$hash", Schluessel.Hash(schluessel))) == 1;
    }
}
