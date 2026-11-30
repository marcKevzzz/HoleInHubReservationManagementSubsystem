using System.Net;
using FluentAssertions;
using HoleInHub.Business.Settings;
using HoleInHub.Data.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed class HomePageSmokeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public HomePageSmokeTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing")
            .ConfigureServices(services => services.AddSingleton<IMongoDbContext>(new ServiceUnavailableTests.OfflineContext())));
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task PublicPolicyPanelsFormatPublishedTextAndEncodeHtml()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.Configure<MvcOptions>(options => options.Filters.Add(new PublishedPolicyFixture()))));
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/policies");
        html.Should().Contain("Privacy &lt;example&gt;").And.Contain("<strong>Updated terms</strong>")
            .And.Contain("<h3>Updated venue rules</h3>").And.Contain("<em>Arrive early.</em>")
            .And.Contain("&lt;script&gt;policyAlert()&lt;/script&gt;");
        html.Should().NotContain("Private draft wording").And.NotContain("<script>policyAlert()</script>");
    }

    private sealed class PublishedPolicyFixture : ResultFilterAttribute
    {
        public override void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is ViewResult view)
            {
                view.ViewData.Model = new SettingsEdit
                {
                    PrivacyPolicy = "Private draft wording",
                    Publications = new()
                    {
                        [nameof(SettingsEdit.PrivacyPolicy)] = new("Privacy <example>", null),
                        [nameof(SettingsEdit.BookingPolicy)] = new("**Updated terms** <script>policyAlert()</script>", null),
                        [nameof(SettingsEdit.VenueRules)] = new("## Updated venue rules\r\n\r\n*Arrive early.*", null)
                    }
                };
            }
        }
    }
    [Fact]
    public async Task GetHomePage_ReturnsOkAndContainsBrandName()
    {
        // Act
        var response = await _client.GetAsync("/");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().ContainEquivalentOf("Hole In Hub");
        content.Should().ContainAll("/venue/social/facebook", "/venue/social/instagram", "/venue/social/tiktok", "/venue/social/grab");
    }


    [Fact]
    public async Task LegacyPrivacyRoute_DisplaysPolicyWhenSettingsAreUnavailable()
    {
        // Act
        var response = await _client.GetAsync("/Home/Privacy");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        response.RequestMessage!.RequestUri!.AbsolutePath.Should().Be("/policies");
        content.Should().Contain("id=\"privacy-title\"").And.Contain("Privacy Policy").And.NotContain("private connection details");
    }
}
