namespace SendHelp.Server;

/// <summary>Wann die Alarmierung zuletzt ihre Runde gedreht hat. Bleibt sie hängen, ruft nachts niemand an, und das soll eine Überwachung von außen merken.</summary>
public sealed class Lebenszeichen(TimeProvider uhr) {
    private static readonly TimeSpan Hoechstens = TimeSpan.FromMinutes(5);
    private long _alarm;

    public void Alarmrunde() => Interlocked.Exchange(ref _alarm, uhr.GetUtcNow().ToUnixTimeMilliseconds());

    /// <summary>Wahr auch, solange sie noch nie lief: Verwaltungsbefehle und Tests starten sie nicht.</summary>
    public bool AlarmLaeuft => Interlocked.Read(ref _alarm) is var zuletzt && (zuletzt == 0 || uhr.GetUtcNow().ToUnixTimeMilliseconds() - zuletzt < Hoechstens.TotalMilliseconds);
}
