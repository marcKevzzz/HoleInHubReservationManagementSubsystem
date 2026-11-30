using HoleInHub.Business.Accounts;
using Xunit;

namespace HoleInHub.Tests.Unit.Accounts;

public sealed class ContactRulesTests
{
    private sealed class BirthdayClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 28, 16, 0, 0, TimeSpan.Zero);
    }

    [Theory]
    [InlineData(2008, 11, 29, true)]
    [InlineData(2008, 11, 30, false)]
    [InlineData(1905, 11, 29, false)]
    [InlineData(1905, 11, 30, true)]
    public void BookingContactEligibilityUsesTheBirthdayInManila(int year, int month, int day, bool eligible) =>
        Assert.Equal(eligible, ContactRules.BirthdateError(new(year, month, day), new BirthdayClock(), adultRequired: true) is null);

    [Theory]
    [InlineData("PH", "639171234567", true)]
    [InlineData("PH", "6391712345678", false)]
    [InlineData("KR", "821012345678", true)]
    [InlineData("KR", "8210123456789", false)]
    [InlineData("CN", "8613812345678", true)]
    [InlineData("CN", "86138123456789", false)]
    [InlineData("US", "14155552671", true)]
    [InlineData("US", "141555526711", false)]
    [InlineData("JP", "819012345678", true)]
    [InlineData("JP", "8190123456789", false)]
    [InlineData("CN", "14155552671", false)]
    [InlineData("missing", "14155552671", false)]
    public void ProfileCountryLimitsRejectExtraDigitsAndMismatchedPrefixes(string country, string value, bool valid) =>
        Assert.Equal(valid, ContactRules.IsCountryPhone(country, value));

    [Theory]
    [InlineData("María-José", true)]
    [InlineData("O’Connor", true)]
    [InlineData("王小明", true)]
    [InlineData("Anne Marie", true)]
    [InlineData("Dela Cruz, Jr.", true)]
    [InlineData("김민준", true)]
    [InlineData("Player2", false)]
    [InlineData("Guest٣", false)]
    [InlineData("", false)]
    public void NamesAllowRealNameCharactersButNeverNumbers(string value, bool valid) => Assert.Equal(valid, ContactRules.IsName(value));

    [Theory]
    [InlineData("09123456789", true)]
    [InlineData("639123456789", true)]
    [InlineData("+639123456789", true)]
    [InlineData("01012345678", true)]
    [InlineData("0212345678", true)]
    [InlineData("+821012345678", true)]
    [InlineData("821012345678", true)]
    [InlineData("+8221234567", true)]
    [InlineData("+82212345678", true)]
    [InlineData("+63281234567", true)]
    [InlineData("0912345678", false)]
    [InlineData("091234567890", false)]
    [InlineData("63912345678", false)]
    [InlineData("+6391234567890", false)]
    [InlineData("+6309123456789", false)]
    [InlineData("0101234567", false)]
    [InlineData("010123456789", false)]
    [InlineData("+82101234567", false)]
    [InlineData("8210123456789", false)]
    [InlineData("+8201012345678", false)]
    [InlineData("02123456", false)]
    [InlineData("02123456789", false)]
    [InlineData("+14155552671", true)]
    [InlineData("+63+9123456789", false)]
    [InlineData("+", false)]
    [InlineData("0912 345 6789", false)]
    [InlineData("123456", false)]
    [InlineData("1234567890123456", false)]
    [InlineData("１２３４５６７８９", false)]
    public void PhonesAcceptLocalAndInternationalAsciiNumbers(string value, bool valid) => Assert.Equal(valid, ContactRules.IsPhone(value));
}
