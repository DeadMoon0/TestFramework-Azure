using TestFramework.Core.Steps;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TestFramework.Azure.Configuration;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.Runtime;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Logging;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.DB.CosmosDb;

/// <summary>
/// Finds Cosmos DB artifacts by executing a query against the configured container.
/// </summary>
/// <typeparam name="TItem">The item type returned by the query.</typeparam>
/// <param name="dbIdentifier">The Cosmos container identifier.</param>
/// <param name="query">The query definition variable.</param>
public class CosmosDbItemArtifactQueryFinder<TItem>(CosmosDbIdentifier dbIdentifier, VariableReference<QueryDefinition> query) : ArtifactFinder<CosmosDbItemArtifactDescriber<TItem>, CosmosDbItemArtifactData<TItem>, CosmosDbItemArtifactReference<TItem>>
{
    /// <summary>
    /// Finds the first matching Cosmos item.
    /// </summary>
    public override async Task<ArtifactFinderResult?> FindAsync(RunContext context)
    {
        ICosmosContainerAdapter container = context.Services.GetAzureComponentFactory()
            .Cosmos.CreateContainer(AzureResources.For<CosmosDbConfig>(context, dbIdentifier));

        bool found = false;
        TItem? data = default;
        await foreach (TItem item in container.QueryItemsAsync<TItem>(query.GetRequiredValue(context.Variables), context.Deadline.Token))
        {
            data = item;
            found = true;
            break;
        }
        if (!found) return null;

        ICosmosDbIdentifierResolver resolver = context.Services.GetService<ICosmosDbIdentifierResolver>() ?? new DefaultCosmosDbIdentifierResolver();
        return new ArtifactFinderResult(new CosmosDbItemArtifactReference<TItem>(dbIdentifier, resolver.ResolvePartitionKey(data), resolver.ResolveId(data)));
    }

    /// <inheritdoc />
    public override void DeclareIO(StepIOContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        contract.Input(query);
    }

    /// <summary>
    /// Finds all matching Cosmos items.
    /// </summary>
    public override async Task<ArtifactFinderResultMulti> FindMultiAsync(RunContext context)
    {
        ICosmosContainerAdapter container = context.Services.GetAzureComponentFactory()
            .Cosmos.CreateContainer(AzureResources.For<CosmosDbConfig>(context, dbIdentifier));

        ICosmosDbIdentifierResolver resolver = context.Services.GetService<ICosmosDbIdentifierResolver>() ?? new DefaultCosmosDbIdentifierResolver();

        List<ArtifactFinderResult> data = [];
        await foreach (TItem item in container.QueryItemsAsync<TItem>(query.GetRequiredValue(context.Variables), context.Deadline.Token))
        {
            data.Add(new ArtifactFinderResult(new CosmosDbItemArtifactReference<TItem>(dbIdentifier, resolver.ResolvePartitionKey(item), resolver.ResolveId(item))));
        }

        return new ArtifactFinderResultMulti([.. data]);
    }
}