namespace SendHelp.Server.Web;

/// <summary>Kundencode oder Schlüssel, der nur in dieser einen Antwort steht.</summary>
public sealed record Einmalig(string Titel, string Wert, string Hinweis) {
    public static Einmalig Kundencode(string kunde, string code, string dauer) => new($"Kundencode für {kunde}", code,
        $"Er wird nur jetzt angezeigt und gilt {Kundencodes.Dauertext(dauer)}, auch für mehrere PCs. Gebraucht wird er nur beim Installieren.");
}
