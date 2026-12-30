using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class ProtokollModel(Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<Aenderung> Liste { get; private set; } = [];
    public string? Suche { get; private set; }

    public void OnGet(string? suche) {
        Suche = string.IsNullOrWhiteSpace(suche) ? null : suche.Trim() is { Length: > 200 } lang ? lang[..200] : suche.Trim();
        Liste = aenderungen.Liste(Suche);
    }
}
