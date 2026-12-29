using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Alle PCs aller Kunden, damit Auffälliges nicht erst mit der nächsten Meldung auffällt.</summary>
public sealed class ComputerModel(Kunden kunden, Ansicht ansicht) : PageModel {
    /// <summary>So lange darf ein PC still sein, etwa über einen Urlaub.</summary>
    public const int StillTage = 14;

    public string? Art { get; private set; }
    public int Alle { get; private set; }
    public int Auffaellige { get; private set; }
    public int Stille { get; private set; }
    public int Veraltete { get; private set; }
    public Version? Neueste { get; private set; }
    public IReadOnlyList<Computerzeile> Liste { get; private set; } = [];

    public bool Still(Computerzeile c) => !c.Gesperrt && ansicht.Jetzt.UtcDateTime - c.ZuletztUm > TimeSpan.FromDays(StillTage);

    public bool Veraltet(Computerzeile c) => !c.Gesperrt && Neueste is not null && (c.Version is null || c.Version < Neueste);

    public void OnGet(string? art) {
        Art = art is "auffaellig" or "still" or "veraltet" ? art : null;
        var alle = kunden.Computeruebersicht();
        Neueste = kunden.NeuesteVersion();
        (Alle, Auffaellige, Stille, Veraltete) = (alle.Count, alle.Count(c => c.Daten.Auffaellig.Count > 0), alle.Count(Still), alle.Count(Veraltet));
        Liste = [.. alle.Where(c => Art switch { "auffaellig" => c.Daten.Auffaellig.Count > 0, "still" => Still(c), "veraltet" => Veraltet(c), _ => true })];
    }
}
