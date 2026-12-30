using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class KundenModel(Kunden kunden, Kundencodes kundencodes) : PageModel {
    public IReadOnlyList<Kunde> Liste { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }
    public string? Name { get; private set; }

    /// <summary>Ob gerade die ruhenden Kunden gezeigt werden.</summary>
    public bool Stillgelegte { get; private set; }
    public int Aktive { get; private set; }
    public int Ruhende { get; private set; }

    public void OnGet(bool stillgelegt = false) {
        var alle = kunden.Liste(mitStillgelegten: true);
        (Aktive, Ruhende) = (alle.Count(k => k.StillgelegtUm is null), alle.Count(k => k.StillgelegtUm is not null));
        Stillgelegte = stillgelegt && Ruhende > 0;
        Liste = [.. alle.Where(k => k.StillgelegtUm is not null == Stillgelegte)];
    }

    public IActionResult OnPost(string? name, string dauer = Kundencodes.Standard) {
        Name = name = name?.Trim() ?? "";
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else {
            try {
                Neu = Einmalig.Kundencode(name, kundencodes.KundeAnlegen(name, dauer), dauer);
            } catch (ApiFehler e) {
                Fehler = e.Message;
            }
        }
        OnGet();
        return Page();
    }
}
