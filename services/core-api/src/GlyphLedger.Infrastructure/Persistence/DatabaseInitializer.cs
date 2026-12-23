using GlyphLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace GlyphLedger.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    private const int BackfillBatchSize = 500;

    public static async Task MigrateAsync(GlyphLedgerDbContext db, CancellationToken ct)
    {
        await AdoptDatabaseWithoutHistoryAsync(db, ct);
        await db.Database.MigrateAsync(ct);
        await BackfillSearchTextAsync(db, ct);
    }

    /// <summary>
    /// Versions before migrations created the tables directly. Their schema equals the first migration,
    /// so record it as applied instead of letting it fail on tables that already exist.
    /// </summary>
    private static async Task AdoptDatabaseWithoutHistoryAsync(GlyphLedgerDbContext db, CancellationToken ct)
    {
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct)
            || !await creator.HasTablesAsync(ct)
            || (await db.Database.GetAppliedMigrationsAsync(ct)).Any())
        {
            return;
        }

        var history = db.GetService<IHistoryRepository>();
        await history.CreateIfNotExistsAsync(ct);
        var initial = db.Database.GetMigrations().First();
        await db.Database.ExecuteSqlRawAsync(
            history.GetInsertScript(new HistoryRow(initial, ProductInfo.GetVersion())), ct);
    }

    private static async Task BackfillSearchTextAsync(GlyphLedgerDbContext db, CancellationToken ct)
    {
        while (true)
        {
            var lines = await db.OcrLines
                .Where(l => l.SearchText == "" && l.Text.Trim() != "")
                .OrderBy(l => l.Id)
                .Take(BackfillBatchSize)
                .ToListAsync(ct);
            if (lines.Count == 0)
            {
                return;
            }

            foreach (var line in lines)
            {
                db.Entry(line).State = EntityState.Modified;
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // Text made only of characters that fold to nothing stays empty and must not loop forever.
            if (lines.All(l => l.SearchText.Length == 0))
            {
                return;
            }
        }
    }
}
