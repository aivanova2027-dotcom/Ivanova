using Microsoft.EntityFrameworkCore;

namespace TaskTracker.Api.Data;

public static class TaskTrackerDatabaseInitializer
{
    private static readonly string[] LegacyTables = ["Users", "Projects", "ProjectMembers", "Tasks", "Comments", "Attachments"];

    public static async Task InitializeAsync(TaskTrackerDbContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var tables = await ReadTableNamesAsync(db, cancellationToken);
            if (!tables.Contains("__EFMigrationsHistory", StringComparer.OrdinalIgnoreCase))
                await AdoptLegacyDatabaseAsync(db, tables, cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        await db.Database.MigrateAsync(cancellationToken);
    }

    private static async Task<HashSet<string>> ReadTableNamesAsync(TaskTrackerDbContext db, CancellationToken cancellationToken)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken)) tables.Add(reader.GetString(0));
        return tables;
    }

    private static async Task AdoptLegacyDatabaseAsync(TaskTrackerDbContext db, HashSet<string> tables, CancellationToken cancellationToken)
    {
        var existingLegacyTables = LegacyTables.Where(tables.Contains).ToArray();
        if (existingLegacyTables.Length == 0) return;

        if (existingLegacyTables.Length != LegacyTables.Length)
            throw new InvalidOperationException("The existing SQLite database has a partial legacy schema and cannot be safely migrated automatically.");

        var initialMigration = db.Database.GetMigrations().FirstOrDefault()
            ?? throw new InvalidOperationException("No EF Core migration is available for the existing database.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);",
            cancellationToken);
        var productVersion = typeof(DbContext).Assembly.GetName().Version?.ToString(3) ?? "10.0.0";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({initialMigration}, {productVersion});",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
