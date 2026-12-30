namespace SendHelp.Server.Web;

/// <summary>Kopf und Reiter der Kundenakte.</summary>
/// <param name="Reiter">Das Blatt, das gerade vorn liegt.</param>
public sealed record Kundenkopf(Kunde Kunde, string Reiter, int Meldungen, int Computer, int Termine, int Kontakte) {
    /// <summary>Wie viele verschiedene Menschen sich an den PCs des Kunden angemeldet haben.</summary>
    public int Benutzer { get; init; }

    public const string Uebersicht = "uebersicht", Einstellungen = "einstellungen";

    public IReadOnlyList<(string Name, string Titel, int Zahl)> Blaetter => [
        (Uebersicht, "Übersicht", 0), ("meldungen", "Meldungen", Meldungen), ("computer", "Computer", Computer), ("benutzer", "Benutzer", Benutzer), ("zeiten", "Zeiten", 0),
        ("termine", "Termine", Termine), ("kontakte", "Kontakte", Kontakte), (Einstellungen, "Einstellungen", 0)];

    public string Adresse(string reiter) => $"/kunden/{Kunde.Id}{reiter switch { Uebersicht => "", Einstellungen => "/einstellungen", _ => $"?reiter={reiter}" }}";

    public static Kundenkopf Bauen(Kunde kunde, string reiter, Kunden kunden, Meldungen meldungen, Termine termine) {
        var computer = kunden.Computer(kunde.Id);
        return new(kunde, reiter, meldungen.Anzahl(kunde.Id), computer.DistinctBy(c => c.Rechner, StringComparer.OrdinalIgnoreCase).Count(),
            termine.ZumKunden(kunde.Id, jeReihe: true).Count, kunden.Personen(kunde.Id).Count + (kunde.Ansprechpartner is null ? 0 : 1)) {
            Benutzer = computer.DistinctBy(c => c.Benutzer, StringComparer.OrdinalIgnoreCase).Count(),
        };
    }
}
