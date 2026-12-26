#:property PublishAot=false
#:project ../../src/Mimuk.Web/Mimuk.Web.csproj

using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Discovery;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;
using Npgsql;

var settings = new NpgsqlConnectionStringBuilder(
    Environment.GetEnvironmentVariable("MIMUK_DISCOVERY_BENCHMARK") ?? throw new InvalidOperationException("Set MIMUK_DISCOVERY_BENCHMARK."));
if (!settings.Database!.StartsWith("mimuk_discovery_bench_", StringComparison.Ordinal))
    throw new InvalidOperationException("Use an empty, disposable database whose name begins with mimuk_discovery_bench_.");
var evidence = args.Single();
Directory.CreateDirectory(evidence);
var recorder = new Recorder();
var host = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
host.Logging.ClearProviders();
host.Services.AddMarketplaceIdentity(host.Environment, settings.ConnectionString);
host.Services.ConfigureDbContext<MimukDbContext>(options => options.AddInterceptors(recorder));
await using var app = host.Build();
await using var scope = app.Services.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
await db.Database.MigrateAsync();
if (await db.Listings.AnyAsync() || await db.Sellers.AnyAsync() || await db.Categories.AnyAsync() || await db.Users.AnyAsync())
    throw new InvalidOperationException("The migrated benchmark database must be empty.");

var categories = new[] { "Computers", "Phones", "Graphics cards", "Cameras", "Furniture", "Bicycles", "Kitchen", "Books" };
var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
db.Categories.AddRange(categories.Select((name, i) => new CatalogCategory { Id = Id("b32", i), Name = name, Slug = "bench-" + i }));
db.Sellers.AddRange(Enumerable.Range(0, 32).Select(i => new SellerProfile
{
    Id = Id("b33", i), StoreName = $"Bench seller {i}", Status = i % 16 == 0 ? SellerStatus.Suspended : SellerStatus.Approved,
    User = new ApplicationUser { Id = Id("b34", i), UserName = $"bench-{i}@example.test" }
}));
await db.SaveChangesAsync();

