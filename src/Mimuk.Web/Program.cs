using Mimuk.Web.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Cms;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;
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
    ?? "Host=localhost;Database=mimuk;Username=mimuk;Password=local-dev-only";
builder.Services.AddDbContext<MimukDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddDefaultIdentity<ApplicationUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        if (builder.Environment.IsDevelopment())
        {
            options.Password.RequiredLength = 4;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.SignIn.RequireConfirmedAccount = false;
        }
        else options.Password.RequiredLength = 12;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<MimukDbContext>();
builder.Services.AddAuthorization();
builder.Services.AddScoped<IActorContext, BlazorActorContext>();
builder.Services.AddScoped<ListingService>();
builder.Services.AddScoped<MarketplaceService>();
builder.Services.AddScoped<CmsService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<SellerService>();
builder.Services.AddScoped<IPaymentProvider, SimulatedPaymentProvider>();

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

app.MapStaticAssets();
app.MapRazorPages();
app.MapGet("/culture/{culture}", (string culture, string? returnUrl, HttpContext httpContext) =>
{
    if (culture is not ("en" or "fa")) return Results.BadRequest();
    httpContext.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
        CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
        new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax });
    return Results.LocalRedirect(string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//") ? "/" : returnUrl);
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

if (app.Environment.IsDevelopment())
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
        var seeder = new Mimuk.Web.Infrastructure.Seeding.DemoDataSeeder(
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
