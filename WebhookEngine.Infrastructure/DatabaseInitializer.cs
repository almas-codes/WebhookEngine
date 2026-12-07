using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace WebhookEngine.Infrastructure;

public static class DatabaseInitializer
{
    // any constant shared by every host that migrates this database
    private const long MigrationLockKey = 0x57_45_4E_47; // "WENG"

    // applies migrations, then encrypts any signing secret still stored in plaintext from before encryption at rest.
    // the api and the worker both call this on startup. a postgres advisory lock makes them take turns:
    // without it, two hosts starting together race on the same migration and one crashes.
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // the lock needs a connection, so the database has to exist first
        await EnsureDatabaseExistsAsync(dbContext, cancellationToken);

        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({MigrationLockKey})", cancellationToken);
            try
            {
                await dbContext.Database.MigrateAsync(cancellationToken);
                await EncryptPlaintextSecretsAsync(dbContext, cancellationToken);
            }
            finally
            {
                await dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({MigrationLockKey})", CancellationToken.None);
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private static async Task EnsureDatabaseExistsAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var creator = dbContext.GetService<IRelationalDatabaseCreator>();
        if (await creator.ExistsAsync(cancellationToken)) return;

        try
        {
            await creator.CreateAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateDatabase)
        {
            // the other host created it a moment earlier
        }
    }

    private static async Task EncryptPlaintextSecretsAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var plaintextIds = await dbContext.Database
            .SqlQueryRaw<Guid>("""SELECT "Id" AS "Value" FROM "Endpoints" WHERE "SigningSecret" LIKE 'whsec\_%'""")
            .ToListAsync(cancellationToken);

        if (plaintextIds.Count == 0) return;

        var endpoints = await dbContext.Endpoints
            .Where(e => plaintextIds.Contains(e.Id))
            .ToListAsync(cancellationToken);

        // marking the property modified makes the value converter write it back encrypted
        foreach (var endpoint in endpoints)
            dbContext.Entry(endpoint).Property(e => e.SigningSecret).IsModified = true;

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
