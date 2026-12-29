using System.Net;
using System.Net.Sockets;

namespace SendHelp.Server.Web;

/// <summary>Zehn Fehlversuche je Adresse, dann eine Viertelstunde Pause. Eine gelungene Anmeldung setzt zurück.</summary>
public sealed class Anmeldebremse(TimeProvider uhr) {
    public const int Versuche = 10;
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);
    private readonly Dictionary<string, (int Anzahl, DateTimeOffset Bis)> _adressen = [];
    private readonly Lock _schloss = new();

    /// <summary>Zählt vor der Prüfung, damit gleichzeitige Versuche die Grenze nicht umgehen.</summary>
    public bool Versuchen(IPAddress? adresse) {
        var (wer, jetzt) = (Name(adresse), uhr.GetUtcNow());
        lock (_schloss) {
            if (_adressen.Count > 1000) {
                foreach (var alt in _adressen.Where(a => a.Value.Bis <= jetzt).Select(a => a.Key).ToList()) {
                    _adressen.Remove(alt);
                }
            }
            var stand = _adressen.TryGetValue(wer, out var s) && s.Bis > jetzt ? s : (Anzahl: 0, Bis: jetzt + Pause);
            if (stand.Anzahl >= Versuche) {
                return false;
            }
            _adressen[wer] = (stand.Anzahl + 1, stand.Bis);
            return true;
        }
    }

    public void Gelungen(IPAddress? adresse) {
        lock (_schloss) {
            _adressen.Remove(Name(adresse));
        }
    }

    // Bei IPv6 hat jeder Anschluss ein ganzes /64 und könnte sonst ständig die Adresse wechseln.
    private static string Name(IPAddress? adresse) => adresse switch {
        null => "",
        { IsIPv4MappedToIPv6: true } => adresse.MapToIPv4().ToString(),
        { AddressFamily: AddressFamily.InterNetworkV6 } => Convert.ToHexString(adresse.GetAddressBytes().AsSpan(0, 8)),
        _ => adresse.ToString(),
    };
}
