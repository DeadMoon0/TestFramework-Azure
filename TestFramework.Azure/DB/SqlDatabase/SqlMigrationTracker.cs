using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TestFramework.Azure.Identifier;
using TestFramework.Core.Logging;

namespace TestFramework.Azure.DB.SqlDatabase;

/// <summary>
/// Refuses a database whose migrations have not all been applied, once per physical database and process.
/// </summary>
/// <remarks>
/// Validation only. The schema is the environment's to create - a deployment, or a container environment's SQL
/// definition - so an artifact never migrates the database it writes into. What it can still do is say, before the
/// first row, that the schema it is about to write against is behind the model, rather than let the insert fail on a
/// missing column.
/// </remarks>
internal class SqlMigrationTracker
{
    // Keyed by (connectionString + "|" + identifier) - static so all DI scopes share it.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private static readonly ConcurrentDictionary<string, bool> _completed = new();

    /// <summary>
    /// Refuses the database behind <paramref name="context"/> when it has unapplied migrations.
    /// </summary>
    internal async Task EnsureReadyAsync(DbContext context, SqlDatabaseIdentifier identifier, ScopedLogger logger, CancellationToken cancellationToken)
    {
        string connectionString = context.Database.GetConnectionString() ?? identifier.Identifier;
        string key = $"{connectionString}|{identifier.Identifier}";

        if (_completed.ContainsKey(key))
            return;

        SemaphoreSlim semaphore = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        try
        {
            if (_completed.ContainsKey(key))
                return;

            // A context with no migrations has nothing to fall behind on.
            if (context.Database.GetMigrations().Any())
            {
                IReadOnlyList<string> pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
                if (pending.Count > 0)
                {
                    throw new TestFramework.Core.Exceptions.FrameworkStateException(
                        $"Database '{identifier}' has {pending.Count} unapplied migration(s): {string.Join(", ", pending)}.")
                    {
                        RecoverySteps =
                        [
                            "Apply them where the database is deployed, for example with 'dotnet ef database update'.",
                            "In a container environment, declare the database with DockerSqlDatabaseDefinition<TContext>, which migrates it when the container starts.",
                        ],
                    };
                }
            }

            logger.LogInformation($"[SQL] The schema of '{identifier}' is up to date.");
            _completed.TryAdd(key, true);
        }
        finally
        {
            semaphore.Release();
        }
    }
}
