using HoleInHub.Data.Reservations;
using Xunit;

namespace HoleInHub.Tests.Unit.Reservations;

public sealed class AccountReservationPageTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-1, 20, 1, 1)]
    [InlineData(2, 20, 1, 1)]
    [InlineData(2, 21, 2, 2)]
    [InlineData(int.MaxValue, 41, 3, 3)]
    public void PageBoundsClampToAvailableResults(int requested, long count, int page, int pageCount) =>
        Assert.Equal((page, pageCount), AccountReservationPage.Bounds(requested, count));

    [Theory]
    [InlineData(null, "all")]
    [InlineData("invalid", "all")]
    [InlineData("upcoming", "upcoming")]
    [InlineData("past", "past")]
    [InlineData("pending", "pending")]
    public void FilterNormalizesUnsupportedValues(string? requested, string expected) =>
        Assert.Equal(expected, AccountReservationPage.NormalizeFilter(requested));
}
