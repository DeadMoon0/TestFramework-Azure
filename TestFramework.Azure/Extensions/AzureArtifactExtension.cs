using Azure.Data.Tables;
using System.Collections.Generic;
using System.Text;
using TestFramework.Azure.DB.CosmosDb;
using TestFramework.Azure.DB.SqlDatabase;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.StorageAccount.Blob;
using TestFramework.Azure.StorageAccount.Table;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Timelines;
using TestFramework.Core.Timelines.Assertions;
using TestFramework.Core.Timelines.Builder.TimelineRunBuilder;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.Extensions;

/// <summary>
/// Convenience extensions for creating, retrieving, and asserting Azure artifacts in timelines.
/// </summary>
public static class AzureArtifactExtension
{
    /// <summary>
    /// Retrieves a typed Cosmos artifact instance from the artifact store.
    /// </summary>
    /// <typeparam name="TItem">The Cosmos item type.</typeparam>
    /// <param name="store">The artifact store to read from.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>The typed Cosmos artifact instance.</returns>
    public static ArtifactInstance<CosmosDbItemArtifactDescriber<TItem>, CosmosDbItemArtifactData<TItem>, CosmosDbItemArtifactReference<TItem>> GetCosmosDbItemArtifact<TItem>(this ArtifactStore store, ArtifactIdentifier identifier)
    {
        return store.GetArtifact(CosmosDbItemArtifactKind<TItem>.Kind, identifier);
    }

    /// <summary>
    /// Registers a Cosmos artifact for timeline setup and cleanup.
    /// </summary>
    /// <typeparam name="TItem">The Cosmos item type.</typeparam>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <param name="dbIdentifier">The Cosmos container identifier.</param>
    /// <param name="item">The item to upsert during setup.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddCosmosDbItemArtifact<TItem>(this ITimelineRunBuilder run, ArtifactIdentifier identifier, CosmosDbIdentifier dbIdentifier, TItem item)
    {
        return run.AddArtifact(identifier, new CosmosDbItemArtifactReference<TItem>(dbIdentifier), new CosmosDbItemArtifactData<TItem>(item));
    }

    /// <summary>
    /// Retrieves a typed Azure Table artifact instance from the artifact store.
    /// </summary>
    /// <typeparam name="T">The table entity type.</typeparam>
    /// <param name="store">The artifact store to read from.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>The typed table artifact instance.</returns>
    public static ArtifactInstance<StorageAccountTableEntityArtifactDescriber<T>, StorageAccountTableEntityArtifactData<T>, StorageAccountTableEntityArtifactReference<T>> GetTableEntityArtifact<T>(this ArtifactStore store, ArtifactIdentifier identifier) where T : class, ITableEntity
    {
        return store.GetArtifact(StorageAccountTableEntityArtifactKind<T>.Kind, identifier);
    }

    /// <summary>
    /// Registers an Azure Table artifact for timeline setup and cleanup.
    /// </summary>
    /// <typeparam name="T">The table entity type.</typeparam>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="storageAccountId">The Storage Account identifier.</param>
    /// <param name="tableName">The table name that contains the entity.</param>
    /// <param name="entity">The entity to upsert during setup.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddTableEntityArtifact<T>(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, StorageAccountIdentifier storageAccountId, string tableName, T entity) where T : class, ITableEntity
    {
        return run.AddArtifact(artifactId, new StorageAccountTableEntityArtifactReference<T>(storageAccountId, tableName, entity.PartitionKey, entity.RowKey), new StorageAccountTableEntityArtifactData<T>(entity));
    }

    /// <summary>
    /// Retrieves a blob artifact instance from the artifact store.
    /// </summary>
    /// <param name="store">The artifact store to read from.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>The typed blob artifact instance.</returns>
    public static ArtifactInstance<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference> GetBlobArtifact(this ArtifactStore store, ArtifactIdentifier identifier)
    {
        return store.GetArtifact(StorageAccountBlobArtifactKind.Kind, identifier);
    }

    /// <summary>
    /// Registers a blob artifact for timeline setup and cleanup.
    /// </summary>
    /// <remarks>Uses <c>null</c> for <c>metadata</c>; the other overload states it.</remarks>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="storageAccountId">The Storage Account identifier.</param>
    /// <param name="path">The blob path inside the configured container.</param>
    /// <param name="data">The blob payload.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddBlobArtifact(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, StorageAccountIdentifier storageAccountId, string path, byte[] data)
        => run.AddBlobArtifact(artifactId, storageAccountId, path, data, null);

