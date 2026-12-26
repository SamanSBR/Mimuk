using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Messaging;
using Npgsql;

namespace Mimuk.Web.Modules.Community;

public sealed class NotificationService(MimukDbContext context, IActorContext actor, ChatNotifications bus)
{
    public async Task<int> UnreadAsync()
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.Set<Notice>().CountAsync(n => n.UserId == me && !n.Read);
    }

    public async Task<List<Notice>> HistoryAsync(int limit)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.Set<Notice>().AsNoTracking().Where(n => n.UserId == me)
            .OrderByDescending(n => n.Id).Take(limit).ToListAsync();
    }

    public async Task ReadAsync(long? id = null)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var rows = db.Set<Notice>().Where(n => n.UserId == me && !n.Read);
        if (id.HasValue) rows = rows.Where(n => n.Id == id.Value);
        if (await rows.ExecuteUpdateAsync(s => s.SetProperty(n => n.Read, true)) > 0)
            bus.Publish(me, me);
    }
}

// PostgreSQL delivers NOTIFY only after commit. History remains authoritative.
public sealed class NotificationListener(string connectionString, ChatNotifications bus,
    ILogger<NotificationListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                connection.Notification += (_, ev) =>
                {
                    if (Guid.TryParse(ev.Payload, out var user)) bus.Publish(user, user);
                };
                await connection.OpenAsync(stoppingToken);
                await using var listen = new NpgsqlCommand("LISTEN mimuk_notice", connection);
                await listen.ExecuteNonQueryAsync(stoppingToken);
                while (!stoppingToken.IsCancellationRequested) await connection.WaitAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "Retrying notification listener");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
