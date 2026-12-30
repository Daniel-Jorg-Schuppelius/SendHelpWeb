using SendHelp.Server.Vertrag;
using System.Text.RegularExpressions;

namespace SendHelp.Server.Alarm;

/// <summary>Das SIP-Konto und die Nummern, die der Dienst anruft. Andere wählt er nie.</summary>
public sealed partial class Anrufeinstellungen {
    public string SipServer { get; set; } = "";
    public string Benutzer { get; set; } = "";
    public string Kennwort { get; set; } = "";
    /// <summary>Eine Nummer oder mehrere, mit Komma getrennt. Nimmt die erste nicht ab, klingelt beim nächsten Versuch die nächste.</summary>
    public string Nummer { get; set; } = "";

    public IReadOnlyList<string> Nummern => Nummer.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <param name="versuch">Der wievielte Anruf zu denselben Meldungen, ab 0.</param>
    public string NummerBeim(int versuch) => Nummern is { Count: > 0 } alle ? alle[versuch % alle.Count] : "";

    /// <summary>Pfad von Piper. Leer spricht pico2wave, das auch einspringt, wenn Piper scheitert.</summary>
    public string Piper { get; set; } = "";

    /// <summary>Pfad der Stimme für Piper, eine Datei auf .onnx. Daneben liegt die gleichnamige auf .onnx.json.</summary>
    public string Stimme { get; set; } = "";

    /// <summary>Wöchentlicher Testanruf in Ortszeit des Betreuers. Leer schaltet ihn ab.</summary>
    public DayOfWeek? Testtag { get; set; }
    public TimeOnly Testzeit { get; set; } = new(9, 30);

    public bool Eingerichtet => SipServer.Length > 0 || Nummer.Length > 0;

    /// <summary>Die Werte landen in einer Konfigurationsdatei und in Befehlen an baresip. Trennzeichen könnten dort etwas anderes auslösen.</summary>
    public string? Fehler() =>
        !Server().IsMatch(SipServer) ? "Anruf__SipServer muss ein Rechnername oder eine IP-Adresse sein, mit Port wie sip.example.org:5060."
        : !Name().IsMatch(Benutzer) ? "Anruf__Benutzer fehlt oder enthält unerlaubte Zeichen."
        : !Geheim().IsMatch(Kennwort) ? "Anruf__Kennwort fehlt oder enthält Leerzeichen, Strichpunkt, Komma, Anführungszeichen, < oder >."
        : Nummern.Count == 0 || !Nummern.All(Ziffern().IsMatch) ? "Anruf__Nummer darf nur Ziffern und ein Plus am Anfang enthalten, mehrere Nummern mit Komma getrennt."
        : null;

    [GeneratedRegex(@"\A[A-Za-z0-9.-]+(:[0-9]{1,5})?\z")]
    private static partial Regex Server();
    [GeneratedRegex(@"\A[A-Za-z0-9._+-]+\z")]
    private static partial Regex Name();
    [GeneratedRegex(@"\A[!-~-[;,""<>]]+\z")]
    private static partial Regex Geheim();
    [GeneratedRegex(@"\A\+?[0-9]{2,20}\z")]
    private static partial Regex Ziffern();
}

public sealed class Maileinstellungen {
    /// <summary>Eine Adresse oder mehrere, mit Komma getrennt.</summary>
    public string An { get; set; } = "";
    public string Von { get; set; } = "";
    public string Server { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 25;

    /// <summary>Leer übergibt ohne Anmeldung, wie an den Mailserver auf demselben Rechner.</summary>
    public string Benutzer { get; set; } = "";
    public string Kennwort { get; set; } = "";

    /// <summary>STARTTLS, üblich auf Port 587.</summary>
    public bool Verschluesselt { get; set; }

    public bool Eingerichtet => An.Length > 0;

    private bool AufDiesemRechner => Server is "localhost" || (System.Net.IPAddress.TryParse(Server, out var adresse) && System.Net.IPAddress.IsLoopback(adresse));

    public IReadOnlyList<string> Empfaenger => An.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string? Fehler() =>
        !Empfaenger.All(Mailadresse.Gueltig) ? "Eine Adresse unter „An“ stimmt nicht."
        : Von.Length > 0 && !Mailadresse.Gueltig(Von) ? "Die Absenderadresse stimmt nicht."
        : An.Length > 0 && (Server.Length == 0 || Uri.CheckHostName(Server) == UriHostNameType.Unknown) ? "Der Mailserver muss ein Rechnername oder eine IP-Adresse sein."
        : Port is < 1 or > 65535 ? "Den Port gibt es nicht."
        : Benutzer.Length == 0 && Kennwort.Length > 0 ? "Zum Kennwort fehlt der Benutzer."
        : Benutzer.Length > 0 && !Verschluesselt && !AufDiesemRechner ? "Mit Anmeldung nur verschlüsselt: Sonst ginge das Kennwort lesbar durchs Netz."
        : null;
}
