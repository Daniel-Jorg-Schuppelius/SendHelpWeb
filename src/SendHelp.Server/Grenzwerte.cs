namespace SendHelp.Server;

public sealed class Grenzwerte {
    public int ArbeitsplaetzeJeKunde { get; set; } = 200;

    /// <summary>Neue und wieder geöffnete Meldungen in zehn Minuten.</summary>
    public int AlarmeJeArbeitsplatz { get; set; } = 10;
    /// <summary>Antworten auf Rückfragen. Mehr als bei Meldungen, denn im Chat folgen kurze Sätze schnell aufeinander.</summary>
    public int AntwortenJeArbeitsplatz { get; set; } = 40;
    public int AlarmeJeKunde { get; set; } = 60;

    /// <summary>Je IP-Adresse, bremst das Raten von Kundencodes. Bei einer Verteilung kommen viele PCs eines Kunden von derselben Adresse.</summary>
    public int RegistrierungenJeMinute { get; set; } = 60;
}
