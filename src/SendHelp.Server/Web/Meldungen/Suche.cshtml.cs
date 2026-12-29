using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>
/// Sucht überall zugleich. Der Begriff kommt nur per POST und steht damit in keiner Adresse und keinem Protokoll.
/// Das Skript holt sich aus derselben Seite nur die Treffer.
/// </summary>
public sealed class SucheModel(Kunden kunden, Meldungen meldungen) : PageModel {
    public const int Mindestens = 2;

    public string? Suche { get; private set; }
    public IReadOnlyList<Kunde> Kunden { get; private set; } = [];
    public IReadOnlyList<(long KundeId, string Kunde, string Rechner, string Benutzer)> Computer { get; private set; } = [];
    public IReadOnlyList<Listenzeile> Meldungen { get; private set; } = [];

    public void OnGet() { }

    public void OnPost(string? suche) {
        Suche = suche?.Trim() is { Length: > MeldungenModel.SucheZeichen } lang ? lang[..MeldungenModel.SucheZeichen] : suche?.Trim();
        if (Suche is not { Length: >= Mindestens }) {
            return;
        }
        Kunden = kunden.Suchen(Suche, 6);
        Computer = kunden.ComputerSuchen(Suche, 6);
        Meldungen = meldungen.Liste(nurOffene: false, suche: Suche, hoechstens: 8);
    }
}
