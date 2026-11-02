using TestFramework.Core.Steps;
using Azure.Data.Tables;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;
using TestFramework.Azure.Configuration;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.Runtime;
using Newtonsoft.Json.Linq;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Logging;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.StorageAccount.Table;

/// <summary>
/// Sets up and tears down Azure Table entity artifacts.
/// </summary>
/// <typeparam name="T">The table entity type.</typeparam>
public class StorageAccountTableEntityArtifactDescriber<T> : ArtifactDescriber<StorageAccountTableEntityArtifactDescriber<T>, StorageAccountTableEntityArtifactData<T>, StorageAccountTableEntityArtifactReference<T>>
    where T : class, ITableEntity
{
    /// <summary>
    /// The canonical key mirrored from <c>TestFramework.Core.Debugger.DebugValueSchemaKeys.TableEntity</c>.
    /// </summary>
    /// <remarks>
    /// A literal rather than a reference because this package builds against the published Core;
    /// <c>ArtifactSchemaKeyTests</c> pins it to the canonical value so the two cannot drift.
    /// </remarks>
    internal const string SchemaKey = "tf.artifact.table.entity";

    /// <summary>
    /// Identifies this artifact's debug shape, so a consumer renders it as a table entity instead of
    /// falling back to a generic view keyed on the CLR type name.
    /// </summary>
    public override string DebugValueSchemaKey => SchemaKey;

    /// <inheritdoc />
    public override JToken? CreateDebugValueCustomPayload(ArtifactInstanceGeneric instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        if (instance.Reference is not StorageAccountTableEntityArtifactReference<T>)
            return null;

        return new JObject
        {
            ["key"] = instance.Identifier.Identifier,
            ["itemType"] = typeof(T).Name
        };
    }

    /// <summary>
    /// Upserts the referenced entity during artifact setup.
    /// </summary>
    public override async Task Setup(RunContext context, StorageAccountTableEntityArtifactData<T> data, StorageAccountTableEntityArtifactReference<T> reference)
    {
        ITableAdapter tableClient = context.Services.GetAzureComponentFactory()
            .Table.CreateTable(AzureResources.For<StorageAccountConfig>(context, reference.Identifier), reference.GetTableName(context.Variables));
        // The table is the environment's to create, as a blob container is; the artifact writes the entity only.
        try
        {
            await tableClient.UpsertEntityAsync(data.Entity, context.Deadline.Token);
        }
        catch (global::Azure.RequestFailedException exception) when (exception.ErrorCode == "TableNotFound")
        {
            throw MissingStructure.For("Table", reference.GetTableName(context.Variables), reference.Identifier, exception);
        }

        context.Logger.LogInformation($"Table entity {reference.GetPartitionKey(context.Variables)}/{reference.GetRowKey(context.Variables)} upserted.");
    }

    /// <summary>
    /// Deletes the referenced entity during artifact cleanup.
    /// </summary>
    public override async Task Deconstruct(RunContext context, StorageAccountTableEntityArtifactReference<T> reference)
    {
        ITableAdapter tableClient = context.Services.GetAzureComponentFactory()
            .Table.CreateTable(AzureResources.For<StorageAccountConfig>(context, reference.Identifier), reference.GetTableName(context.Variables));
        await tableClient.DeleteEntityAsync(reference.GetPartitionKey(context.Variables), reference.GetRowKey(context.Variables), context.Deadline.Token);

        context.Logger.LogInformation($"Table entity {reference.GetPartitionKey(context.Variables)}/{reference.GetRowKey(context.Variables)} deleted.");
    }

    /// <summary>
    /// Returns a readable string representation of the describer.
    /// </summary>
    /// <returns>A string representation of the describer.</returns>
    public override string ToString() => $"Azure Table Entity<{typeof(T).Name}>";
}
