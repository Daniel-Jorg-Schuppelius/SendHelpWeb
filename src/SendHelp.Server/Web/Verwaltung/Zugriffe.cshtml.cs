using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Wer den Dienst aufgerufen hat. Nur zum Ansehen, gelöscht wird allein nach der Frist.</summary>
public sealed class ZugriffeModel(Zugriffsprotokoll protokoll, Loeschfristen fristen) : PageModel {
    public const string Alle = "alle";
    public const int AdressenHoechstens = 200;
    public const int ZeilenHoechstens = 300;

    /// <summary>Null steht für alle vorhandenen Tage.</summary>
    public DateOnly? Tag { get; private set; }
    public string? Art { get; private set; }
    public string? Adresse { get; private set; }
    public bool ZuGross { get; private set; }
    public int Frist => fristen.Zugriff;
    public IReadOnlyList<DateOnly> Tage { get; private set; } = [];
    public IReadOnlyList<Besucher> Besucher { get; private set; } = [];
    public int Adressen { get; private set; }

    /// <summary>Die neuesten zuerst, nur mit gewählter Adresse.</summary>
    public IReadOnlyList<Zugriff> Zeilen { get; private set; } = [];

    public IActionResult OnGet(string? tag, string? art) => Laden(tag, art, null);

    /// <summary>Die Adresse kommt nur per POST, wie jeder Suchbegriff: So steht sie in keinem Protokoll davor.</summary>
    public IActionResult OnPost(string? adresse, string? tag, string? art) => Laden(tag, art, System.Net.IPAddress.TryParse(adresse, out var ip) ? ip.ToString() : null);

    private IActionResult Laden(string? tag, string? art, string? adresse) {
        if (tag is not (null or "" or Alle) && Zeiten.TagLesen(tag) is null) {
            return NotFound();
        }
        Art = art is "zugang" or "abgewiesen" ? art : null;
        Adresse = adresse;
        Tage = [.. protokoll.Tage().Append(protokoll.Heute).Distinct().OrderDescending()];
        Tag = tag == Alle ? null : Zeiten.TagLesen(tag) ?? protokoll.Heute;
        DateOnly[] gewaehlt = Tag is { } t ? [t] : [.. Tage];
        if (Tag is null && protokoll.Groesse() > Zugriffsprotokoll.LesenHoechstens) {
            ZuGross = true;
            return Page();
        }
        var (besucher, letzte) = protokoll.Auswerten(gewaehlt, adresse, ZeilenHoechstens);
        Zeilen = letzte;
        var passende = besucher.Where(b => Art switch { "zugang" => b.Zugang != Zugang.Keiner, "abgewiesen" => b.Zugang == Zugang.Keiner, _ => true }).ToList();
        Adressen = passende.Count;
        Besucher = adresse is null ? [.. passende.OrderByDescending(b => b.Zuletzt).Take(AdressenHoechstens)] : besucher;
        return Page();
    }

    public static string Ergebnis(Zugriff z) => z.Fehlanmeldung ? "Falsche Anmeldung"
        : z.Art == Zugang.Webseite && z.Methode == "POST" && z.Status == 302 ? "Angemeldet"
        : z.Status switch {
            499 => "Abgebrochen",
            401 or 403 => $"Abgelehnt ({z.Status})",
            404 => "Gibt es nicht (404)",
            429 => "Gesperrt, zu oft (429)",
            >= 500 => $"Fehler ({z.Status})",
            >= 400 => $"Abgewiesen ({z.Status})",
            >= 300 => $"Weitergeleitet ({z.Status})",
            _ => $"Beantwortet ({z.Status})",
        };
}
