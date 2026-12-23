using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GlyphLedger.Infrastructure.Persistence;

public sealed class SqliteGlyphLedgerDbContext(DbContextOptions<SqliteGlyphLedgerDbContext> options)
    : GlyphLedgerDbContext(options);

public sealed class PostgresGlyphLedgerDbContext(DbContextOptions<PostgresGlyphLedgerDbContext> options)
    : GlyphLedgerDbContext(options);

// Used only by "dotnet ef"; neither connection is opened when adding a migration.
internal sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteGlyphLedgerDbContext>
{
    public SqliteGlyphLedgerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteGlyphLedgerDbContext>().UseSqlite("Data Source=design.db").Options);
}

internal sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresGlyphLedgerDbContext>
{
    public PostgresGlyphLedgerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresGlyphLedgerDbContext>().UseNpgsql("Host=design").Options);
}
