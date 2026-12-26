using Mimuk.Web.Modules.Community;
using Mimuk.Web.Modules.Messaging;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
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
using Mimuk.Web.Modules.Discovery;
using Microsoft.AspNetCore.Localization;
using System.Globalization;
using System.Security.Claims;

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
builder.Services.AddScoped<MessagingService>();
builder.Services.AddScoped<SavedService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddHostedService(sp => new NotificationListener(connectionString, sp.GetRequiredService<ChatNotifications>(), sp.GetRequiredService<ILogger<NotificationListener>>()));
builder.Services.AddSingleton<ChatNotifications>();
builder.Services.AddScoped<ChatCircuit>();
builder.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<ChatCircuit>());
builder.Services.AddOptions<MessagingOptions>().BindConfiguration("Messaging").Validate(o => o.MessagesPerMinute > 0).ValidateOnStart();
builder.Services.AddScoped<ListingService>();
builder.Services.AddScoped<MarketplaceService>();
builder.Services.AddScoped<DiscoveryService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<OrderOptions>().BindConfiguration("Orders")
    .Validate(o => o.ExpirationMinutes is > 0 and <= 525600, "Order lifetime must be between one minute and one year.")
    .ValidateOnStart();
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

app.MapGet("/search/suggestions", async (string? q, DiscoveryService search, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await search.SuggestAsync(q, context.RequestAborted));
});
app.MapGet("/media/{id:guid}/{variant}", MediaAccess.PublicAsync);
app.MapGet("/media/private/{id:guid}/{variant}", MediaAccess.OwnerPreviewAsync).RequireAuthorization();
app.MapGet("/admin/media/{id:guid}/{variant}", MediaAccess.PreviewAsync)
    .RequireAuthorization(policy => policy.RequireRole("Administrator"));
app.MapGet("/api/ui-preferences", async (HttpContext context, MimukDbContext db) =>
{
    var userId = SignedInUserId(context);
    if (userId is not Guid id) return Results.Unauthorized();
    var preferencesJson = await db.Users.AsNoTracking()
        .Where(x => x.Id == id)
        .Select(x => x.UiPreferencesJson)
        .SingleOrDefaultAsync();
    return UiPreferences.TryParse(preferencesJson, out var preferences)
        ? Results.Ok(preferences)
        : Results.NoContent();
}).RequireAuthorization();
app.MapPut("/api/ui-preferences", async ([FromBody] UiPreferences preferences, HttpContext context, MimukDbContext db) =>
{
    var userId = SignedInUserId(context);
    if (userId is not Guid id) return Results.Unauthorized();
    if (!UiPreferences.TryCreate(preferences.Preset, preferences.Accent, out var validated))
        return Results.BadRequest();
    var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id);
    if (user is null) return Results.Unauthorized();
    user.UiPreferencesJson = validated!.Serialize();
    await db.SaveChangesAsync(context.RequestAborted);
    return Results.Ok(validated);
}).RequireAuthorization().WithMetadata(new RequireAntiforgeryTokenAttribute());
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

if (args.Contains("--media-cleanup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
    var storage = (LocalMediaStorage)scope.ServiceProvider.GetRequiredService<IMediaStorage>();
    var apply = args.Contains("--apply");
    foreach (var warning in await storage.InspectAsync(db)) Console.WriteLine(warning);
    foreach (var key in await storage.CleanupAsync(db, apply))
        Console.WriteLine($"{(apply ? "Deleted" : "Would delete")} {key}");
    return;
}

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

static Guid? SignedInUserId(HttpContext context) =>
    Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
