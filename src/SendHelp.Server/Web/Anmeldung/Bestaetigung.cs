namespace SendHelp.Server.Web;

/// <summary>Verlangt vor Endgültigem und vor neuen Empfängern einen frischen Einmalcode. Fehlversuche zählen wie beim Anmelden.</summary>
public sealed class Bestaetigung(Anmeldung anmeldung, Anmeldebremse bremse) {
    /// <returns>Was dagegen spricht, oder null.</returns>
    public string? Fehler(HttpContext http, string? code) {
        var adresse = http.Connection.RemoteIpAddress;
        if (!bremse.Versuchen(adresse)) {
            return "Zu viele Fehlversuche. Bitte in einer Viertelstunde noch einmal versuchen.";
        }
        if (!anmeldung.CodePruefen(http.User.Identity?.Name ?? "", code ?? "")) {
            return "Der Einmalcode stimmt nicht oder wurde schon benutzt. Bitte auf den nächsten warten.";
        }
        bremse.Gelungen(adresse);
        return null;
    }
}