    /// <summary>
    /// Registers a blob artifact for timeline setup and cleanup.
    /// </summary>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="storageAccountId">The Storage Account identifier.</param>
    /// <param name="path">The blob path inside the configured container.</param>
    /// <param name="data">The blob payload.</param>
    /// <param name="metadata">Optional blob metadata.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddBlobArtifact(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, StorageAccountIdentifier storageAccountId, string path, byte[] data, Dictionary<string, string>? metadata)
    {
        return run.AddArtifact(artifactId, new StorageAccountBlobArtifactReference(storageAccountId, path), new StorageAccountBlobArtifactData(data, metadata ?? []));
    }

    /// <summary>
    /// Registers a blob artifact in a named container for timeline setup and cleanup.
    /// </summary>
    /// <remarks>Uses <c>null</c> for <c>metadata</c>; the other overload states it.</remarks>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="identifier">The Storage Account identifier.</param>
    /// <param name="containerName">The blob container, created if it does not exist.</param>
    /// <param name="path">The blob path inside the container.</param>
    /// <param name="data">The blob payload.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddBlobArtifact(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, StorageAccountIdentifier identifier, string containerName, string path, byte[] data)
        => run.AddBlobArtifact(artifactId, identifier, containerName, path, data, null);

    /// <summary>
    /// Registers a blob artifact in a named container for timeline setup and cleanup.
    /// </summary>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="identifier">The Storage Account identifier.</param>
    /// <param name="containerName">The blob container, created if it does not exist.</param>
    /// <param name="path">The blob path inside the container.</param>
    /// <param name="data">The blob payload.</param>
    /// <param name="metadata">Optional blob metadata.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddBlobArtifact(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, StorageAccountIdentifier identifier, string containerName, string path, byte[] data, Dictionary<string, string>? metadata)
    {
        return run.AddArtifact(artifactId, new StorageAccountBlobArtifactReference(identifier, containerName, path), new StorageAccountBlobArtifactData(data, metadata ?? []));
    }

    // ── Typed TimelineRun assertion handles ──────────────────────────────────

    /// <summary>
    /// Returns an assertion handle for a blob artifact in a completed run.
    /// </summary>
    /// <param name="run">The completed timeline run.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>An assertion handle for the blob artifact.</returns>
    public static ArtifactHandle<StorageAccountBlobArtifactData> BlobArtifact(this IRunView run, ArtifactIdentifier identifier)
        => run.Artifact<StorageAccountBlobArtifactData>(identifier);

    /// <summary>
    /// Returns the latest blob payload bytes as a value handle.
    /// </summary>
    public static ValueHandle<byte[]> Bytes(this ArtifactHandle<StorageAccountBlobArtifactData> handle)
        => handle.Select(data => data.Data);

    /// <summary>
    /// Returns the latest blob payload decoded as UTF-8 text.
    /// </summary>
    public static ValueHandle<string> Utf8Text(this ArtifactHandle<StorageAccountBlobArtifactData> handle)
        => handle.Select(data => Encoding.UTF8.GetString(data.Data));

    /// <summary>
    /// Returns the latest blob metadata snapshot.
    /// </summary>
    public static ValueHandle<IReadOnlyDictionary<string, string>> Metadata(this ArtifactHandle<StorageAccountBlobArtifactData> handle)
        => handle.Select(data => data.MetaData);

    /// <summary>
    /// Returns a single metadata value from the latest blob snapshot.
    /// </summary>
    public static ValueHandle<string> Metadata(this ArtifactHandle<StorageAccountBlobArtifactData> handle, string key)
        => handle.Select(data => data.MetaData[key]);

    /// <summary>
    /// Returns an assertion handle for a Cosmos artifact in a completed run.
    /// </summary>
    /// <typeparam name="TItem">The Cosmos item type.</typeparam>
    /// <param name="run">The completed timeline run.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>An assertion handle for the Cosmos artifact.</returns>
    public static ArtifactHandle<CosmosDbItemArtifactData<TItem>> CosmosDbArtifact<TItem>(this IRunView run, ArtifactIdentifier identifier)
        => run.Artifact<CosmosDbItemArtifactData<TItem>>(identifier);

    /// <summary>
    /// Returns the latest Cosmos item as a value handle.
    /// </summary>
    public static ValueHandle<TItem> Item<TItem>(this ArtifactHandle<CosmosDbItemArtifactData<TItem>> handle)
        => handle.Select(data => data.Item);

