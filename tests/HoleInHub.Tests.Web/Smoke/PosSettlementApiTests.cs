using System.Net;
using System.Net.Http.Json;
using HoleInHub.Business.Services;
using HoleInHub.Data.Context;
using HoleInHub.Data.Reservations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class PosSettlementApiTests
{
    [Fact]
    public async Task OnlySettlementKeyCanRecordFullPaymentAndVisitStaysCheckedIn()
    {
        var database = "test_pos_settlement_" + Guid.NewGuid().ToString("N");
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                    ["MongoDb:DatabaseName"] = database,
                    ["ReservationPolicy:RequirePosSettlement"] = "true"
                })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            var now = DateTime.UtcNow;
            var booking = new ReservationRecord { ReservationId = "RES-POS-API", Status = "Checked-In", CreatedUtc = now.AddHours(-1) };
            await records.InsertOneAsync(booking);
            using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
            var endpoint = "/api/v1/reservations/" + booking.Reference + "/final-settlement";
            var evidence = new { billReference = "bill-1", eventId = "event-1", verifiedAt = now, status = "fully_settled" };

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("Ordering", 30, [IntegrationAccess.AuthenticateOrdering], default));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("POS", 30, [IntegrationAccess.WriteSettlements], default));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint, evidence with { status = "partial" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);

            var stored = await records.Find(x => x.Id == booking.Id).SingleAsync();
            Assert.Equal("Checked-In", stored.Status);
            Assert.Null(stored.CheckedOutUtc);
            Assert.Equal("event-1", stored.FinalSettlement?.EventId);
            Assert.Equal(1, stored.Revision);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
}
