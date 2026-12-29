namespace SendHelp.Server;

public sealed record EmpfaengerZeile(long Id, string Name, DateTime? ZuletztUm, bool Gesperrt);

/// <summary>Die Empfänger am PC des Betreuers. Jeder liest mit seinem Schlüssel alle Meldungen mit.</summary>
public sealed class Empfaengerzugaenge(Datenbank datenbank, TimeProvider uhr) {
    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public List<EmpfaengerZeile> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, zuletzt_um, gesperrt FROM empfaenger ORDER BY name",
            z => new EmpfaengerZeile(z.GetInt64(0), z.GetString(1), z.ZeitOderNull("zuletzt_um"), z.GetInt64(3) != 0));
    }

    public string Anlegen(string name) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM empfaenger WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Den Empfänger \"{name}\" gibt es schon.");
        }
        var schluessel = Schluessel.Neu();
        db.Ausfuehren("INSERT INTO empfaenger (name, schluessel_hash) VALUES ($name, $hash)",
            ("$name", name), ("$hash", Schluessel.Hash(schluessel)));
        tx.Commit();
        return schluessel;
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
    public bool MeldetSich(string schluessel) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE empfaenger SET zuletzt_um = $jetzt WHERE schluessel_hash = $hash AND gesperrt = 0",
            ("$jetzt", Jetzt.Millisekunden()), ("$hash", Schluessel.Hash(schluessel))) == 1;
    }
}
