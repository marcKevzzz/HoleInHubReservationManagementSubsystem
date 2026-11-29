using HoleInHub.Business.Reservations;
using HoleInHub.Business.Settings;
using HoleInHub.Data.Settings;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Xunit;
namespace HoleInHub.Tests.Unit.Settings;

public sealed class OperationalSettingsTests
{
    [Fact]
    public void ExistingAddressKeepsItsPersistedField()
    {
        var legacy = new BsonDocument("StreetAddress", "Suite 8, Example Road");
        var record = BsonSerializer.Deserialize<SystemSettingsRecord>(legacy);
        Assert.Equal("Suite 8, Example Road", record.CompanyAddress);
        var saved = record.ToBsonDocument();
        Assert.False(saved.Contains("CompanyAddress"));
        Assert.Equal(record.CompanyAddress, saved["StreetAddress"].AsString);
    }

    [Theory]
    [InlineData("http://www.instagram.com/venue")]
    [InlineData("https://www.facebook.com/venue")]
    [InlineData("https://www.instagram.com/")]
    public void InstagramRequiresSecureProfileOnInstagram(string value)
    {
        var edit = Valid();
        edit.InstagramUrl = value;
        Assert.Throws<ArgumentException>(() => OperationalSettings.Validate(edit));
    }

    private static SettingsEdit Valid() => new() { OnlineEnabled = true, DurationsApproved = true, ReviewStartMinutes = 600, ReviewEndMinutes = 1440, ReviewDays = [1, 2, 3, 4, 5, 6, 0], StaffEmails = ["staff@example.test"] };
    [Fact]
    public void OpeningRequestsRequiresApprovedCoverageAndRecipients()
    {
        OperationalSettings.Validate(Valid());
        var edit = Valid(); edit.StaffEmails = []; Assert.Throws<ArgumentException>(() => OperationalSettings.Validate(edit));
        edit = Valid(); edit.DurationsApproved = false; Assert.Throws<ArgumentException>(() => OperationalSettings.Validate(edit));
        edit = Valid(); edit.ReviewDays = [1, 1]; Assert.Throws<ArgumentException>(() => OperationalSettings.Validate(edit));
        edit = Valid(); edit.ReviewEndMinutes = 600; Assert.Throws<ArgumentException>(() => OperationalSettings.Validate(edit));
    }
    [Fact]
    public void RuntimePolicyUsesSavedCoverageWithoutEnablingPayments()
    {
        var edit = Valid(); edit.OnlineEnabled = false;
        var policy = OperationalSettings.Apply(edit, new ReservationPolicy { Approved = true, DemoPaymentsEnabled = false });
        Assert.False(policy.Approved); Assert.False(policy.DemoPaymentsEnabled); Assert.Equal(TimeSpan.FromHours(10), policy.ReviewStart);
        Assert.Throws<ReservationValidationException>(() => policy.ValidateCoverage(DateTimeOffset.UtcNow));
    }
    [Fact]
    public void IncompleteDraftsCanBeSavedWithoutPublication()
    {
        var edit = Valid();
        edit.PrivacyPolicy = "Draft privacy policy";
        OperationalSettings.Validate(edit);
        Assert.Empty(edit.Publications);
    }
}
