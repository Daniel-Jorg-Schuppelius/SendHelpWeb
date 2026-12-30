using System.Security.Claims;

namespace SendHelp.Server.Web;

public static class Protokollhilfe {
    /// <summary>Hält im Protokoll der Verwaltung fest, was der angemeldete Betreuer gerade getan hat.</summary>
    public static void Von(this Aenderungen aenderungen, ClaimsPrincipal wer, string was, string? ziel = null) => aenderungen.Merken(wer.Identity?.Name, was, ziel);
}
