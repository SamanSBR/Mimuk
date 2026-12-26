using Mimuk.Web.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Infrastructure.Seeding;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Cms;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;
using Mimuk.Web.Modules.Media;
using Microsoft.AspNetCore.Localization;
using System.Globalization;

var builder = WebApplication.CreateBuilder(args);
if (args.Contains("--seed-demo-data", StringComparer.Ordinal))
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddRazorPages();
builder.Services.AddCascadingAuthenticationState();

var connectionString = builder.Configuration.GetConnectionString("Mimuk")
    ?? (builder.Environment.IsDevelopment()
        ? "Host=localhost;Database=mimuk;Username=mimuk;Password=local-dev-only"
        : throw new InvalidOperationException("Set ConnectionStrings__Mimuk outside Development."));
builder.Services.AddMarketplaceIdentity(builder.Environment, connectionString);
builder.Services.AddAuthorization();
builder.Services.AddScoped<IActorContext, BlazorActorContext>();
builder.Services.AddScoped<ListingService>();
builder.Services.AddScoped<MarketplaceService>();
builder.Services.AddScoped<CmsService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<SellerService>();
builder.Services.AddScoped<IPaymentProvider, SimulatedPaymentProvider>();
builder.Services.AddSingleton<IMediaStorage, LocalMediaStorage>();
builder.Services.AddSingleton<MediaProcessor>();
builder.Services.AddScoped<MediaService>();

var app = builder.Build();

var supportedCultures = new[] { new CultureInfo("en"), new CultureInfo("fa") };
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture("en"),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
});

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapGet("/media/{id:guid}/{variant}", async (Guid id, string variant, MimukDbContext db, IMediaStorage storage, HttpContext context) =>
{
    if (variant is not ("thumb" or "card" or "detail" or "large")) return Results.NotFound();
    var asset = await db.MediaAssets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
    if (asset is null || asset.Status != MediaStatus.Approved ||
        !await db.ListingMedia.AnyAsync(x => x.AssetId == id && x.Asset.Status == MediaStatus.Approved && x.ListingId != Guid.Empty && x.Asset.Listings.Any(y => y.ListingId == x.ListingId)))
        return Results.NotFound();
    if (!await db.Listings.AnyAsync(x => db.ListingMedia.Any(y => y.AssetId == id && y.ListingId == x.Id) && x.Status == Mimuk.Web.Modules.Marketplace.ListingStatus.Published && x.Seller!.Status == Mimuk.Web.Modules.Marketplace.SellerStatus.Approved)) return Results.NotFound();
    try { return Results.File(await storage.OpenReadAsync(asset.StorageKey, variant, context.RequestAborted), "image/webp", lastModified: asset.CreatedAtUtc, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + asset.Id.ToString("N") + "\"")); }
    catch (FileNotFoundException) { return Results.NotFound(); }
});
app.MapStaticAssets();
app.MapRazorPages();
app.MapGet("/culture/{culture}", (string culture, string? returnUrl, HttpContext httpContext) =>
{
    if (culture is not ("en" or "fa")) return Results.BadRequest();
    httpContext.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
        CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
        new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax });
    return Results.LocalRedirect(string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//") || returnUrl.Contains('\\') || returnUrl.Any(char.IsControl) ? "/" : returnUrl);
});
app.MapGet("/favicon.ico", () => Results.Redirect("/mimuk.svg"));
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

var seed = args.Contains("--seed-demo-data", StringComparer.Ordinal);
var adopt = args.Contains("--adopt-baseline", StringComparer.Ordinal);
if ((seed || adopt) && !app.Environment.IsDevelopment())
    throw new InvalidOperationException("Demo seeding and legacy adoption require Development.");
if (adopt && seed)
    throw new InvalidOperationException("Adopt the baseline separately before seeding.");

if (!app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await DemoDataSeeder.RejectDemoAccountsAsync(scope.ServiceProvider.GetRequiredService<MimukDbContext>());
}
else
{
    if (seed && !args.Contains("--confirm-demo-seed", StringComparer.Ordinal))
        throw new InvalidOperationException("Demo seeding is additive and idempotent. Repeat with --confirm-demo-seed to confirm writing demo records to the configured Development database.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
    if (adopt)
    {
        await LegacyBaseline.AdoptAsync(db);
        Console.WriteLine("Schema matched. Baseline recorded. Run dotnet ef database update for any subsequent migrations.");
        return;
    }
    if ((await db.Database.GetPendingMigrationsAsync()).Any())
        throw new InvalidOperationException("Migrations pending. See README for legacy adoption or run dotnet ef database update --project src/Mimuk.Web.");
    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var role in new[] { "Administrator", "Seller", "Buyer" })
        if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole<Guid>(role));

    if (seed)
    {
        var seeder = new DemoDataSeeder(
            db,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            roles);
        await seeder.SeedAsync();
        Console.WriteLine("Mimuk demo data generated. Existing records were preserved.");
        return;
    }

    var email = app.Configuration["MIMUK_ADMIN_EMAIL"];
    var password = app.Configuration["MIMUK_ADMIN_PASSWORD"];
    if (!string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(password))
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser { UserName = email, Email = email, DisplayName = "Mimuk Administrator", EmailConfirmed = true };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded) throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
        }
        if (!await users.IsInRoleAsync(user, "Administrator")) await users.AddToRoleAsync(user, "Administrator");
    }
}

app.Run();
