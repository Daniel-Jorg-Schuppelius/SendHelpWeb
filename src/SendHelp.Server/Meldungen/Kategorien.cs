namespace SendHelp.Server;

/// <param name="Meldungen">Wie viele Meldungen sie gerade tragen.</param>
public sealed record Kategorie(long Id, string Name, int Meldungen);

/// <summary>
/// Worum es in einer Meldung geht, etwa Drucker oder E-Mail. Die Liste pflegt die Verwaltung; der Kunde sieht davon nichts.
/// </summary>
public sealed class Kategorien(Datenbank datenbank) {
    public const int Zeichen = 60;
    public const int Hoechstens = 50;

    public List<Kategorie> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT k.id, k.name, (SELECT COUNT(*) FROM meldungen m WHERE m.kategorie_id = k.id) FROM kategorien k ORDER BY k.name COLLATE NOCASE",
            z => new Kategorie(z.GetInt64(0), z.GetString(1), z.GetInt32(2)));
    }

    /// <param name="id">Null legt eine neue an.</param>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? Speichern(long? id, string? name) {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > Zeichen) {
            return $"Bitte einen Namen mit höchstens {Zeichen} Zeichen angeben.";
        }
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM kategorien WHERE name = $name AND id IS NOT $id", ("$name", name), ("$id", id)) > 0) {
            return $"Die Kategorie „{name}“ gibt es schon.";
        }
        if (id is null && db.Wert<long>("SELECT COUNT(*) FROM kategorien") >= Hoechstens) {
            return $"Mehr als {Hoechstens} Kategorien gehen nicht.";
        }
        var geschrieben = id is null ? db.Ausfuehren("INSERT INTO kategorien (name) VALUES ($name)", ("$name", name))
            : db.Ausfuehren("UPDATE kategorien SET name = $name WHERE id = $id", ("$name", name), ("$id", id));
        tx.Commit();
        return geschrieben == 1 ? null : "Diese Kategorie gibt es nicht mehr.";
    }

    /// <summary>Ihre Meldungen bleiben und stehen danach ohne Kategorie da.</summary>
    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM kategorien WHERE id = $id", ("$id", id)) == 1;
    }
}
