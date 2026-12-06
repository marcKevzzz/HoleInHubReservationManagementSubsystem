using HoleInHub.Data.Configuration;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HoleInHub.Data.Extensions;


public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddHoleInHubData(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<MongoDbOptions>(
            configuration.GetSection(MongoDbOptions.SectionName));
        services.Configure<HoleInHub.Data.Reservations.CustomerBookingLimits>(
            configuration.GetSection("CustomerBookingLimits"));

        services.AddSingleton<HoleInHub.Data.Integrations.IntegrationStore>();
        services.AddSingleton<IMongoDbContext, MongoDbContext>();
        services.AddScoped<HoleInHub.Data.Activity.WorkspaceChangePersistence>();
        services.AddScoped<HoleInHub.Data.Accounts.AccountPersistence>();
        services.AddScoped<HoleInHub.Data.Accounts.OrderingCodeRedemptions>();
        services.AddScoped<HoleInHub.Data.Activity.ActivityPersistence>();
        services.AddScoped<HoleInHub.Data.Customers.CustomerProfilePersistence>();
        services.AddScoped<HoleInHub.Data.Accounts.StaffPinPersistence>();
        services.AddScoped<HoleInHub.Data.Services.ServiceCatalogPersistence>();
        services.AddScoped<HoleInHub.Data.Settings.SystemSettingsPersistence>();
        services.AddScoped<HoleInHub.Data.Reservations.ReservationPersistence>();
        services.AddScoped<HoleInHub.Data.Reservations.EmailVerificationPersistence>();
        services.AddScoped<HoleInHub.Data.Reservations.OutboxPersistence>();
        services.AddScoped<HoleInHub.Data.Website.WebsiteContentPersistence>();

        return services;
    }

    public static IServiceCollection AddHoleInHubMigrations(this IServiceCollection services)
    {
        services.AddSingleton<MongoMigrationLeaseManager>();
        foreach (var migration in MongoMigrationRegistry.Definitions)
        {
            services.AddSingleton(migration);
        }
        services.AddSingleton<MongoMigrationRunner>();
        return services;
    }
}
