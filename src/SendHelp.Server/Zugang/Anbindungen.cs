namespace SendHelp.Server;

public sealed record AnbindungZeile(long Id, string Name, DateTime? ZuletztUm, bool Gesperrt) {
    /// <summary>Womit sich das Programm zuletzt ausgewiesen hat, etwa „workDiary-plugin/sendhelp“.</summary>
    public string? Programm { get; init; }
}

/// <summary>
/// Zugänge für fremde Programme wie das Plugin in workDiary. Sie holen selbst ab: Der Dienst baut nie eine Verbindung
/// nach außen auf. Jede Anbindung hat einen eigenen Schlüssel, der sich sperren lässt.
/// </summary>
public sealed class Anbindungen(Datenbank datenbank, TimeProvider uhr) {
    /// <summary>Ein Plugin fragt oft. Für "zuletzt gemeldet" reicht eine Schreibung je Minute.</summary>
    private static readonly TimeSpan Schreibabstand = TimeSpan.FromMinutes(1);

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<AnbindungZeile> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, zuletzt_um, gesperrt, programm FROM anbindungen ORDER BY name COLLATE NOCASE",
            z => new AnbindungZeile(z.GetInt64(0), z.GetString(1), z.ZeitOderNull("zuletzt_um"), z.GetInt64(3) != 0) { Programm = z.TextOderNull("programm") });
    }

    /// <returns>Der Schlüssel. Gespeichert ist nur sein Hashwert.</returns>
    public string Anlegen(string name) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM anbindungen WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Die Anbindung \"{name}\" gibt es schon.");
        }
        var schluessel = Schluessel.Neu();
        db.Ausfuehren("INSERT INTO anbindungen (name, schluessel_hash) VALUES ($name, $hash)", ("$name", name), ("$hash", Schluessel.Hash(schluessel)));
        tx.Commit();
        return schluessel;
    }

    /// <returns>Was nicht stimmt, oder null, wenn die Anbindung jetzt so heißt.</returns>
    public string? Umbenennen(long id, string? name) {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > Vertrag.Grenzen.Name) {
            return "Bitte einen Namen angeben.";
        }
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM anbindungen WHERE name = $name AND id <> $id", ("$name", name), ("$id", id)) > 0) {
            return $"Die Anbindung „{name}“ gibt es schon.";
        }
        db.Ausfuehren("UPDATE anbindungen SET name = $name WHERE id = $id", ("$name", name), ("$id", id));
        tx.Commit();
        return null;
    }

    /// <summary>Der bisherige Schlüssel gilt sofort nicht mehr. Ihre Fremdtermine und was sie schon abgeholt hat, bleiben.</summary>
    /// <returns>Der neue Schlüssel, oder null, wenn es die Anbindung nicht gibt.</returns>
    public string? SchluesselErneuern(long id) {
        var schluessel = Schluessel.Neu();
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE anbindungen SET schluessel_hash = $hash WHERE id = $id", ("$hash", Schluessel.Hash(schluessel)), ("$id", id)) == 1 ? schluessel : null;
    }

    public bool Sperren(long id, bool gesperrt = true) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE anbindungen SET gesperrt = $gesperrt WHERE id = $id", ("$id", id), ("$gesperrt", gesperrt ? 1 : 0)) == 1;
    }

    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM anbindungen WHERE id = $id", ("$id", id)) == 1;
    }

    /// <summary>Prüft den Schlüssel und merkt sich ab und zu den Zeitpunkt.</summary>
    /// <returns>Nummer der Anbindung, oder null bei falschem oder gesperrtem Schlüssel.</returns>
    /// <param name="programm">Womit sich das Programm ausweist, schon geprüft.</param>
    public long? MeldetSich(string schluessel, string? programm = null) {
        using var db = datenbank.Oeffnen();
        var hash = Schluessel.Hash(schluessel);
        var treffer = db.Zeilen("SELECT id, zuletzt_um, programm FROM anbindungen WHERE schluessel_hash = $hash AND gesperrt = 0",
            z => (Id: z.GetInt64(0), Zuletzt: z.ZeitOderNull("zuletzt_um"), Programm: z.TextOderNull("programm")), ("$hash", hash));
        if (treffer.Count == 0) {
            return null;
        }
        if (treffer[0].Zuletzt is not { } zuletzt || Jetzt - zuletzt > Schreibabstand || (programm is not null && programm != treffer[0].Programm)) {
            db.Ausfuehren("UPDATE anbindungen SET zuletzt_um = $jetzt, programm = COALESCE($programm, programm) WHERE schluessel_hash = $hash",
                ("$jetzt", Jetzt.Millisekunden()), ("$hash", hash), ("$programm", programm));
        }
        return treffer[0].Id;
    }
}