    /// <summary>
    /// Projects the latest Cosmos item to a specific value.
    /// </summary>
    public static ValueHandle<TValue> Item<TItem, TValue>(this ArtifactHandle<CosmosDbItemArtifactData<TItem>> handle, System.Func<TItem, TValue> selector)
        => handle.Item().Select(selector);

    /// <summary>
    /// Returns an assertion handle for a table artifact in a completed run.
    /// </summary>
    /// <typeparam name="T">The table entity type.</typeparam>
    /// <param name="run">The completed timeline run.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>An assertion handle for the table artifact.</returns>
    public static ArtifactHandle<StorageAccountTableEntityArtifactData<T>> TableArtifact<T>(this IRunView run, ArtifactIdentifier identifier) where T : class, ITableEntity
        => run.Artifact<StorageAccountTableEntityArtifactData<T>>(identifier);

    /// <summary>
    /// Returns the latest table entity as a value handle.
    /// </summary>
    public static ValueHandle<T> Entity<T>(this ArtifactHandle<StorageAccountTableEntityArtifactData<T>> handle) where T : class, ITableEntity
        => handle.Select(data => data.Entity);

    /// <summary>
    /// Projects the latest table entity to a specific value.
    /// </summary>
    public static ValueHandle<TValue> Entity<T, TValue>(this ArtifactHandle<StorageAccountTableEntityArtifactData<T>> handle, System.Func<T, TValue> selector) where T : class, ITableEntity
        => handle.Entity().Select(selector);

    // ── SQL ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Retrieves a typed SQL artifact instance from the artifact store.
    /// </summary>
    /// <typeparam name="T">The row entity type.</typeparam>
    /// <param name="store">The artifact store to read from.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>The typed SQL artifact instance.</returns>
    public static ArtifactInstance<SqlDatabaseRowArtifactDescriber<T>, SqlDatabaseRowArtifactData<T>, SqlDatabaseRowArtifactReference<T>> GetSqlDatabaseArtifact<T>(this ArtifactStore store, ArtifactIdentifier identifier) where T : class
        => store.GetArtifact(SqlDatabaseRowArtifactKind<T>.Kind, identifier);

    /// <summary>
    /// Registers a SQL artifact for timeline setup and cleanup.
    /// </summary>
    /// <remarks>
    /// The row's key is read from the row as EF Core's model defines it, once the row is written - so a key the
    /// database generates is the key the artifact is read back and cleaned up by.
    /// </remarks>
    /// <typeparam name="T">The row entity type.</typeparam>
    /// <param name="run">The timeline run builder.</param>
    /// <param name="artifactId">The artifact identifier.</param>
    /// <param name="identifier">The SQL database identifier.</param>
    /// <param name="row">The row to insert or update during setup.</param>
    /// <returns>The builder for fluent chaining.</returns>
    public static ITimelineRunBuilder AddSqlDatabaseArtifact<T>(this ITimelineRunBuilder run, ArtifactIdentifier artifactId, SqlDatabaseIdentifier identifier, T row) where T : class
        => run.AddArtifact(artifactId, new SqlDatabaseRowArtifactReference<T>(identifier), new SqlDatabaseRowArtifactData<T>(row));

    /// <summary>
    /// Returns an assertion handle for a SQL artifact in a completed run.
    /// </summary>
    /// <typeparam name="T">The row entity type.</typeparam>
    /// <param name="run">The completed timeline run.</param>
    /// <param name="identifier">The artifact identifier.</param>
    /// <returns>An assertion handle for the SQL artifact.</returns>
    public static ArtifactHandle<SqlDatabaseRowArtifactData<T>> SqlDatabaseArtifact<T>(this IRunView run, ArtifactIdentifier identifier) where T : class
        => run.Artifact<SqlDatabaseRowArtifactData<T>>(identifier);

    /// <summary>
    /// Returns the latest SQL row as a value handle.
    /// </summary>
    public static ValueHandle<T> Row<T>(this ArtifactHandle<SqlDatabaseRowArtifactData<T>> handle) where T : class
        => handle.Select(data => data.Row);

    /// <summary>
    /// Projects the latest SQL row to a specific value.
    /// </summary>
    public static ValueHandle<TValue> Row<T, TValue>(this ArtifactHandle<SqlDatabaseRowArtifactData<T>> handle, System.Func<T, TValue> selector) where T : class
        => handle.Row().Select(selector);
}