using TestFramework.Core.Steps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Exceptions;
using TestFramework.Core.Logging;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.DB.SqlDatabase;

/// <summary>
/// Sets up and tears down SQL row artifacts.
/// </summary>
/// <typeparam name="TRow">The row entity type.</typeparam>
public class SqlDatabaseRowArtifactDescriber<TRow> : ArtifactDescriber<SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>, SqlDatabaseRowArtifactReference<TRow>>
    where TRow : class
{
    /// <summary>
    /// The canonical key mirrored from <c>TestFramework.Core.Debugger.DebugValueSchemaKeys.SqlRow</c>.
    /// </summary>
    /// <remarks>
    /// Deliberately the same key the ADO-backed SQL row artifact in TestFramework.Web reports: both
    /// present a database row, so a consumer should draw them with one icon and one inspector.
    /// A literal rather than a reference because this package builds against the published Core;
    /// <c>ArtifactSchemaKeyTests</c> pins it to the canonical value so the two cannot drift.
    /// </remarks>
    internal const string SchemaKey = "tf.artifact.sql.row";

    /// <summary>
    /// Identifies this artifact's debug shape, so a consumer renders it as a database row instead of
    /// falling back to a generic view keyed on the CLR type name.
    /// </summary>
    public override string DebugValueSchemaKey => SchemaKey;

    /// <inheritdoc />
    public override JToken? CreateDebugValueCustomPayload(ArtifactInstanceGeneric instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        if (instance.Reference is not SqlDatabaseRowArtifactReference<TRow>)
            return null;

        return new JObject
        {
            ["key"] = instance.Identifier.Identifier,
            ["itemType"] = typeof(TRow).Name
        };
    }

    /// <summary>
    /// Serializes setup work for SQL row artifacts by shared database resource.
    /// </summary>
    public override ArtifactSetupParallelizationMode SetupParallelization => ArtifactSetupParallelizationMode.SerializeByArtifactType;

    /// <summary>
    /// Groups setup work by SQL database so multiple rows targeting the same DbContext do not execute concurrently.
    /// </summary>
    public override string? GetSetupParallelizationResourceKey(ArtifactInstanceGeneric artifactInstance)
    {
        if (artifactInstance.Reference is not SqlDatabaseRowArtifactReference<TRow> reference)
            return base.GetSetupParallelizationResourceKey(artifactInstance);

        return $"sql-row:{reference.DbIdentifier}";
    }

    /// <summary>
    /// Ensures the referenced row exists during artifact setup.
    /// </summary>
    public override async Task Setup(RunContext context, SqlDatabaseRowArtifactData<TRow> data, SqlDatabaseRowArtifactReference<TRow> reference)
    {
        ISqlDbContextResolver resolver = context.Services.GetRequiredService<ISqlDbContextResolver>();

        // Disposed here because Resolve creates a fresh context per call, and a context nobody
        // disposes holds its connection until the GC gets around to it.
        await using DbContext dbContext = resolver.Resolve(context, reference.DbIdentifier);
        await resolver.EnsureReadyAsync(context, dbContext, reference.DbIdentifier);

        TRow row = data.Row;

        object[] keyValues = reference.DerivesKeys
            ? SqlDatabaseRowArtifactReference<TRow>.TypedKeyValuesOf(dbContext, row)
            : reference.GetTypedKeyValues(dbContext, context.Variables);

        // Keys are generated into the objects as they are tracked and saved - the row and every row it carries - and
        // the seeded row may be handed to every run of a reused timeline or artifact set. Each object's values are
        // kept as it is reached, before any key is generated, and put back after the save, so the next run inserts
        // afresh instead of updating this run's rows. Restored rather than copied: a copy of the row's values would
        // leave the rows it carries behind.
        List<(EntityEntry Entry, PropertyValues Declared)> declared = [];

        TRow? existing = await dbContext.Set<TRow>().FindAsync(keyValues, context.Deadline.Token);
        if (existing is not null)
        {
            // Detach before attaching the new version to avoid tracking conflict
            dbContext.Entry(existing).State = EntityState.Detached;
            Track(dbContext, row, declared, node => node.IsKeySet ? EntityState.Modified : EntityState.Added);
            context.Logger.LogInformation($"Updating existing SQL row '{typeof(TRow).Name}' ({FormatKeys(keyValues)}).");
        }
        else
        {
            Track(dbContext, row, declared, static _ => EntityState.Added);
            context.Logger.LogInformation($"Inserting new SQL row '{typeof(TRow).Name}' ({FormatKeys(keyValues)}).");
        }

        try
        {
            await dbContext.SaveChangesAsync(context.Deadline.Token);
        }
        catch (DbUpdateException exception) when (IsMissingTable(exception))
        {
            throw new FrameworkConfigurationException(
                $"The table of '{typeof(TRow).Name}' does not exist in SQL database '{reference.DbIdentifier}'. Artifacts write rows and never create schema.", exception)
            {
                RecoverySteps =
                [
                    "In a container environment, declare the database's context on its definition (DockerSqlDatabaseDefinition<TContext>), so the environment creates the schema.",
                    "Against a deployed database, create the schema with the deployment or its migrations.",
                ],
            };
        }

        // Read after the save, so a key the database generated is the key cleanup deletes by.
        if (reference.DerivesKeys)
        {
            reference.PinWithValues(SqlDatabaseRowArtifactReference<TRow>.KeyValuesOf(dbContext, row));
            keyValues = SqlDatabaseRowArtifactReference<TRow>.TypedKeyValuesOf(dbContext, row);
        }

        foreach ((EntityEntry entry, PropertyValues values) in declared)
        {
            entry.State = EntityState.Detached;
            entry.CurrentValues.SetValues(values);
        }

        context.Logger.LogInformation($"SQL row '{typeof(TRow).Name}' upserted. DB: {reference.DbIdentifier}, Key: ({FormatKeys(keyValues)}).");
    }

    /// <summary>
    /// Tracks the row and every row it carries, keeping each one's values as they were declared.
    /// </summary>
    private static void Track(DbContext dbContext, TRow row, List<(EntityEntry Entry, PropertyValues Declared)> declared, Func<EntityEntry, EntityState> state)
        => dbContext.ChangeTracker.TrackGraph(row, node =>
        {
            declared.Add((node.Entry, node.Entry.CurrentValues.Clone()));
            node.Entry.State = state(node.Entry);
        });

    /// <summary>
    /// Whether the save failed because the row's table does not exist - SQL Server's error 208, "Invalid object name".
    /// </summary>
    /// <remarks>Read by name rather than through the provider's exception type, which this package does not reference.</remarks>
    private static bool IsMissingTable(DbUpdateException exception)
    {
        for (Exception? inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner.GetType().GetProperty("Number")?.GetValue(inner) is 208)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Removes the referenced row during artifact cleanup.
    /// </summary>
    public override async Task Deconstruct(RunContext context, SqlDatabaseRowArtifactReference<TRow> reference)
    {
        ISqlDbContextResolver resolver = context.Services.GetRequiredService<ISqlDbContextResolver>();
        await using DbContext dbContext = resolver.Resolve(context, reference.DbIdentifier);
        await resolver.EnsureReadyAsync(context, dbContext, reference.DbIdentifier);

        object[] keyValues = reference.GetTypedKeyValues(dbContext, context.Variables);

        TRow? row = await dbContext.Set<TRow>().FindAsync(keyValues, context.Deadline.Token);
        if (row is null)
        {
            context.Logger.LogInformation($"SQL row '{typeof(TRow).Name}' ({FormatKeys(keyValues)}) not found during cleanup — already deleted.");
            return;
        }

        dbContext.Set<TRow>().Remove(row);
        await dbContext.SaveChangesAsync(context.Deadline.Token);

        context.Logger.LogInformation($"SQL row '{typeof(TRow).Name}' deleted. DB: {reference.DbIdentifier}, Key: ({FormatKeys(keyValues)}).");
    }

    /// <summary>
    /// Returns a readable string representation of the describer.
    /// </summary>
    /// <returns>A string representation of the describer.</returns>
    public override string ToString() => $"SQL Row<{typeof(TRow).Name}>";

    private static string FormatKeys(object[] keyValues) => string.Join(", ", keyValues);
}
