using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class AnmeldenModel(Anmeldung anmeldung, Anmeldebremse bremse) : PageModel {
    public string? Fehler { get; private set; }
    public string? Name { get; private set; }
    public string? Zurueck { get; private set; }

    public void OnGet(string? zurueck) => Zurueck = zurueck;

    public IActionResult OnPost(string? name, string? kennwort, string? code, string? zurueck) {
        (Name, Zurueck) = (name, zurueck);
        var adresse = HttpContext.Connection.RemoteIpAddress;
        if (!bremse.Versuchen(adresse)) {
            Fehler = "Zu viele Fehlversuche. Bitte in einer Viertelstunde noch einmal versuchen.";
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return Page();
        }
        if (anmeldung.Anmelden(name ?? "", kennwort ?? "", code ?? "") is not { } sitzung) {
            Fehler = "Name, Kennwort oder Einmalcode stimmt nicht. Jeder Einmalcode und jeder Wiederherstellungscode gilt nur einmal.";
            return Page();
        }
        bremse.Gelungen(adresse);
        Sitzung.Setzen(HttpContext, sitzung);
        // Nur eigene Seiten, sonst könnte ein Link nach der Anmeldung auf eine fremde führen.
        return Url.IsLocalUrl(zurueck) ? LocalRedirect(zurueck) : RedirectToPage("/Start/Start");
    }
}
