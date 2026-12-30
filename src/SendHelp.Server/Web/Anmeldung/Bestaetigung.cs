namespace SendHelp.Server.Web;

/// <summary>
/// Verlangt vor Endgültigem und vor neuen Empfängern einen frischen Einmalcode. Fehlversuche zählen je Adresse wie beim
/// Anmelden und zusätzlich je Betreuer: Wer eine fremde Sitzung hat, könnte den Code sonst von vielen Adressen aus raten.
/// </summary>
public sealed class Bestaetigung(Anmeldung anmeldung, Anmeldebremse bremse, TimeProvider uhr) {
    public const int FehlerJeBetreuer = 5;
    private readonly Dictionary<string, (int Anzahl, DateTimeOffset Bis)> _fehler = [];
    private readonly Lock _schloss = new();

    /// <returns>Was dagegen spricht, oder null.</returns>
    /// <param name="auchNotcode">Ob auch ein Wiederherstellungscode gilt, siehe <see cref="Anmeldung.CodePruefen"/>.</param>
    public string? Fehler(HttpContext http, string? code, bool auchNotcode = false) {
        var adresse = http.Connection.RemoteIpAddress;
        if (!bremse.Versuchen(adresse)) {
            return "Zu viele Fehlversuche. Bitte in einer Viertelstunde noch einmal versuchen.";
        }
        var name = http.User.Identity?.Name ?? "";
        if (!anmeldung.CodePruefen(name, code ?? "", auchNotcode)) {
            if (ZuOftFalsch(name)) {
                // Die Sitzung gilt als nicht mehr vertrauenswürdig. Der echte Betreuer meldet sich einfach neu an.
                anmeldung.SitzungenBeenden(name);
                Sitzung.Loeschen(http);
                return "Zu viele falsche Einmalcodes. Du bist abgemeldet, bitte neu anmelden.";
            }
            return "Der Einmalcode stimmt nicht oder wurde schon benutzt. Bitte auf den nächsten warten.";
        }
        bremse.Gelungen(adresse);
        lock (_schloss) {
            _fehler.Remove(name);
        }
        return null;
    }

    private bool ZuOftFalsch(string name) {
        var jetzt = uhr.GetUtcNow();
        lock (_schloss) {
            var stand = _fehler.TryGetValue(name, out var s) && s.Bis > jetzt ? s : (Anzahl: 0, Bis: jetzt + Anmeldebremse.Pause);
            if (stand.Anzahl + 1 >= FehlerJeBetreuer) {
                _fehler.Remove(name);
                return true;
            }
            _fehler[name] = (stand.Anzahl + 1, stand.Bis);
            return false;
        }
    }
}
