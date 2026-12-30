namespace SendHelp.Server;

/// <summary>Was der Betreuer zu einem PC festhält. Der PC selbst meldet davon nichts.</summary>
/// <param name="GarantieBis">Als Text wie 2027-01-31.</param>
public sealed record Inventarangaben(string? Standort, string? Seriennummer, string? GarantieBis, string? Notiz) {
    public bool Leer => Standort is null && Seriennummer is null && GarantieBis is null && Notiz is null;
}

/// <summary>Standort, Seriennummer, Garantie und Notiz je PC. Sie hängen am Namen des PCs beim Kunden und gelten so für alle seine Benutzer.</summary>
public sealed class Inventar(Datenbank datenbank) {
    public const int Feld = 200;
    public const int Notiz = 4000;

    public Inventarangaben Lesen(long kunde, string rechner) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT standort, seriennummer, garantie_bis, notiz FROM inventar WHERE kunde_id = $kunde AND rechner = $rechner",
            z => new Inventarangaben(z.TextOderNull("standort"), z.TextOderNull("seriennummer"), z.TextOderNull("garantie_bis"), z.TextOderNull("notiz")),
            ("$kunde", kunde), ("$rechner", rechner)).FirstOrDefault() ?? new(null, null, null, null);
    }

    /// <summary>Für die Liste aller Computer.</summary>
    public Dictionary<(long Kunde, string Rechner), Inventarangaben> Alle() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT kunde_id, rechner, standort, seriennummer, garantie_bis, notiz FROM inventar",
            z => (Kunde: z.GetInt64(0), Rechner: z.GetString(1).ToUpperInvariant(),
                Angaben: new Inventarangaben(z.TextOderNull("standort"), z.TextOderNull("seriennummer"), z.TextOderNull("garantie_bis"), z.TextOderNull("notiz"))))
            .ToDictionary(z => (z.Kunde, z.Rechner), z => z.Angaben);
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? Speichern(long kunde, string rechner, Inventarangaben a) {
        static string? Sauber(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        a = new(Sauber(a.Standort), Sauber(a.Seriennummer), Sauber(a.GarantieBis), Sauber(a.Notiz)?.ReplaceLineEndings("\n"));
        if (a.Standort?.Length > Feld || a.Seriennummer?.Length > Feld) {
            return $"Standort und Seriennummer dürfen höchstens {Feld} Zeichen haben.";
        }
        if (a.Notiz?.Length > Notiz) {
            return $"Die Notiz darf höchstens {Notiz} Zeichen haben.";
        }
        if (a.GarantieBis is not null && !DateOnly.TryParseExact(a.GarantieBis, "yyyy-MM-dd", out _)) {
            return "Das Ende der Garantie ist kein Datum.";
        }
        using var db = datenbank.Oeffnen();
        if (a.Leer) {
            db.Ausfuehren("DELETE FROM inventar WHERE kunde_id = $kunde AND rechner = $rechner", ("$kunde", kunde), ("$rechner", rechner));
        } else {
            db.Ausfuehren("""
                INSERT INTO inventar (kunde_id, rechner, standort, seriennummer, garantie_bis, notiz) VALUES ($kunde, $rechner, $standort, $nummer, $garantie, $notiz)
                ON CONFLICT (kunde_id, rechner) DO UPDATE SET standort = $standort, seriennummer = $nummer, garantie_bis = $garantie, notiz = $notiz
                """, ("$kunde", kunde), ("$rechner", rechner), ("$standort", a.Standort), ("$nummer", a.Seriennummer), ("$garantie", a.GarantieBis), ("$notiz", a.Notiz));
        }
        return null;
    }

    /// <summary>Der PC gehört jetzt einem anderen Kunden. Hat der schon Angaben zu einem PC dieses Namens, bleiben dessen.</summary>
    public void Umziehen(long kunde, string rechner, long ziel) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("UPDATE OR IGNORE inventar SET kunde_id = $ziel WHERE kunde_id = $kunde AND rechner = $rechner", ("$kunde", kunde), ("$rechner", rechner), ("$ziel", ziel));
        Aufraeumen(db);
    }

    /// <summary>Entfernt Angaben zu PCs, die es nicht mehr gibt.</summary>
    internal static int Aufraeumen(Microsoft.Data.Sqlite.SqliteConnection db) => db.Ausfuehren("""
        DELETE FROM inventar WHERE NOT EXISTS (SELECT 1 FROM arbeitsplaetze a WHERE a.kunde_id = inventar.kunde_id AND a.rechner = inventar.rechner COLLATE NOCASE)
            AND NOT EXISTS (SELECT 1 FROM geraete g WHERE g.kunde_id = inventar.kunde_id AND g.rechner = inventar.rechner COLLATE NOCASE)
        """) + Geraetetausch.Aufraeumen(db);
}
