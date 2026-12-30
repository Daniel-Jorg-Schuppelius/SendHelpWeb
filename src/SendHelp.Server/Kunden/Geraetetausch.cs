using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>Ein PC hat einen anderen abgelöst.</summary>
/// <param name="AltPlatz">Ein Benutzer am alten PC, als Adresse seiner Seite. Null, wenn von ihm nichts mehr da ist.</param>
public sealed record Tauschvermerk(string Alt, string Neu, DateTime Um, long? AltPlatz, long? NeuPlatz);

/// <summary>
/// Ersetzt einen PC durch seinen Nachfolger beim selben Kunden: Die Geschichte wandert mit, der alte wird stillgelegt, und
/// beide merken sich, wer wen abgelöst hat.
/// </summary>
public sealed class Geraetetausch(Datenbank datenbank, TimeProvider uhr) {
    /// <summary>So beginnt der Schlüssel eines Benutzers, der nur seiner Meldungen wegen am neuen PC steht. Kein Hash sieht so aus.</summary>
    private const string Platzhalter = "tausch:";

    /// <summary>
    /// Meldungen wandern zum gleichnamigen Benutzer am neuen PC. Wen es dort noch nicht gibt, der zieht mit seinen Meldungen
    /// um, aber ohne gültigen Schlüssel: Meldet er sich am neuen PC zum ersten Mal an, übernimmt sein neuer Zugang sie.
    /// Standort und Notiz gehen mit, soweit der neue PC keine eigenen hat. Seriennummer und Garantie beschreiben das alte Gerät und bleiben dort.
    /// </summary>
    /// <returns>Wie viele Meldungen gewandert sind, oder null, wenn es einen der beiden PCs nicht gibt oder es derselbe ist.</returns>
    public int? Ersetzen(long kunde, string alt, string neu) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var jetzt = uhr.GetUtcNow().UtcDateTime.Millisekunden();
        var alte = db.Zeilen("SELECT id, benutzer, geraet_id FROM arbeitsplaetze WHERE kunde_id = $kunde AND intern = 0 AND rechner = $pc COLLATE NOCASE",
            z => (Id: z.GetInt64(0), Benutzer: z.GetString(1), Geraet: z.IsDBNull(2) ? (long?)null : z.GetInt64(2)), ("$kunde", kunde), ("$pc", alt));
        var neue = db.Zeilen("""
            SELECT id, benutzer, geraet_id, rechner FROM arbeitsplaetze WHERE kunde_id = $kunde AND intern = 0 AND stillgelegt_um IS NULL AND rechner = $pc COLLATE NOCASE
            ORDER BY gesperrt, zuletzt_um DESC
            """, z => (Id: z.GetInt64(0), Benutzer: z.GetString(1), Geraet: z.IsDBNull(2) ? (long?)null : z.GetInt64(2), Rechner: z.GetString(3)), ("$kunde", kunde), ("$pc", neu));
        if (alte.Count == 0 || neue.Count == 0 || string.Equals(alt, neu, StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        var neuesGeraet = neue.Select(n => n.Geraet).FirstOrDefault(g => g is not null);
        var gewandert = 0;
        foreach (var a in alte) {
            var meldungen = (int)db.Wert<long>("SELECT COUNT(*) FROM meldungen WHERE arbeitsplatz_id = $id", ("$id", a.Id));
            gewandert += meldungen;
            var ziel = neue.Where(n => string.Equals(n.Benutzer, a.Benutzer, StringComparison.OrdinalIgnoreCase)).Select(n => (long?)n.Id).FirstOrDefault();
            if (ziel is null && meldungen > 0) {
                db.Ausfuehren($"""
                    UPDATE arbeitsplaetze SET rechner = $rechner, geraet_id = $geraet, schluessel_hash = '{Platzhalter}' || lower(hex(randomblob(16))), gesperrt = 0, stillgelegt_um = NULL
                    WHERE id = $id
                    """, ("$id", a.Id), ("$rechner", neue[0].Rechner), ("$geraet", neuesGeraet));
                ziel = a.Id;
            } else {
                db.Ausfuehren("UPDATE meldungen SET arbeitsplatz_id = $ziel WHERE arbeitsplatz_id = $id AND $ziel IS NOT NULL", ("$id", a.Id), ("$ziel", ziel));
                db.Ausfuehren("UPDATE arbeitsplaetze SET stillgelegt_um = $jetzt WHERE id = $id", ("$id", a.Id), ("$jetzt", jetzt));
            }
            if (meldungen > 0) {
                // Neuer Stand, damit die Empfänger den neuen Namen des PCs erfahren.
                Arbeitsplaetze.Mitnehmen(db, kunde, "a.id = $id", ("$id", ziel));
            }
        }
        foreach (var geraet in alte.Select(a => a.Geraet).OfType<long>().Distinct().Where(g => g != neuesGeraet)) {
            db.Ausfuehren("UPDATE geraete SET stillgelegt_um = $jetzt WHERE id = $id", ("$id", geraet), ("$jetzt", jetzt));
        }
        db.Ausfuehren("""
            INSERT INTO inventar (kunde_id, rechner, standort, notiz) SELECT kunde_id, $neu, standort, notiz FROM inventar
            WHERE kunde_id = $kunde AND rechner = $alt AND (standort IS NOT NULL OR notiz IS NOT NULL)
            ON CONFLICT (kunde_id, rechner) DO UPDATE SET standort = COALESCE(inventar.standort, excluded.standort), notiz = COALESCE(inventar.notiz, excluded.notiz)
            """, ("$kunde", kunde), ("$alt", alt), ("$neu", neue[0].Rechner));
        db.Ausfuehren("INSERT OR REPLACE INTO geraetetausch (kunde_id, alt, neu, um) VALUES ($kunde, $alt, $neu, $jetzt)",
            ("$kunde", kunde), ("$alt", alt), ("$neu", neue[0].Rechner), ("$jetzt", jetzt));
        tx.Commit();
        return gewandert;
    }

    /// <summary>Wen dieser PC abgelöst hat und wer ihn abgelöst hat.</summary>
    public List<Tauschvermerk> Vermerke(long kunde, string rechner) {
        using var db = datenbank.Oeffnen();
        const string platz = "(SELECT id FROM arbeitsplaetze a WHERE a.kunde_id = t.kunde_id AND a.intern = 0 AND a.rechner = {0} COLLATE NOCASE LIMIT 1)";
        return db.Zeilen($"""
            SELECT t.alt, t.neu, t.um, {string.Format(System.Globalization.CultureInfo.InvariantCulture, platz, "t.alt")}, {string.Format(System.Globalization.CultureInfo.InvariantCulture, platz, "t.neu")}
            FROM geraetetausch t WHERE t.kunde_id = $kunde AND (t.alt = $pc OR t.neu = $pc) ORDER BY t.um
            """, z => new Tauschvermerk(z.GetString(0), z.GetString(1), z.Zeit("um"), z.IsDBNull(3) ? null : z.GetInt64(3), z.IsDBNull(4) ? null : z.GetInt64(4)),
            ("$kunde", kunde), ("$pc", rechner));
    }

    /// <summary>
    /// Ein Benutzer meldet sich zum ersten Mal an einem PC an, an dem er seit einem Tausch nur als Platzhalter stand:
    /// Sein neuer Zugang übernimmt die Meldungen, der Platzhalter verschwindet.
    /// </summary>
    internal static void PlatzhalterAufnehmen(SqliteConnection db, long kunde, string rechner, string benutzer, long neu) {
        const string welche = $"SELECT id FROM arbeitsplaetze WHERE kunde_id = $kunde AND rechner = $rechner COLLATE NOCASE AND benutzer = $benutzer COLLATE NOCASE AND schluessel_hash LIKE '{Platzhalter}%'";
        (string, object?)[] werte = [("$kunde", kunde), ("$rechner", rechner), ("$benutzer", benutzer), ("$neu", neu)];
        db.Ausfuehren($"UPDATE meldungen SET arbeitsplatz_id = $neu WHERE arbeitsplatz_id IN ({welche})", werte);
        db.Ausfuehren($"DELETE FROM arbeitsplaetze WHERE id IN ({welche})", werte);
    }

    /// <summary>Entfernt Vermerke, deren Nachfolger es nicht mehr gibt.</summary>
    internal static int Aufraeumen(SqliteConnection db) => db.Ausfuehren("""
        DELETE FROM geraetetausch WHERE NOT EXISTS (SELECT 1 FROM arbeitsplaetze a WHERE a.kunde_id = geraetetausch.kunde_id AND a.rechner = geraetetausch.neu COLLATE NOCASE)
        """);
}
