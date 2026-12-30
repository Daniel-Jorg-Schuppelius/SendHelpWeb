namespace SendHelp.Server;

/// <param name="Betreuer">Name dessen, für den zählt, was an diesem Empfänger geschieht.</param>
public sealed record EmpfaengerZeile(long Id, string Name, DateTime? ZuletztUm, bool Gesperrt, long? BetreuerId = null, string? Betreuer = null) {
    /// <summary>Die Version von SendHelp, wenn der Empfänger sie nennt.</summary>
    public string? Version { get; init; }
}

/// <summary>Ein Empfänger, der sich gerade mit gültigem Schlüssel gemeldet hat.</summary>
/// <param name="BetreuerId">Null, solange er keinem Betreuer zugeordnet ist.</param>
public sealed record Empfaenger(long Id, long? BetreuerId);

/// <summary>Die Empfänger am PC des Betreuers. Jeder liest mit seinem Schlüssel alle Meldungen mit.</summary>
public sealed class Empfaengerzugaenge(Datenbank datenbank, TimeProvider uhr) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<EmpfaengerZeile> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT e.id, e.name, e.zuletzt_um, e.gesperrt, e.betreuer_id, b.name AS betreuer, e.version FROM empfaenger e LEFT JOIN betreuer b ON b.id = e.betreuer_id ORDER BY e.name",
            z => new EmpfaengerZeile(z.GetInt64(0), z.GetString(1), z.ZeitOderNull("zuletzt_um"), z.GetInt64(3) != 0, z.IsDBNull(4) ? null : z.GetInt64(4), z.TextOderNull("betreuer")) { Version = z.TextOderNull("version") });
    }

    /// <param name="betreuer">Für wen zählt, was am Empfänger geschieht. Null, wenn das noch offen ist.</param>
    public string Anlegen(string name, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM empfaenger WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Den Empfänger \"{name}\" gibt es schon.");
        }
        var schluessel = Schluessel.Neu();
        db.Ausfuehren("INSERT INTO empfaenger (name, schluessel_hash, betreuer_id) VALUES ($name, $hash, $wer)",
            ("$name", name), ("$hash", Schluessel.Hash(schluessel)), ("$wer", betreuer));
        tx.Commit();
        return schluessel;
    }

    /// <returns>Falsch, wenn es den Empfänger oder den Betreuer nicht gibt.</returns>
    public bool Zuordnen(long id, long? betreuer) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE empfaenger SET betreuer_id = $wer WHERE id = $id AND ($wer IS NULL OR EXISTS (SELECT 1 FROM betreuer WHERE id = $wer))",
            ("$id", id), ("$wer", betreuer)) == 1;
    }

    /// <returns>Was nicht stimmt, oder null, wenn der Empfänger jetzt so heißt.</returns>
    public string? Umbenennen(long id, string? name) {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > Vertrag.Grenzen.Name) {
            return "Bitte einen Namen angeben.";
        }
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM empfaenger WHERE name = $name AND id <> $id", ("$name", name), ("$id", id)) > 0) {
            return $"Den Empfänger „{name}“ gibt es schon.";
        }
        db.Ausfuehren("UPDATE empfaenger SET name = $name WHERE id = $id", ("$name", name), ("$id", id));
        tx.Commit();
        return null;
    }

    /// <summary>Der bisherige Schlüssel gilt sofort nicht mehr, etwa nach einem verlorenen Notebook.</summary>
    /// <returns>Der neue Schlüssel, oder null, wenn es den Empfänger nicht gibt.</returns>
    public string? SchluesselErneuern(long id) {
        var schluessel = Schluessel.Neu();
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE empfaenger SET schluessel_hash = $hash WHERE id = $id", ("$hash", Schluessel.Hash(schluessel)), ("$id", id)) == 1 ? schluessel : null;
    }

    public bool Sperren(string name, bool gesperrt = true) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE empfaenger SET gesperrt = $gesperrt WHERE name = $name", ("$name", name), ("$gesperrt", gesperrt ? 1 : 0)) == 1;
    }

    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM empfaenger WHERE id = $id", ("$id", id)) == 1;
    }

    /// <summary>Prüft den Schlüssel und merkt sich den Zeitpunkt als Lebenszeichen.</summary>
    /// <returns>Null bei falschem oder gesperrtem Schlüssel.</returns>
    /// <param name="version">Die Version von SendHelp, falls das Programm sie nennt.</param>
    public Empfaenger? MeldetSich(string schluessel, string? version = null) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("UPDATE empfaenger SET zuletzt_um = $jetzt, version = COALESCE($version, version) WHERE schluessel_hash = $hash AND gesperrt = 0 RETURNING id, betreuer_id",
            z => new Empfaenger(z.GetInt64(0), z.IsDBNull(1) ? null : z.GetInt64(1)),
            ("$jetzt", Jetzt.Millisekunden()), ("$hash", Schluessel.Hash(schluessel)), ("$version", version)).FirstOrDefault();
    }
}
