using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Infrastructure.Seeding;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Identity;
using Npgsql;

namespace Mimuk.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MIMUK_TEST_POSTGRES")))
            Skip = "Set MIMUK_TEST_POSTGRES to a dedicated PostgreSQL database.";
    }
}

public sealed partial class PostgresTests : IAsyncLifetime
{
    private readonly string schema = "test_" + Guid.NewGuid().ToString("N");
    private readonly NpgsqlConnection connection = new(Environment.GetEnvironmentVariable("MIMUK_TEST_POSTGRES"));
    private string testConnectionString = "";
    private WebApplication app = null!;

    public async Task InitializeAsync()
    {
        var settings = new NpgsqlConnectionStringBuilder(connection.ConnectionString) { SearchPath = schema + ",public", Pooling = false };
        testConnectionString = settings.ConnectionString;
        await connection.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync();
        app = BuildApp(Environments.Development, settings.ConnectionString);
    }

    private static WebApplication BuildApp(string environment, string settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Logging.ClearProviders();
        builder.Services.AddMarketplaceIdentity(builder.Environment, settings);
        builder.Services.AddScoped<DemoDataSeeder>();
        return builder.Build();
    }

    public async Task DisposeAsync()
    {
        await app.DisposeAsync();
        await using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
        await cleanup.ExecuteNonQueryAsync();
        await connection.DisposeAsync();
    }

    [PostgresFact]
    public async Task Migrations_are_repeatable_and_do_not_seed_accounts()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Empty(await db.Users.ToListAsync());
        await DemoDataSeeder.RejectDemoAccountsAsync(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LegacyBaseline.AdoptAsync(db));
    }

    [PostgresFact]
    public async Task Legacy_adoption_preserves_parent_child_links_and_rejects_drift()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        // Recreate the historical schema without EF history in this test's schema.
        await db.Database.MigrateAsync(LegacyBaseline.Id);
        await db.Database.ExecuteSqlRawAsync("""DROP TABLE "__EFMigrationsHistory" """);
        var parent = new CatalogCategory { Name = "Home", Slug = "home" };
        db.Categories.Add(new CatalogCategory { Name = "Art", Slug = "art", Parent = parent });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE catalog_categories RENAME COLUMN "Slug" TO wrong_name""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => LegacyBaseline.AdoptAsync(db));
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE catalog_categories RENAME COLUMN wrong_name TO "Slug" """);
        await LegacyBaseline.AdoptAsync(db);
        await db.Database.MigrateAsync();
        Assert.Equal(parent.Id, (await db.Categories.Include(x => x.Parent).SingleAsync(x => x.Slug == "art")).Parent!.Id);
    }

    [PostgresFact]
    public async Task Seeding_twice_preserves_edits_counts_and_credentials_and_blocks_production()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        await db.Database.OpenConnectionAsync();
        var seed = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
        await seed.SeedAsync();
        var listing = await db.Listings.FirstAsync();
        listing.Title = "Owner edit";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await seed.SeedAsync();
        Assert.Equal("Owner edit", (await db.Listings.SingleAsync(x => x.Id == listing.Id)).Title);
        Assert.Equal(121, await db.Users.CountAsync());
        Assert.Equal(62, await db.Categories.CountAsync());
        Assert.Equal(20, await db.Sellers.CountAsync());
        Assert.Equal(500, await db.Listings.CountAsync());
        Assert.Equal(200, await db.Orders.CountAsync());
        Assert.Equal(100, await db.Payments.CountAsync());
        Assert.Equal(70, await db.FinancialEvents.CountAsync(x => x.EventType == "SimulatedPaymentConfirmed"));
        Assert.Equal(24, await db.FinancialEvents.CountAsync(x => x.EventType == "SellerPayoutEligible"));
        Assert.Equal(94, await db.FinancialEvents.CountAsync());
        Assert.Equal(5, await db.CmsBanners.CountAsync());
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await users.FindByEmailAsync("admin@market.test");
        Assert.True(await users.IsInRoleAsync(admin!, "Administrator"));
        Assert.True(await users.CheckPasswordAsync(admin!, "admin"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DemoDataSeeder.RejectDemoAccountsAsync(db));
    }

    [PostgresFact]
    public async Task Production_password_rules_reject_demo_password_and_seeding_cannot_promote_an_existing_user()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        await using var prod = BuildApp(Environments.Production, db.Database.GetConnectionString()!);
        await using var productionScope = prod.Services.CreateAsyncScope();
        var users = productionScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = new ApplicationUser { Email = "admin@market.test", UserName = "admin@market.test" };
        var weak = await users.CreateAsync(account, "admin");
        Assert.Contains(weak.Errors, x => x.Code == "PasswordTooShort");
        Assert.Contains(weak.Errors, x => x.Code == "PasswordRequiresDigit");
        Assert.Equal(12, users.Options.Password.RequiredLength);
        Assert.True((await users.CreateAsync(account, "SecureTest123!")).Succeeded);
        var seed = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => seed.SeedAsync());
        Assert.Empty(await db.UserRoles.ToListAsync());
    }
}
