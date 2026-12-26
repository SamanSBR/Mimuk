using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mimuk.Web.Infrastructure;

public static class LegacyBaseline
{
    public const string Id = "20261226104111_Baseline";

    // Compare the actual PostgreSQL objects with the original migration, even after
    // later migrations change the runtime model. The probe schema never commits.
    public static async Task AdoptAsync(MimukDbContext db)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var history = db.GetService<IHistoryRepository>();
        await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
        if ((await db.Database.GetAppliedMigrationsAsync()).Any())
            throw new InvalidOperationException("Migration history already exists. Use dotnet ef database update.");

        var actual = await DescribeAsync(db);
        await transaction.CreateSavepointAsync("before_probe");
        var sql = db.GetService<IMigrator>().GenerateScript(null, Id, MigrationsSqlGenerationOptions.NoTransactions);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA mimuk_baseline_probe; SET LOCAL search_path TO mimuk_baseline_probe;");
        await db.Database.ExecuteSqlRawAsync(sql);
        var expected = await DescribeAsync(db);
        await transaction.RollbackToSavepointAsync("before_probe");

        var difference = expected.Except(actual).Concat(actual.Except(expected)).FirstOrDefault();
        if (difference is not null)
            throw new InvalidOperationException($"Schema differs from the original Mimuk baseline. No changes made. Check {difference}");

        await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(Id, "10.0.16")));
        await transaction.CommitAsync();
    }

    private static Task<List<string>> DescribeAsync(MimukDbContext db) =>
        db.Database.SqlQueryRaw<string>("""
            WITH tables AS (
                SELECT oid, relname FROM pg_class
                WHERE relnamespace = current_schema()::regnamespace
                  AND relkind IN ('r', 'p') AND relname <> '__EFMigrationsHistory'
            )
            SELECT concat_ws('|', t.relname, a.attname, format_type(a.atttypid, a.atttypmod),
                   a.attnotnull, a.attidentity, a.attgenerated, a.attcollation, pg_get_expr(d.adbin, d.adrelid)) AS "Value"
            FROM tables t JOIN pg_attribute a ON a.attrelid = t.oid
            LEFT JOIN pg_attrdef d ON d.adrelid = t.oid AND d.adnum = a.attnum
            WHERE a.attnum > 0 AND NOT a.attisdropped
            UNION ALL
            SELECT concat_ws('|', t.relname, c.conname, pg_get_constraintdef(c.oid))
            FROM tables t JOIN pg_constraint c ON c.conrelid = t.oid
            UNION ALL
            SELECT concat_ws('|', t.relname, i.indisvalid, replace(pg_get_indexdef(i.indexrelid),
                ' ON ' || quote_ident(current_schema()) || '.', ' ON '))
            FROM tables t JOIN pg_index i ON i.indrelid = t.oid
            """).ToListAsync();
}
