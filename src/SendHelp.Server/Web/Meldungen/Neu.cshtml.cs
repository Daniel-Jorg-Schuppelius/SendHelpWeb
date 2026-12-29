using System.Globalization;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Anrufe und Mails selbst notieren.</summary>
public sealed class NeuModel(Kunden kunden, Meldungen meldungen, Uhren uhren) : PageModel {
    public IReadOnlyList<(Kunde Kunde, IReadOnlyList<Computer> Computer)> Kunden { get; private set; } = [];
    public string? Fehler { get; private set; }

    /// <summary>"k1" für einen Kunden, "c1-7" für dessen Computer 7.</summary>
    public string? Wo { get; private set; }
    public string? Text { get; private set; }
    public string? Rueckruf { get; private set; }
    public Herkunft Herkunft { get; private set; } = Herkunft.Telefon;
    public Dringlichkeit Dringlichkeit { get; private set; } = Dringlichkeit.Stoert;
    public bool UhrStarten { get; private set; } = true;

    public void OnGet(long? kunde) {
        Wo ??= kunde is null ? null : string.Create(CultureInfo.InvariantCulture, $"k{kunde}");
        Kunden = [.. kunden.Liste().Select(k => (k, (IReadOnlyList<Computer>)kunden.Computer(k.Id)))];
    }

    public IActionResult OnPost(string? wo, string? text, string? rueckruf, Herkunft? herkunft, Dringlichkeit? dringlichkeit, bool uhrStarten) {
        (Wo, Text, Rueckruf, UhrStarten) = (wo, text, rueckruf, uhrStarten);
        Herkunft = herkunft is { } h && Enum.IsDefined(h) ? h : Herkunft.Telefon;
        Dringlichkeit = dringlichkeit is { } d && Enum.IsDefined(d) ? d : Dringlichkeit.Stoert;
        var ziel = WoLesen(wo);
        Fehler = ziel is null ? "Bitte einen Kunden wählen."
            : string.IsNullOrWhiteSpace(text) ? "Bitte kurz schreiben, worum es geht."
            : text.Length > Grenzen.Text ? "Der Text ist zu lang."
            : rueckruf?.Length > Grenzen.Rueckrufnummer ? "Die Rückrufnummer ist zu lang."
            : null;
        if (Fehler is null) {
            if (meldungen.SelbstAnlegen(ziel!.Value.Kunde, ziel.Value.Platz, Herkunft, Dringlichkeit, text!, rueckruf, User.Betreuer()) is { } id) {
                if (uhrStarten) {
                    uhren.Starten(id, User.Betreuer());
                }
                return RedirectToPage("/Meldungen/Meldung", new { id });
            }
            Fehler = "Diesen Kunden oder Computer gibt es nicht mehr.";
        }
        OnGet(null);
        return Page();
    }

    internal static (long Kunde, long? Platz)? WoLesen(string? wo) {
        static long? Zahl(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var zahl) ? zahl : null;
        return wo is ['k', .. var nur] && Zahl(nur) is { } kunde ? (kunde, null)
            : wo is ['c', .. var beide] && beide.Split('-') is [var k, var c] && Zahl(k) is { } von && Zahl(c) is { } platz ? (von, platz) : null;
    }
}
