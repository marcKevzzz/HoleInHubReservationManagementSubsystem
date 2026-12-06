using System.Globalization;
using HoleInHub.Business.Extensions;
using HoleInHub.Business.Services;
using HoleInHub.Web.Accounts;
using HoleInHub.Web.Integrations;
using Microsoft.AspNetCore.Localization;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsEnvironment("Testing"))
{
    builder.WebHost.UseStaticWebAssets();
}

// Register business and data services
builder.Services.AddHoleInHubBusiness(builder.Configuration);

// Add services to the container.
builder.Services.AddScoped<HoleInHub.Business.Services.IntegrationAccess>();
builder.Services.AddOptions<IntegrationRateLimitOptions>()
    .BindConfiguration(IntegrationRateLimitOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton<IntegrationKeyRateLimiter>();
builder.Services.AddRateLimiter(options =>
    options.AddPolicy<string, IntegrationConcurrencyPolicy>(IntegrationConcurrencyPolicy.Name));
builder.Services.AddHttpClient<PosCheckoutClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.MaxResponseContentBufferSize = 64 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddTransient<HoleInHub.Business.Reservations.IPosCheckoutClient>(services => services.GetRequiredService<PosCheckoutClient>());
builder.Services.AddTransient<HoleInHub.Business.Reservations.IPosDepositClient>(services => services.GetRequiredService<PosCheckoutClient>());
builder.Services.AddHostedService<PosCancellationWorker>();
builder.Services.AddControllersWithViews(options => { options.Filters.Add<HoleInHubReservationManagementSubsystem.Filters.ServiceUnavailableFilter>(); options.Filters.Add<HoleInHubReservationManagementSubsystem.Filters.CustomerLanguageFilter>(); });
builder.Services.AddLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var cultures = new[] { new CultureInfo("en"), new CultureInfo("ko") };
    options.DefaultRequestCulture = new RequestCulture("en");
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    options.RequestCultureProviders = [new CookieRequestCultureProvider(), new AcceptLanguageHeaderRequestCultureProvider()];
    options.ApplyCurrentCultureToResponseHeaders = true;
});
builder.Services.AddHealthChecks();
builder.Services.AddCustomerAccounts(builder.Configuration, builder.Environment);
builder.Services.AddOrderingSignIn(builder.Configuration);
if (builder.Environment.IsEnvironment("Testing") && builder.Configuration.GetValue<bool>("BrowserTests:ShortSessions"))
{
    builder.Services.PostConfigureAll<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(options =>
    {
        var signingIn = options.Events.OnSigningIn;
        options.Events.OnSigningIn = async context =>
        {
            await signingIn(context);
            if (context.Principal?.IsInRole("Admin") == true
                ? context.Scheme.Name == StaffPinAccess.Scheme
                : context.Scheme.Name == Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme)
            {
                context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(15);
                context.Properties.AllowRefresh = false;
            }
        };
    });
}
builder.Services.AddScoped<GuestReservationSession>();
builder.Services.AddSingleton<HoleInHub.Web.Live.WorkspaceUpdates>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<HoleInHub.Web.Accounts.CustomerShareCode>();
builder.Services.AddHostedService<HoleInHub.Web.Live.WorkspaceChangeWorker>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

if (app.Environment.IsDevelopment()
    && Uri.TryCreate(builder.Configuration["Development:StaffWorkspaceUrl"], UriKind.Absolute, out var staffWorkspace)
    && staffWorkspace.Scheme == Uri.UriSchemeHttps && staffWorkspace.IsLoopback)
{
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && request.Host.Host is ("localhost" or "127.0.0.1" or "[::1]")
            && request.Path.StartsWithSegments("/staff")
            && !context.RequestServices.GetRequiredService<StaffPinAccess>().IsLocalHttp(context)
            && (!request.IsHttps || !context.RequestServices.GetRequiredService<StaffPinAccess>().Enabled)
            && (!request.IsHttps || request.Host != new HostString(staffWorkspace.Host, staffWorkspace.Port))
            && await StaffPinAccess.ReadPasswordAdminAsync(context) is null)
        {
            context.Response.Redirect(new Uri(staffWorkspace, request.Path + request.QueryString).AbsoluteUri);
            return;
        }
        await next(context);
    });
}

app.UseWhen(context => !context.RequestServices.GetRequiredService<StaffPinAccess>().IsLocalHttp(context),
    branch => branch.UseHttpsRedirection());

// Correlation identifier middleware
app.Use(async (context, next) =>
{
    const string correlationHeader = "X-Correlation-ID";
    if (!context.Request.Headers.TryGetValue(correlationHeader, out var correlationId) || string.IsNullOrWhiteSpace(correlationId))
    {
        correlationId = Guid.NewGuid().ToString("N");
    }
    context.TraceIdentifier = correlationId!;
    context.Response.Headers[correlationHeader] = correlationId;
    await next();
});

app.UseRouting();
app.UseRequestLocalization();
// Keep staff formatting independent of UI language for date and time inputs.
app.Use(async (context, next) =>
{
    var controller = context.GetRouteValue("controller")?.ToString();
    if (controller is not ("Home" or "Account" or "AccountHub" or "Reservations" or "GuestReservations" or "Language"))
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en");
    }
    await next(context);
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    await next();
    if (HttpMethods.IsPost(context.Request.Method) && context.Response.StatusCode is >= 200 and < 400)
    {
        context.RequestServices.GetRequiredService<HoleInHub.Web.Live.WorkspaceUpdates>().Publish();
    }
});

// Liveness probe - returns 200 if process is listening
app.MapGet("/health/live", () => Results.Ok(new
{
    status = "Healthy",
    timestampUtc = DateTime.UtcNow
}));

// Readiness probe - checks MongoDB ping and the deployed migration registry
app.MapGet("/health/ready", async (IHealthService healthService, CancellationToken ct) =>
{
    var (isReady, description) = await healthService.CheckDatabaseReadinessAsync(ct);
    if (!isReady)
    {
        return Results.Json(new
        {
            status = "Unhealthy",
            description,
            timestampUtc = DateTime.UtcNow
        }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new
    {
        status = "Healthy",
        description,
        timestampUtc = DateTime.UtcNow
    });
});

app.MapStaticAssets();

app.MapControllerRoute("about", "about", new { controller = "Home", action = "About" });
app.MapControllerRoute("gallery", "gallery", new { controller = "Home", action = "Gallery" });
app.MapControllerRoute("contacts", "contacts", new { controller = "Home", action = "Contacts" });
app.MapControllerRoute("services", "services", new { controller = "Home", action = "Services" });
app.MapControllerRoute("availability", "availability", new { controller = "Reservations", action = "Availability" });
app.MapControllerRoute("reservation", "appointment", new { controller = "Reservations", action = "Create" });
app.MapControllerRoute("my-reservations", "my-reservations", new { controller = "Reservations", action = "Index" });
app.MapControllerRoute("staff", "staff", new { controller = "BookingReview", action = "Index" });
app.MapControllerRoute("staff-review-actions", "staff/review/{action}/{id?}", new { controller = "BookingReview" });

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

public partial class Program { }