var discovery = new DiscoveryService(db, new BenchClock(now));
var legacy = new MarketplaceService(db, new UnusedActor(), new SimulatedPaymentProvider(), new BenchClock(now));
var previous = 0;
foreach (var scale in new[] { 1_000, 10_000, 100_000 })
{
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO listings ("Id", "SellerId", "CategoryId", "Title", "Description", "Condition", "Price",
            "Currency", "SellingMethod", "Status", "CreatedAtUtc", "PublishedAtUtc")
        SELECT ('b3500000-0000-0000-0000-' || lpad(i::text, 12, '0'))::uuid,
            ('b3300000-0000-0000-0000-' || lpad(((i * 13 + i / 17) % 32)::text, 12, '0'))::uuid,
            ('b3200000-0000-0000-0000-' || lpad((i % 8)::text, 12, '0'))::uuid,
            (CASE i % 8
                WHEN 0 THEN CASE i % 97 WHEN 0 THEN 'ThinkPad T14s' WHEN 1 THEN 'ThinkPad T14'
                    WHEN 2 THEN 'لپ‌تاپ لنوو ThinkPad T14s' ELSE (ARRAY['Dell Latitude 5420', 'HP EliteBook 840', 'ASUS Zenbook 14', 'MacBook Air M1'])[1 + (i / 8) % 4] END
                WHEN 1 THEN (ARRAY['iPhone 13', 'سامسونگ A33', 'Pixel 8', 'آيفون ١٣'])[1 + (i / 8) % 4]
                WHEN 2 THEN (ARRAY['RTX 3060', 'Radeon RX 6600', 'RTX 4070'])[1 + (i / 8) % 3]
                WHEN 3 THEN (ARRAY['Fujifilm X-T30', 'Nikon Z50', 'Canon EOS R50'])[1 + (i / 8) % 3]
                WHEN 4 THEN 'Oak bedside cabinet' WHEN 5 THEN 'City bike 7-speed'
                WHEN 6 THEN 'Stainless saucepan set' ELSE 'Paperback fiction collection' END) || ' · ' || i,
            (ARRAY['Well kept. Includes original packaging. Local collection possible.',
                   'Light signs of wear; tested and working. See the listing photos for details.',
                   'One owner. Some cosmetic marks. Packed securely and ready to ship.'])[1 + i % 3],
            (ARRAY['Used', 'Like new', 'New'])[1 + (i / 7) % 3], (10000 + (i * 2791) % 100000)::numeric / 100,
            CASE WHEN i % 23 = 0 THEN 'USD' ELSE 'EUR' END, 0, CASE WHEN i % 10 = 0 THEN 0 ELSE 2 END,
            {now} - interval '100 days', {now} - (i % 70) * interval '1 day'
        FROM generate_series({previous} + 1, {scale}) AS source(i)
        """);
    await db.Database.ExecuteSqlRawAsync("VACUUM (ANALYZE) listings");
    previous = scale;
    await using (var baseline = await db.Database.BeginTransactionAsync())
    {
        await db.Database.ExecuteSqlRawAsync("DROP INDEX ix_discovery_facets, ix_discovery_title, ix_discovery_description, ix_discovery_newest, ix_discovery_price");
        await Measure("baseline-search", () => LegacyPage());
        await Measure("baseline-category", () => LegacyPage("bench-0"));
        await baseline.RollbackAsync();
    }
    await Measure("discovery-search", async () => { await discovery.SearchAsync(new(Query: "ThinkPad T14s")); });
    await Measure("discovery-category", async () => { await discovery.SearchAsync(new(Query: "ThinkPad T14s", Category: "bench-0")); });
    await Measure("discovery-combined", async () =>
    {
        await discovery.SearchAsync(new("ThinkPad T14s", "bench-0", "Used", 200m, 650m, "EUR", Days: 30, Sort: "price-low"));
    });
    await Measure("discovery-suggestions", async () => { await discovery.SuggestAsync("thinkpad"); });

    await using var sizes = new NpgsqlConnection(settings.ConnectionString);
    await sizes.OpenAsync();
    await using var sizeCommand = new NpgsqlCommand("""
        SELECT relname, pg_relation_size(oid) FROM pg_class WHERE relname LIKE 'ix_discovery_%' ORDER BY relname
        """, sizes);
    await using var reader = await sizeCommand.ExecuteReaderAsync();
    while (await reader.ReadAsync())
        Console.WriteLine($"{scale},{reader.GetString(0)},{reader.GetInt64(1)} bytes");

    async Task Measure(string name, Func<Task> run)
    {
        for (var i = 0; i < 4; i++) await run();
        var times = new List<double>();
        var timer = new Stopwatch();
        for (var i = 0; i < 40; i++)
        {
            timer.Restart();
            await run();
            times.Add(timer.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        recorder.Commands.Clear();
        recorder.Enabled = true;
        await run();
        recorder.Enabled = false;
        Console.WriteLine($"{scale},{name},{(times[19] + times[20]) / 2:F2},{times[37]:F2},{recorder.Commands.Count}");

        await db.Database.OpenConnectionAsync();
        try
        {
            await using var output = File.CreateText(Path.Combine(evidence, $"{scale}-{name}.txt"));
            for (var index = 0; index < recorder.Commands.Count; index++)
            {
                if (index > 0) await output.WriteLineAsync();
                var statement = recorder.Commands[index];
                await using var cmd = (NpgsqlCommand)db.Database.GetDbConnection().CreateCommand();
                cmd.Transaction = (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction();
                cmd.CommandText = "EXPLAIN (ANALYZE, BUFFERS, SETTINGS) " + statement.Sql;
                foreach (var parameter in statement.Parameters) cmd.Parameters.Add(parameter);
                await output.WriteLineAsync(statement.Sql);
                await using var plan = await cmd.ExecuteReaderAsync();
                while (await plan.ReadAsync()) await output.WriteLineAsync(plan.GetString(0));
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}

async Task LegacyPage(string? category = null)
{
    var rows = await legacy.BrowseListingsAsync("ThinkPad T14s", category);
    if (rows.Count == 0) return;
    var ids = rows.Select(x => x.Id).ToArray();
    await db.ListingMedia.AsNoTracking().Where(x => ids.Contains(x.ListingId) && x.IsCover
        && x.Asset.Status == Mimuk.Web.Modules.Media.MediaStatus.Approved)
        .ToDictionaryAsync(x => x.ListingId, x => x.AssetId);
}

static Guid Id(string prefix, int i) => new($"{prefix}00000-0000-0000-0000-{i:D12}");

sealed class Recorder : DbCommandInterceptor
{
    public bool Enabled { get; set; }
    public List<(string Sql, NpgsqlParameter[] Parameters)> Commands { get; } = [];

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Enabled) Commands.Add((command.CommandText, command.Parameters.Cast<NpgsqlParameter>()
            .Select(parameter => parameter.Clone()).ToArray()));
        return ValueTask.FromResult(result);
    }
}

sealed class UnusedActor : IActorContext
{
    public Task<Guid> GetUserIdAsync() => throw new NotSupportedException();
    public Task<bool> IsAdministratorAsync() => throw new NotSupportedException();
}
sealed class BenchClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
