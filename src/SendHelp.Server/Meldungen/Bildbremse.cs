namespace SendHelp.Server;

/// <summary>
/// Hält Bilder in Grenzen, bevor sie übertragen sind: Jedes belegt bis zu 10 MB im Speicher, entpackt ein Vielfaches.
/// Ein einzelner PC mit gültigem Schlüssel könnte den Dienst sonst mit gleichzeitigen Sendungen aus dem Speicher drängen.
/// </summary>
public sealed class Bildbremse : IDisposable {
    public const int Gleichzeitig = 3;
    public const int JeArbeitsplatz = 20;
    public static readonly TimeSpan Fenster = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _plaetze = new(Gleichzeitig, Gleichzeitig);
    private readonly Dictionary<long, (int Anzahl, long Bis)> _gezaehlt = [];
    private readonly Lock _schloss = new();

    /// <summary>Gibt den Platz beim Freigeben zurück. Wirft, statt zu warten: Wartende hielten ihre Verbindung offen.</summary>
    public IDisposable Belegen(long arbeitsplatz) {
        var jetzt = Environment.TickCount64;
        lock (_schloss) {
            if (_gezaehlt.Count > 1000) {
                foreach (var alt in _gezaehlt.Where(g => g.Value.Bis <= jetzt).Select(g => g.Key).ToList()) {
                    _gezaehlt.Remove(alt);
                }
            }
            var stand = _gezaehlt.TryGetValue(arbeitsplatz, out var s) && s.Bis > jetzt ? s : (Anzahl: 0, Bis: jetzt + (long)Fenster.TotalMilliseconds);
            if (stand.Anzahl >= JeArbeitsplatz) {
                throw ApiFehler.ZuViele("Zu viele Bilder in kurzer Zeit.", (int)Fenster.TotalSeconds);
            }
            _gezaehlt[arbeitsplatz] = (stand.Anzahl + 1, stand.Bis);
        }
        if (!_plaetze.Wait(0)) {
            throw ApiFehler.ZuViele("Gerade kommen zu viele Bilder an. Bitte gleich noch einmal.", 10);
        }
        return new Platz(_plaetze);
    }

    public void Dispose() => _plaetze.Dispose();

    private sealed class Platz(SemaphoreSlim plaetze) : IDisposable {
        private int _frei;
        public void Dispose() {
            if (Interlocked.Exchange(ref _frei, 1) == 0) {
                plaetze.Release();
            }
        }
    }
}
