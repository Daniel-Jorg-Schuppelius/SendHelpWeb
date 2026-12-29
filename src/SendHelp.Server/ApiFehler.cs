namespace SendHelp.Server;

/// <summary>
/// Beendet eine Anfrage mit einem HTTP-Status. Der Text geht an den Aufrufer und darf deshalb weder
/// Meldungsinhalte noch Einzelheiten über fremde Daten enthalten.
/// </summary>
public sealed class ApiFehler(int status, string message, int? wiederholenNachSekunden = null) : Exception(message) {
    public int Status { get; } = status;
    public int? WiederholenNachSekunden { get; } = wiederholenNachSekunden;

    public static ApiFehler Ungueltig(string text) => new(StatusCodes.Status400BadRequest, text);
    public static ApiFehler KeinZugang(string text) => new(StatusCodes.Status401Unauthorized, text);
    public static ApiFehler Unbekannt() => new(StatusCodes.Status404NotFound, "Meldung nicht gefunden.");
    public static ApiFehler Konflikt(string text) => new(StatusCodes.Status409Conflict, text);
    public static ApiFehler ZuGross(string text) => new(StatusCodes.Status413PayloadTooLarge, text);
    public static ApiFehler ZuViele(string text, int sekunden) => new(StatusCodes.Status429TooManyRequests, text, sekunden);
}
