using SendHelp.Server.Vertrag;

namespace SendHelp.Server;

/// <summary>Ein PC, auf dem der Client mit einem Kundencode eingerichtet wurde.</summary>
public sealed record GeraetZeile(long Id, long KundeId, string Rechner, DateTime AngelegtUm, DateTime ZuletztUm, bool Gesperrt, int Benutzer);

/// <summary>Die PCs der Kunden. Jeder hat seit dem Installieren einen eigenen, dauerhaften Schlüssel.</summary>
public sealed class Geraete(Datenbank datenbank, Kundencodes codes, TimeProvider uhr, Grenzwerte grenzen) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<GeraetZeile> ZumKunden(long kunde) => Suchen("g.kunde_id = $wert", kunde);

    public GeraetZeile? Lesen(long id) => Suchen("g.id = $wert", id).FirstOrDefault();

    private List<GeraetZeile> Suchen(string bedingung, long wert) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen($"""
            SELECT g.id, g.kunde_id, g.rechner, g.angelegt_um, g.zuletzt_um, g.gesperrt,
                   (SELECT COUNT(*) FROM arbeitsplaetze a WHERE a.geraet_id = g.id)
            FROM geraete g WHERE {bedingung} ORDER BY g.rechner COLLATE NOCASE, g.id
            """, z => new GeraetZeile(z.GetInt64(0), z.GetInt64(1), z.Text("rechner"), z.Zeit("angelegt_um"), z.Zeit("zuletzt_um"),
                z.GetInt64(5) != 0, z.GetInt32(6)), ("$wert", wert));
    }

    /// <summary>Sperrt den PC mit allen seinen Benutzern, etwa ein verlorenes Notebook.</summary>
    public bool Sperren(long kunde, long id, bool gesperrt = true) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE geraete SET gesperrt = $gesperrt WHERE id = $id AND kunde_id = $kunde",
            ("$id", id), ("$kunde", kunde), ("$gesperrt", gesperrt ? 1 : 0)) == 1;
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
        return db.Ausfuehren("UPDATE geraete SET zuletzt_um = $jetzt WHERE schluessel_hash = $hash AND gesperrt = 0",
            ("$jetzt", Jetzt.Millisekunden()), ("$hash", Schluessel.Hash(schluessel))) == 1;
    }
}
