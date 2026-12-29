using System.Text.Json;
using System.Text.RegularExpressions;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server;

/// <summary>Holt aus der Diagnose, was zum Verbinden nötig ist. Die Diagnose kommt vom Kunden und kann alles enthalten.</summary>
public static partial class Fernwartung {
    [GeneratedRegex(@"^(?<id>[0-9]{1,3}( ?[0-9]{3}){2,3})( \((?<hinweis>[^)]{1,60})\))?$")]
    private static partial Regex IdMitHinweis();

    public static Diagnose? DiagnoseLesen(string? json) {
        try {
            var d = json is null ? null : JsonSerializer.Deserialize<Diagnose>(json, JsonSerializerOptions.Web);
            // Trotz der Typen fehlt in fremdem JSON womöglich jede Liste und jeder Text.
            return d?.Gruppen is null ? null : new Diagnose([.. d.Gruppen.Where(g => g?.Werte is not null).Select(g =>
                new DiagnoseGruppe(g.Schluessel ?? "", g.Titel ?? "", [.. g.Werte.Where(w => w is not null).Select(w => new DiagnoseWert(w.Name ?? "", w.Wert ?? ""))]))]);
        } catch (JsonException) {
            return null;
        }
    }

    /// <summary>
    /// Nur die Gruppen, aus denen die Listen etwas zeigen: Fernwartung, Windows und Laufwerke. Die ganze Diagnose ist oft
    /// zwanzigmal so groß und wird nur in der einzelnen Meldung gebraucht.
    /// </summary>
    /// <returns>Null ohne Diagnose. Sonst immer ein Text, auch wenn keine der Gruppen dabei ist.</returns>
    public static string? Kurz(string? json) => json is null ? null : JsonSerializer.Serialize(
        new Diagnose([.. (DiagnoseLesen(json)?.Gruppen ?? []).Where(g => g.Schluessel is DiagnoseSchluessel.Fernwartung or DiagnoseSchluessel.Windows or DiagnoseSchluessel.Leistung)]),
        JsonSerializerOptions.Web);

    public static IReadOnlyList<Fernziel> Ziele(Diagnose? diagnose) => [.. (diagnose?.Gruppen ?? [])
        .Where(g => g.Schluessel == DiagnoseSchluessel.Fernwartung)
        .SelectMany(g => g.Werte)
        .Select(w => (w.Name, Treffer: IdMitHinweis().Match(w.Wert)))
        .Where(w => w.Treffer.Success)
        .Select(w => new Fernziel(w.Name, w.Treffer.Groups["id"].Value.Replace(" ", "", StringComparison.Ordinal),
            w.Treffer.Groups["hinweis"] is { Success: true, Value: var h } ? h : null))
        .Take(5)];
}
