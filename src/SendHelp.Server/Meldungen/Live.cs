namespace SendHelp.Server;

/// <summary>
/// Lässt offene Seiten auf Änderungen warten. Die Anfrage bleibt so lange liegen, bis sich etwas tut. Das geht,
/// anders als ein Dauerstrom, durch jeden Proxy: Er sieht nur eine Anfrage, die etwas länger dauert.
/// </summary>
public sealed class Live(Datenbank datenbank, IHostApplicationLifetime leben) {
    /// <summary>Bleibt unter den 60 Sekunden, nach denen die Proxys davor aufgeben.</summary>
    public static readonly TimeSpan Hoechstens = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan Takt = TimeSpan.FromMilliseconds(500);

    /// <summary>Ändert sich mit jeder Meldung, jedem Status und jedem Start und Halt einer Uhr.</summary>
    public string Marke() {
        using var db = datenbank.Oeffnen();
        return db.Wert<string>("SELECT stand || '.' || (SELECT COUNT(*) || '.' || COALESCE(MAX(seit), 0) FROM uhren WHERE seit IS NOT NULL) FROM zaehler")!;
    }

    /// <returns>Die neue Marke. Nach Ablauf der Zeit auch die alte.</returns>
    public async Task<string> Warten(string? bekannt, CancellationToken abbruch) {
        // Sonst hielte eine offene Seite das Beenden des Dienstes auf.
        using var ende = CancellationTokenSource.CreateLinkedTokenSource(abbruch, leben.ApplicationStopping);
        ende.CancelAfter(Hoechstens);
        var marke = Marke();
        try {
            while (marke == bekannt) {
                await Task.Delay(Takt, ende.Token);
                marke = Marke();
            }
        } catch (OperationCanceledException) {
        }
        return marke;
    }
}
