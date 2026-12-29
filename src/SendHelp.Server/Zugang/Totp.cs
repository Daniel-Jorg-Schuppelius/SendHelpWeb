using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SendHelp.Server;

/// <summary>Einmalcodes nach RFC 6238 (SHA-1, 30 Sekunden, 6 Stellen), wie sie jede Authenticator-App erzeugt.</summary>
public static class Totp {
    private const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NeuesGeheimnis() => RandomNumberGenerator.GetBytes(20);

    public static string AlsText(byte[] geheimnis) {
        var text = new StringBuilder();
        for (var bit = 0; bit < geheimnis.Length * 8; bit += 5) {
            var wert = 0;
            for (var i = bit; i < bit + 5; i++) {
                wert = wert << 1 | (i < geheimnis.Length * 8 ? geheimnis[i / 8] >> 7 - i % 8 & 1 : 0);
            }
            text.Append(Base32[wert]);
        }
        return text.ToString();
    }

    public static long Schritt(DateTimeOffset zeit) => zeit.ToUnixTimeSeconds() / 30;

    public static string Code(byte[] geheimnis, long schritt) {
        var zaehler = BitConverter.GetBytes(schritt);
        if (BitConverter.IsLittleEndian) {
            Array.Reverse(zaehler);
        }
#pragma warning disable CA5350 // RFC 6238 schreibt SHA-1 vor, und manche Apps können nichts anderes.
        var hash = HMACSHA1.HashData(geheimnis, zaehler);
#pragma warning restore CA5350
        var ab = hash[^1] & 0x0F;
        var zahl = (hash[ab] & 0x7F) << 24 | hash[ab + 1] << 16 | hash[ab + 2] << 8 | hash[ab + 3];
        return (zahl % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>Lässt eine halbe Minute Uhrabweichung zu. Ein schon benutzter Code gilt nicht noch einmal.</summary>
    /// <returns>Der Zeitschritt des Codes oder null.</returns>
    public static long? Pruefen(byte[] geheimnis, string code, DateTimeOffset jetzt, long zuletztBenutzt) {
        var eingabe = Encoding.UTF8.GetBytes(string.Concat(code.Where(z => !char.IsWhiteSpace(z))));
        long? treffer = null;
        for (var schritt = Schritt(jetzt) - 1; schritt <= Schritt(jetzt) + 1; schritt++) {
            if (CryptographicOperations.FixedTimeEquals(eingabe, Encoding.UTF8.GetBytes(Code(geheimnis, schritt))) && schritt > zuletztBenutzt) {
                treffer = schritt;
            }
        }
        return treffer;
    }
}
