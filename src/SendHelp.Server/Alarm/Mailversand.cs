using System.Net.Mail;

namespace SendHelp.Server.Alarm;

public interface IMailversand {
    bool Eingerichtet { get; }
    Task Senden(string betreff, string text, CancellationToken abbruch);
}

/// <summary>Übergibt an den Mailserver auf demselben Rechner, daher ohne Anmeldung und Verschlüsselung.</summary>
public sealed class Mailversand(Maileinstellungen einstellungen) : IMailversand {
    public bool Eingerichtet => einstellungen.Eingerichtet;

    public async Task Senden(string betreff, string text, CancellationToken abbruch) {
        using var smtp = new SmtpClient(einstellungen.Server, einstellungen.Port);
        using var mail = new MailMessage(einstellungen.Von.Length > 0 ? einstellungen.Von : einstellungen.An, einstellungen.An, betreff, text);
        using var frist = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
        frist.CancelAfter(TimeSpan.FromSeconds(30));
        await smtp.SendMailAsync(mail, frist.Token);
    }
}
