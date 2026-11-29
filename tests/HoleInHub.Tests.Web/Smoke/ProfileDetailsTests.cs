using System.ComponentModel.DataAnnotations;
using HoleInHub.Web.Accounts;
using HoleInHub.Web.ViewModels;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed class ProfileDetailsTests
{
    [Fact]
    public void IdentityMappingPreservesSavedProfileDetails()
    {
        var user = new AccountUser { Birthdate = new DateOnly(1996, 2, 29), Address = "123 Main Street" };
        var restored = AccountUser.From(user.ToDetails())!;
        Assert.Equal(user.Birthdate, restored.Birthdate);
        Assert.Equal(user.Address, restored.Address);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(-25, "123 Main Street", true)]
    [InlineData(0, "123 Main Street", true)]
    [InlineData(121, "123 Main Street", false)]
    [InlineData(-25, "AB", false)]
    [InlineData(-25, "A\0B", false)]
    public void ProfilePostValidationRejectsInvalidBirthdateAndAddress(int? age, string? address, bool expected)
    {
        var model = new AccountProfileModel { FirstName = "Test", LastName = "Player", Phone = "639171234567", Birthdate = age is null ? null : AccountProfileModel.Today.AddDays(age.Value), Address = address };
        Assert.Equal(expected, Validator.TryValidateObject(model, new ValidationContext(model), [], true));
    }
}
