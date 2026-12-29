namespace SendHelp.Server.Web;

/// <summary>Kundencode oder Schlüssel, der nur in dieser einen Antwort steht.</summary>
public sealed record Einmalig(string Titel, string Wert, string Hinweis) {
    /// <summary>Ein zweiter Wert, der zum ersten gehört, etwa das Geheimnis zum Kennwort.</summary>
    public (string Titel, string Wert)? Dazu { get; init; }

    /// <summary>Kennwort und Geheimnis eines Betreuers, frisch angelegt oder zurückgesetzt.</summary>
    public static Einmalig Zugang(string betreuer, BetreuerZugang zugang) => new($"Kennwort für {betreuer}", zugang.Kennwort,
        "Beides wird nur jetzt angezeigt. Das Geheimnis kommt in eine Authenticator-App, von Hand oder als Adresse: "
        + $"otpauth://totp/SendHelp:{Uri.EscapeDataString(betreuer)}?secret={zugang.Geheimnis}&issuer=SendHelp") {
        Dazu = ("Geheimnis für die Authenticator-App", zugang.Geheimnis),
    };

    public static Einmalig Kundencode(string kunde, string code, string dauer) => new($"Kundencode für {kunde}", code,
        $"Er wird nur jetzt angezeigt und gilt {Kundencodes.Dauertext(dauer)}, auch für mehrere PCs. Gebraucht wird er nur beim Installieren.");
}
