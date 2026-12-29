using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class AuswertungModel(Statistik statistik) : PageModel {
    public Auswertung Zahlen { get; private set; } = null!;

    public void OnGet() => Zahlen = statistik.Rechnen();
}
