namespace SendHelp.Server.Tests;

public sealed class ServicezeitenTests {
    private static readonly Servicezeiten Zeiten = new() {
        Tage = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
    };

    [Theory]
    [InlineData("2027-01-11T06:59:00Z", false, "2027-01-11T07:00:00Z")] // Montag kurz vor acht
    [InlineData("2027-01-11T07:00:00Z", true, null)]
    [InlineData("2027-01-11T16:00:00Z", false, "2027-01-12T07:00:00Z")] // Feierabend um 17 Uhr
    [InlineData("2027-01-15T18:00:00Z", false, "2027-01-18T07:00:00Z")] // Freitagabend
    [InlineData("2027-03-27T12:00:00Z", false, "2027-03-29T06:00:00Z")] // Danach gilt Sommerzeit
    public void BesetztUndNaechsterBeginn(string jetzt, bool besetzt, string? wieder) {
        var info = Zeiten.Auskunft(DateTimeOffset.Parse(jetzt, null).UtcDateTime);
        Assert.Equal(besetzt, info.Besetzt);
        Assert.Equal(wieder is null ? null : DateTimeOffset.Parse(wieder, null).UtcDateTime, info.WiederBesetztUm);
    }

    [Fact]
    public void OhneTageIstNieBesetzt() {
        var info = new Servicezeiten().Auskunft(new DateTime(2027, 1, 11, 9, 0, 0, DateTimeKind.Utc));
        Assert.Equal((false, null), (info.Besetzt, info.WiederBesetztUm));
    }
}
