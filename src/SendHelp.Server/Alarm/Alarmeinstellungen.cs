using System.Text.RegularExpressions;

namespace SendHelp.Server.Alarm;

/// <summary>Das SIP-Konto und die einzige Nummer, die der Dienst je anruft.</summary>
public sealed partial class Anrufeinstellungen {
    public string SipServer { get; set; } = "";
    public string Benutzer { get; set; } = "";
    public string Kennwort { get; set; } = "";
    public string Nummer { get; set; } = "";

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
        : !Ziffern().IsMatch(Nummer) ? "Anruf__Nummer darf nur Ziffern und ein Plus am Anfang enthalten."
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
    public string An { get; set; } = "";
    public string Von { get; set; } = "";
    public string Server { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 25;
    public bool Eingerichtet => An.Length > 0;
}
