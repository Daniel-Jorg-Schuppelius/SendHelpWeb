using System.Security.Cryptography;
using System.Text;

namespace SendHelp.Server;

/// <summary>
/// Erzeugt Zugangsschlüssel und Kundencodes. Gespeichert wird nur der Hashwert. Ein einfaches SHA-256
/// genügt, weil beide zufällig und zu lang zum Durchprobieren sind.
/// </summary>
public static class Schluessel {
    // Ohne I, O, 0 und 1: Kundencodes werden vorgelesen und abgetippt.
    private const string CodeZeichen = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Neu() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string NeuerKundencode() =>
        string.Join('-', RandomNumberGenerator.GetString(CodeZeichen, 20).Chunk(4).Select(teil => new string(teil)));

    public static string NeueAbgleichnummer() => RandomNumberGenerator.GetString("0123456789", 4);

    public static string Hash(string schluessel) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schluessel)));

    /// <summary>Groß- und Kleinschreibung, Leerzeichen und Striche zählen beim Kundencode nicht.</summary>
    public static string HashKundencode(string code) =>
        Hash(string.Concat(code.Where(char.IsLetterOrDigit)).ToUpperInvariant());
}
