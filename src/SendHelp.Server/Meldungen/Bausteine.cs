using SendHelp.Server.Vertrag;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>Antworten liest der Kunde als Hinweis, Lösungen stehen nur in der eigenen Notiz.</summary>
public enum Bausteinart { Antwort, Loesung }

public sealed record Baustein(long Id, Bausteinart Art, string Titel, string Text);

/// <summary>Die Notiz einer erledigten Meldung mit ähnlichem Problem.</summary>
public sealed record FruehereLoesung(Guid MeldungId, string Kunde, DateTime Um, string Problem, string Notiz);

/// <summary>Texte, die sich in einer Meldung mit einem Klick einfügen lassen.</summary>
public sealed class Bausteine(Datenbank datenbank) {
    public const int TitelZeichen = 80;

    /// <summary>So weit zurück wird nach Ähnlichem gesucht. Das hält die Seite auch nach Jahren schnell.</summary>
    private const int Durchsuchte = 1000;

    /// <summary>Kommen in fast jeder Meldung vor und sagen nichts über das Problem.</summary>
    private static readonly HashSet<string> Fuellwoerter = new(StringComparer.Ordinal) {
        "aber", "alle", "alles", "auch", "beim", "bitte", "computer", "danke", "dann", "dass", "diese", "dieser", "eine", "einem", "einen", "einer",
        "etwas", "funktioniert", "ganz", "geht", "gerade", "gestern", "guten", "habe", "haben", "hallo", "heute", "hier", "hilfe", "ihnen", "immer",
        "jetzt", "kann", "kein", "keine", "keinen", "können", "lässt", "mehr", "meine", "meinem", "meinen", "morgen", "nach", "nicht", "nichts", "noch",
        "nochmal", "oder", "plötzlich", "problem", "schon", "sehr", "sich", "seit", "sind", "ständig", "startet", "über", "wenn", "werden", "wieder", "wird", "wurde",
    };

    /// <summary>Was in das jeweilige Feld der Meldung passt.</summary>
    public static int TextZeichen(Bausteinart art) => art == Bausteinart.Antwort ? Grenzen.Hinweis : KundenGrenzen.Notiz;

    public IReadOnlyList<Baustein> Liste() {
        using var db = datenbank.Oeffnen();
        return [.. db.Zeilen("SELECT id, art, titel, text FROM bausteine", Lesen).OrderBy(b => b.Art).ThenBy(b => b.Titel, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <param name="id">Null legt einen neuen an.</param>
    /// <returns>Was dagegen spricht, oder null.</returns>
    public string? Speichern(long? id, Bausteinart art, string? titel, string? text) {
        (titel, text) = (titel?.Trim() ?? "", text?.Trim().ReplaceLineEndings("\n") ?? "");
        if (!Enum.IsDefined(art)) {
            return "Bitte wählen, wofür der Baustein ist.";
        }
        if (titel.Length is 0 or > TitelZeichen) {
            return $"Bitte einen Titel mit höchstens {TitelZeichen} Zeichen angeben.";
        }
        if (text.Length == 0 || text.Length > TextZeichen(art)) {
            return $"Bitte einen Text mit höchstens {TextZeichen(art)} Zeichen angeben.";
        }
        using var db = datenbank.Oeffnen();
        if (db.Wert<long>("SELECT COUNT(*) FROM bausteine WHERE art = $art AND titel = $titel AND id <> $id",
                ("$art", art.ToString()), ("$titel", titel), ("$id", id ?? 0)) > 0) {
            return $"Den Baustein „{titel}“ gibt es schon.";
        }
        var geaendert = id is null
            ? db.Ausfuehren("INSERT INTO bausteine (art, titel, text) VALUES ($art, $titel, $text)", ("$art", art.ToString()), ("$titel", titel), ("$text", text))
            : db.Ausfuehren("UPDATE bausteine SET art = $art, titel = $titel, text = $text WHERE id = $id",
                ("$art", art.ToString()), ("$titel", titel), ("$text", text), ("$id", id));
        return geaendert == 1 ? null : "Diesen Baustein gibt es nicht mehr.";
    }

    public void Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM bausteine WHERE id = $id", ("$id", id));
    }

    /// <summary>
    /// Notizen erledigter Meldungen, deren Text wichtige Wörter mit diesem teilt. Am meisten Gemeinsames zuerst,
    /// bei Gleichstand das vom selben Kunden und dann das Neueste. Gleiche Notizen erscheinen nur einmal.
    /// </summary>
    public IReadOnlyList<FruehereLoesung> Aehnliche(Guid id, string text, string kunde, int hoechstens) {
        var gesucht = Woerter(text);
        if (gesucht.Count == 0) {
            return [];
        }
        using var db = datenbank.Oeffnen();
        return [.. db.Zeilen("""
                SELECT m.id, k.name, m.eingegangen_um, m.text, m.notiz FROM meldungen m
                JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id
                WHERE m.status = 'Erledigt' AND m.notiz IS NOT NULL AND m.id <> $id ORDER BY m.eingegangen_um DESC LIMIT $viele
                """,
                z => new FruehereLoesung(Guid.Parse(z.GetString(0)), z.GetString(1),
                    DateTimeOffset.FromUnixTimeMilliseconds(z.GetInt64(2)).UtcDateTime, z.GetString(3), z.GetString(4)),
                ("$id", id.ToString()), ("$viele", Durchsuchte))
            .Select(l => (Loesung: l, Gemeinsam: Gemeinsame(gesucht, Woerter(l.Problem))))
            .Where(p => p.Gemeinsam > 0)
            .OrderByDescending(p => p.Gemeinsam).ThenByDescending(p => p.Loesung.Kunde == kunde).ThenByDescending(p => p.Loesung.Um)
            .Select(p => p.Loesung).DistinctBy(l => l.Notiz.Trim(), StringComparer.OrdinalIgnoreCase).Take(hoechstens)];
    }

    private static List<string> Woerter(string text) => [.. text.ToLowerInvariant()
        .Split([.. text.ToLowerInvariant().Where(z => !char.IsLetterOrDigit(z)).Distinct()], StringSplitOptions.RemoveEmptyEntries)
        .Where(w => w.Length >= 4 && !Fuellwoerter.Contains(w)).Distinct()];

    /// <summary>"Drucker" und "Druckers" gelten als dasselbe Wort.</summary>
    private static int Gemeinsame(List<string> a, List<string> b) => a.Count(x => b.Exists(y =>
        x == y || Math.Min(x.Length, y.Length) >= 5 && (x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal))));

    private static Baustein Lesen(SqliteDataReader z) => new(z.GetInt64(0), Enum.Parse<Bausteinart>(z.GetString(1)), z.GetString(2), z.GetString(3));
}
