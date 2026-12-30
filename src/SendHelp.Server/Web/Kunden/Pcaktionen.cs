using System.Security.Claims;

namespace SendHelp.Server.Web;

/// <summary>
/// Sperren und Umhängen eines ganzen PCs. Neuere PCs haben einen eigenen Zugang, an dem ihre Benutzer hängen; ältere
/// bestehen nur aus ihren Benutzern. Für den Betreuer ist beides derselbe Knopf.
/// </summary>
public sealed class Pcaktionen(Kunden kunden, Geraete geraete, Arbeitsplaetze arbeitsplaetze, Inventar inventar, Geraetetausch tausch, Aenderungen aenderungen, TimeProvider uhr) {
    /// <summary>
    /// Nimmt einen PC aus dem Einsatz, ohne etwas zu löschen: Er fehlt in Listen und Suche und kann nichts melden.
    /// Aktivieren holt ihn mit allen Benutzern zurück.
    /// </summary>
    public void Stilllegen(ClaimsPrincipal wer, Pc pc, bool stilllegen) {
        DateTime? seit = stilllegen ? uhr.GetUtcNow().UtcDateTime : null;
        foreach (var geraet in pc.Benutzer.Select(b => b.GeraetId).OfType<long>().Distinct()) {
            geraete.Stilllegen(pc.KundeId, geraet, seit);
        }
        foreach (var b in pc.Benutzer) {
            arbeitsplaetze.Stilllegen(b.Id, seit);
        }
        aenderungen.Von(wer, stilllegen ? "PC stillgelegt" : "PC wieder aktiviert", $"{pc.Rechner} ({pc.Kunde})");
    }

    /// <summary>Der PC wurde durch einen anderen desselben Kunden abgelöst, siehe <see cref="Geraetetausch"/>.</summary>
    /// <returns>Falsch, wenn es den Nachfolger nicht gibt oder er einem anderen Kunden gehört.</returns>
    public bool Ersetzen(ClaimsPrincipal wer, Pc alt, Pc neu) {
        if (alt.KundeId != neu.KundeId || tausch.Ersetzen(alt.KundeId, alt.Rechner, neu.Rechner) is not { } meldungen) {
            return false;
        }
        aenderungen.Von(wer, "PC ersetzt", $"{alt.Rechner} durch {neu.Rechner} ({alt.Kunde}), {(meldungen == 1 ? "1 Meldung" : $"{meldungen} Meldungen")} übernommen");
        return true;
    }

    public void Sperren(ClaimsPrincipal wer, Pc pc, bool sperren) {
        foreach (var geraet in pc.Benutzer.Select(b => b.GeraetId).OfType<long>().Distinct()) {
            geraete.Sperren(pc.KundeId, geraet, sperren);
        }
        // Beim Freigeben auch die einzeln Gesperrten: Sonst bliebe der PC nach "Freigeben" für manche zu.
        foreach (var b in pc.Benutzer.Where(b => b.GeraetId is null || !sperren)) {
            arbeitsplaetze.Sperren(b.Id, sperren);
        }
        aenderungen.Von(wer, sperren ? "PC gesperrt" : "PC freigegeben", $"{pc.Rechner} ({pc.Kunde})");
    }

    /// <returns>Falsch, wenn es den Kunden nicht gibt oder der PC schon dort ist.</returns>
    public bool Umhaengen(ClaimsPrincipal wer, Pc pc, long ziel) {
        if (ziel == pc.KundeId || kunden.Lesen(ziel) is not { } neu) {
            return false;
        }
        foreach (var geraet in pc.Benutzer.Select(b => b.GeraetId).OfType<long>().Distinct()) {
            geraete.Umhaengen(geraet, ziel);
        }
        foreach (var b in pc.Benutzer.Where(b => b.GeraetId is null)) {
            arbeitsplaetze.Umhaengen(b.Id, ziel);
        }
        inventar.Umziehen(pc.KundeId, pc.Rechner, ziel);
        aenderungen.Von(wer, "PC umgehängt", $"{pc.Rechner}: von {pc.Kunde} zu {neu.Name}");
        return true;
    }
}
