using System.Net.Mail;

namespace SendHelp.Server.Alarm;

public interface IMailversand {
    bool Eingerichtet { get; }
    Task Senden(string betreff, string text, CancellationToken abbruch);
}

/// <summary>Übergibt an den Mailserver. Ohne Benutzer ist das der auf demselben Rechner, ohne Anmeldung und Verschlüsselung.</summary>
public sealed class Mailversand(Maileinstellungen einstellungen) : IMailversand {
    public bool Eingerichtet => einstellungen.Eingerichtet;

    public async Task Senden(string betreff, string text, CancellationToken abbruch) {
        if (einstellungen.Fehler() is { } falsch) {
            throw new InvalidOperationException(falsch); // Auch für Werte aus der Datei: lieber keine Mail als das Kennwort im Klartext.
        }
        using var smtp = new SmtpClient(einstellungen.Server, einstellungen.Port) { EnableSsl = einstellungen.Verschluesselt };
        if (einstellungen.Benutzer.Length > 0) {
            smtp.Credentials = new System.Net.NetworkCredential(einstellungen.Benutzer, einstellungen.Kennwort);
        }
        var an = einstellungen.Empfaenger;
        using var mail = new MailMessage(einstellungen.Von.Length > 0 ? einstellungen.Von : an[0], string.Join(',', an), betreff, text);
        using var frist = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
        frist.CancelAfter(TimeSpan.FromSeconds(30));
        await smtp.SendMailAsync(mail, frist.Token);
    }
}
