using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class AbmeldenModel(Anmeldung anmeldung) : PageModel {
    public IActionResult OnGet() => RedirectToPage("/Start/Start");

    public IActionResult OnPost() {
        TempData.Clear();
        if (Sitzung.Lesen(HttpContext) is { } sitzung) {
            anmeldung.Abmelden(sitzung);
        }
        Sitzung.Loeschen(HttpContext);
        return RedirectToPage("/Anmeldung/Anmelden");
    }
}
