using HoleInHub.Business.Services;
using HoleInHub.Business.Settings;
using HoleInHubReservationManagementSubsystem.Controllers;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed class SettingsPresentationTests
{
    [Fact]
    public void EmptyPoliciesReceiveDraftsWithoutPublishingOrReplacingSavedText()
    {
        var settings = new SettingsEdit { BookingPolicy = "Venue-approved wording" };
        var form = SettingsForm.From(settings);
        Assert.Equal(settings.BookingPolicy, form.BookingPolicy);
        Assert.Contains("Information We Collect", form.PrivacyPolicy);
        Assert.Contains("Opening hours", form.VenueRules);
        Assert.Empty(form.Publications);
        Assert.Equal("", settings.PrivacyPolicy);
    }

    [Fact]
    public void InvalidCoverageIdentifiesTheFieldsToCorrect()
    {
        var form = new SettingsForm { OnlineEnabled = true, DurationsApproved = true, ReviewStartMinutes = 720, ReviewEndMinutes = 720 };
        var fields = form.Validate(new(form)).SelectMany(error => error.MemberNames).ToArray();
        Assert.Equal(new[] { "ReviewEndMinutes", "ReviewDays", "StaffEmails" }, fields);
        form.ReviewEndMinutes = 1440;
        form.OnlineEnabled = false;
        Assert.Empty(form.Validate(new(form)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task HealthReportsReadinessWithoutExposingInternalErrors(bool ready, bool throws)
    {
        var result = Assert.IsType<JsonResult>(await new SettingsController(null!).Health(new HealthStub(ready, throws), default));
        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.Contains($"\"ready\":{ready.ToString().ToLowerInvariant()}", json);
        Assert.DoesNotContain("private connection", json);
    }

    private sealed class HealthStub(bool ready, bool throws) : IHealthService
    {
        public Task<bool> CheckDatabaseLivenessAsync(CancellationToken ct = default) => Task.FromResult(ready);
        public Task<(bool IsReady, string StatusDescription)> CheckDatabaseReadinessAsync(CancellationToken ct = default) =>
            throws ? throw new InvalidOperationException("private connection") : Task.FromResult((ready, "private connection"));
    }
}
