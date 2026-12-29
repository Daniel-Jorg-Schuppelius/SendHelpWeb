using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class KundenModel(Kunden kunden, Kundencodes kundencodes) : PageModel {
    public IReadOnlyList<Kunde> Liste { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }
    public string? Name { get; private set; }

    public void OnGet() => Liste = kunden.Liste();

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
