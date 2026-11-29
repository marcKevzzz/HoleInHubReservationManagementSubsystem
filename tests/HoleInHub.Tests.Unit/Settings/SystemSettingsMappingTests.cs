using HoleInHub.Data.Settings;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Xunit;

namespace HoleInHub.Tests.Unit.Settings;

public sealed class SystemSettingsMappingTests
{
    [Fact]
    public void VenueAddressSurvivesSettingsDeserializationAndSerialization()
    {
        var document = new BsonDocument { { "_id", "venue" }, { "StreetAddress", "50 Holy Spirit Drive" } };
        var settings = BsonSerializer.Deserialize<SystemSettingsRecord>(document);
        Assert.Equal(document["StreetAddress"], settings.ToBsonDocument()["StreetAddress"]);
    }
}
