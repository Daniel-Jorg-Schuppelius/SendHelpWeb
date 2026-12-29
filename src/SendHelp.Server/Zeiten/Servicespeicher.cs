using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Bis">Letzter freier Tag, bei einem einzelnen derselbe wie <paramref name="Von"/>.</param>
public sealed record Schliesszeit(long Id, DateOnly Von, DateOnly Bis, string Name) {
    public bool Umfasst(DateOnly tag) => tag >= Von && tag <= Bis;
}

/// <summary>Einzelne Werte, die auf der Webseite eingestellt werden.</summary>
public sealed class Ablage(Datenbank datenbank) {
    public string? Lesen(string name) {
        using var db = datenbank.Oeffnen();
        return db.Wert<string>("SELECT wert FROM einstellungen WHERE name = $name", ("$name", name));
    }

    public void Setzen(string name, string wert) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("INSERT INTO einstellungen (name, wert) VALUES ($name, $wert) ON CONFLICT (name) DO UPDATE SET wert = excluded.wert",
            ("$name", name), ("$wert", wert));
    }
}

/// <summary>
/// Hält Servicezeiten und freie Tage in der Datenbank. Änderungen gelten sofort. Solange auf der Webseite nichts
/// gespeichert wurde, gilt die Einstellungsdatei.
/// </summary>
public sealed class Servicespeicher(Datenbank datenbank, Ablage ablage, Servicezeiten zeiten) {
    public const int HinweisZeichen = 300;
    public const int NameZeichen = 100;
    private const string Eintrag = "servicezeiten";

    private sealed record Gespeichert(DayOfWeek[] Tage, TimeOnly Von, TimeOnly Bis, string? Hinweis, Bundesland? Land);

    /// <summary>Beim Start, bevor jemand die Servicezeiten benutzt.</summary>
    public void Laden() {
        if (ablage.Lesen(Eintrag) is { } text && JsonSerializer.Deserialize<Gespeichert>(text) is { } g) {
            (zeiten.Tage, zeiten.Von, zeiten.Bis, zeiten.Hinweis, zeiten.Land) = (g.Tage, g.Von, g.Bis, g.Hinweis, g.Land);
        }
        SchliesszeitenLaden();
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? Speichern(IEnumerable<DayOfWeek> tage, TimeOnly? von, TimeOnly? bis, string? hinweis, Bundesland? land) {
        DayOfWeek[] gewaehlt = [.. tage.Where(Enum.IsDefined).Distinct().OrderBy(t => ((int)t + 6) % 7)];
        hinweis = string.IsNullOrWhiteSpace(hinweis) ? null : hinweis.Trim();
        // Ohne einen einzigen Tag riefe nie wieder etwas an.
        if (gewaehlt.Length == 0) {
            return "Bitte mindestens einen Tag wählen.";
        }
        if (von is not { } v || bis is not { } b || v >= b) {
            return "Das Ende muss nach dem Beginn liegen.";
        }
        if (hinweis?.Length > HinweisZeichen) {
            return "Der Hinweis ist zu lang.";
        }
        ablage.Setzen(Eintrag, JsonSerializer.Serialize(new Gespeichert(gewaehlt, v, b, hinweis, land)));
        Laden();
        return null;
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? SchliesszeitSpeichern(DateOnly? von, DateOnly? bis, string? name) {
        if (von is not { } v) {
            return "Bitte einen Tag angeben.";
        }
        var b = bis ?? v;
        if (b < v || b.DayNumber - v.DayNumber > 366) {
            return "Der letzte Tag muss nach dem ersten liegen, höchstens ein Jahr später.";
        }
        name = string.IsNullOrWhiteSpace(name) ? "Geschlossen" : name.Trim();
        if (name.Length > NameZeichen) {
            return "Der Name ist zu lang.";
        }
        using (var db = datenbank.Oeffnen()) {
            db.Ausfuehren("INSERT INTO schliesszeiten (von, bis, name) VALUES ($von, $bis, $name)",
                ("$von", Zeiten.Tagestext(v)), ("$bis", Zeiten.Tagestext(b)), ("$name", name));
        }
        SchliesszeitenLaden();
        return null;
    }

    public void SchliesszeitLoeschen(long id) {
        using (var db = datenbank.Oeffnen()) {
            db.Ausfuehren("DELETE FROM schliesszeiten WHERE id = $id", ("$id", id));
        }
        SchliesszeitenLaden();
    }

    private void SchliesszeitenLaden() {
        using var db = datenbank.Oeffnen();
        zeiten.Schliesszeiten = db.Zeilen("SELECT id, von, bis, name FROM schliesszeiten ORDER BY von, id", Lesen);
    }

    private static Schliesszeit Lesen(SqliteDataReader z) =>
        new(z.GetInt64(0), Zeiten.TagLesen(z.GetString(1))!.Value, Zeiten.TagLesen(z.GetString(2))!.Value, z.GetString(3));
}
