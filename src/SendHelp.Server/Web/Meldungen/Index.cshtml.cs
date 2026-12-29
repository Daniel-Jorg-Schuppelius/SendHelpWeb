using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class IndexModel(Meldungen meldungen, Leitstand leitstand) : PageModel {
    public Leitstandansicht Stand { get; private set; } = null!;

    public void OnGet(string? liste) => Stand = leitstand.Bauen(User.Betreuer(), null, liste)!;

    /// <summary>Der Knopf in den Listen. Danach geht es dorthin zurück, wo er stand.</summary>
    public IActionResult OnPostGesehen(Guid id, string? zurueck) {
        try {
            meldungen.StatusSetzen(id, MeldungsStatus.Gesehen, null, null, Weg.Pc, User.Betreuer());
        } catch (ApiFehler) {
            // Inzwischen woanders beantwortet oder gelöscht. Die neu geladene Liste zeigt den jetzigen Stand.
        }
        return Url.IsLocalUrl(zurueck) ? LocalRedirect(zurueck) : RedirectToPage();
    }
}
