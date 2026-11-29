using HoleInHub.Data.Settings;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Xunit;

namespace HoleInHub.Tests.Unit.Settings;

public sealed class SystemSettingsMappingTests
{
    [Theory]
    [InlineData("StreetAddress")]
    [InlineData("CompanyAddress")]
    public void VenueAddressSurvivesSettingsDeserializationAndSerialization(string sourceField)
    {
        var document = new BsonDocument { { "_id", "venue" }, { sourceField, "50 Holy Spirit Drive" } };
        var settings = BsonSerializer.Deserialize<SystemSettingsRecord>(document);
        Assert.Equal(document[sourceField], settings.ToBsonDocument()["StreetAddress"]);
    }
}
