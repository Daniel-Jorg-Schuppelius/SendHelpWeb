using System.Text.Json;
using SendHelp.Server.Alarm;

namespace SendHelp.Server;

/// <summary>
/// Hält Anruf, E-Mail, Löschfristen, Grenzwerte und die eigene Adresse in der Datenbank. Änderungen gelten sofort.
/// Solange auf der Webseite nichts gespeichert wurde, gilt die Einstellungsdatei. Welche Programme der Dienst
/// startet (Piper und seine Stimme), bestimmt allein die Datei: Sonst könnte jeder mit Zugang zur Webseite
/// ein beliebiges Programm ausführen lassen.
/// </summary>
public sealed class Betriebseinstellungen(
    Ablage ablage, Anrufeinstellungen anruf, Maileinstellungen mail, Loeschfristen fristen, Grenzwerte grenzen, IConfiguration konfiguration) {
    public const int AdresseZeichen = 200;
    public const int GrenzeHoechstens = 100_000;

    private sealed record Anrufwerte(string SipServer, string Benutzer, string Kennwort, string Nummer, DayOfWeek? Testtag, TimeOnly Testzeit);
    private sealed record Mailwerte(string An, string Von, string Server, int Port, string Benutzer, string Kennwort, bool Verschluesselt);

    public string Adresse => konfiguration["Adresse"] ?? "";

    /// <summary>Beim Start, bevor jemand die Einstellungen benutzt.</summary>
    public void Laden() {
        if (Gespeichert<Anrufwerte>("anruf") is { } a) {
            (anruf.SipServer, anruf.Benutzer, anruf.Kennwort, anruf.Nummer, anruf.Testtag, anruf.Testzeit) = (a.SipServer, a.Benutzer, a.Kennwort, a.Nummer, a.Testtag, a.Testzeit);
        }
        if (Gespeichert<Mailwerte>("mail") is { } m) {
            (mail.An, mail.Von, mail.Server, mail.Port, mail.Benutzer, mail.Kennwort, mail.Verschluesselt) = (m.An, m.Von, m.Server, m.Port, m.Benutzer, m.Kennwort, m.Verschluesselt);
        }
        if (Gespeichert<Loeschfristen>("loeschfristen") is { } f && f.Fehler() is null) {
            Uebernehmen(f, fristen);
        }
        if (Gespeichert<Grenzwerte>("grenzwerte") is { } g) {
            Uebernehmen(g, grenzen);
        }
        if (ablage.Lesen("adresse") is { } adresse) {
            konfiguration["Adresse"] = adresse;
        }
    }

    /// <param name="kennwort">Leer lässt das bisherige stehen.</param>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? AnrufSpeichern(string? sipServer, string? benutzer, string? kennwort, string? nummer, DayOfWeek? testtag, TimeOnly? testzeit) {
        var neu = new Anrufeinstellungen {
            SipServer = Knapp(sipServer), Benutzer = Knapp(benutzer), Nummer = Knapp(nummer),
            Kennwort = string.IsNullOrEmpty(kennwort) ? anruf.Kennwort : kennwort,
            Testtag = testtag is { } t && Enum.IsDefined(t) ? t : null, Testzeit = testzeit ?? anruf.Testzeit,
        };
        // Ganz leer schaltet den Anruf ab.
        var aus = neu.SipServer.Length == 0 && neu.Benutzer.Length == 0 && neu.Nummer.Length == 0;
        if (aus) {
            neu.Kennwort = "";
        } else if (neu.Fehler() is { } fehler) {
            return fehler.Replace("Anruf__SipServer", "Der SIP-Server", StringComparison.Ordinal).Replace("Anruf__Benutzer", "Der Benutzer", StringComparison.Ordinal)
                .Replace("Anruf__Kennwort", "Das Kennwort", StringComparison.Ordinal).Replace("Anruf__Nummer", "Die Nummer", StringComparison.Ordinal);
        }
        ablage.Setzen("anruf", JsonSerializer.Serialize(new Anrufwerte(neu.SipServer, neu.Benutzer, neu.Kennwort, neu.Nummer, neu.Testtag, neu.Testzeit)));
        Laden();
        return null;
    }

    /// <param name="kennwort">Leer lässt das bisherige stehen, solange ein Benutzer genannt ist.</param>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? MailSpeichern(string? an, string? von, string? server, int? port, string? benutzer, string? kennwort, bool verschluesselt) {
        var neu = new Maileinstellungen {
            An = Knapp(an), Von = Knapp(von), Server = Knapp(server) is { Length: > 0 } s ? s : "127.0.0.1", Port = port ?? 25,
            Benutzer = Knapp(benutzer), Verschluesselt = verschluesselt,
        };
        neu.Kennwort = neu.Benutzer.Length == 0 ? "" : string.IsNullOrEmpty(kennwort) ? mail.Kennwort : kennwort;
        if (neu.Fehler() is { } fehler) {
            return fehler;
        }
        ablage.Setzen("mail", JsonSerializer.Serialize(new Mailwerte(neu.An, neu.Von, neu.Server, neu.Port, neu.Benutzer, neu.Kennwort, neu.Verschluesselt)));
        Laden();
        return null;
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? FristenSpeichern(Loeschfristen neu) {
        if (neu.Fehler() is { } fehler) {
            return fehler;
        }
        if (neu.Diagnose > neu.DiagnoseHoechstens) {
            return "Die Frist der Diagnose nach dem Erledigen kann nicht länger sein als ihr Höchstalter.";
        }
        ablage.Setzen("loeschfristen", JsonSerializer.Serialize(neu));
        Laden();
        return null;
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? GrenzenSpeichern(Grenzwerte neu) {
        int[] alle = [neu.ArbeitsplaetzeJeKunde, neu.AlarmeJeArbeitsplatz, neu.AntwortenJeArbeitsplatz, neu.AlarmeJeKunde, neu.RegistrierungenJeMinute];
        if (alle.Any(wert => wert is < 1 or > GrenzeHoechstens)) {
            return $"Jede Grenze muss zwischen 1 und {GrenzeHoechstens} liegen.";
        }
        ablage.Setzen("grenzwerte", JsonSerializer.Serialize(neu));
        Laden();
        return null;
    }

    /// <summary>Unter dieser Adresse erreichen Betreuer die Webseite. Sie steht in Alarmmails und in den Verweisen für angebundene Programme.</summary>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? AdresseSpeichern(string? adresse) {
        adresse = Knapp(adresse);
        if (adresse.Length > AdresseZeichen || adresse.Length > 0 &&
            !(Uri.TryCreate(adresse, UriKind.Absolute, out var ziel) && ziel.Scheme is "https" or "http" && ziel.Query.Length == 0 && ziel.Fragment.Length == 0)) {
            return "Die Adresse muss mit https:// beginnen, etwa https://hilfe.example.org.";
        }
        ablage.Setzen("adresse", adresse);
        Laden();
        return null;
    }

    private T? Gespeichert<T>(string name) where T : class => ablage.Lesen(name) is { } text ? JsonSerializer.Deserialize<T>(text) : null;

    private static string Knapp(string? text) => text?.Trim() ?? "";

    private static void Uebernehmen<T>(T von, T nach) {
        foreach (var feld in typeof(T).GetProperties().Where(f => f.CanWrite)) {
            feld.SetValue(nach, feld.GetValue(von));
        }
    }
}
