using System;
using System.Linq;
using Azure.Data.Tables;
using Microsoft.Azure.Cosmos;
using TestFramework.Azure.DB.CosmosDb;
using TestFramework.Azure.DB.SqlDatabase;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.StorageAccount.Blob;
using TestFramework.Azure.StorageAccount.Table;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Variables;
using Xunit;

namespace TestFramework.Azure.Tests;

/// <summary>
/// Every Azure query finder declares the variables its query reads, so the find step is planned with them.
/// </summary>
public sealed class FinderInputTests
{
    private static (string Key, Type? Type)[] Declared(ArtifactFinderGeneric finder)
    {
        StepIOContract contract = new();
        finder.DeclareIO(contract);
        return [.. contract.Inputs.Select(input => (input.Key, input.DeclaredType))];
    }

    [Fact]
    public void ACosmosQueryFinderDeclaresItsQuery()
        => Assert.Equal(
            [("query", typeof(QueryDefinition))],
            Declared(new CosmosDbItemArtifactQueryFinder<Item>(new CosmosDbIdentifier("cosmos"), Var.Ref<QueryDefinition>("query"))));

    [Fact]
    public void ASqlQueryFinderDeclaresItsQuery()
        => Assert.Equal(
            [("query", typeof(Func<IQueryable<Item>, IQueryable<Item>>))],
            Declared(new SqlDatabaseRowArtifactQueryFinder<Item>(new SqlDatabaseIdentifier("sql"), Var.Ref<Func<IQueryable<Item>, IQueryable<Item>>>("query"))));

    [Fact]
    public void ABlobQueryFinderDeclaresItsContainerAndPrefix()
        => Assert.Equal(
            [("container", typeof(string)), ("prefix", typeof(string))],
            Declared(new StorageAccountBlobArtifactQueryFinder(new StorageAccountIdentifier("storage"), Var.Ref<string>("container"), Var.Ref<string>("prefix"))));

    [Fact]
    public void ABlobQueryFinderOnTheDefaultContainerDeclaresOnlyItsPrefix()
        => Assert.Equal(
            [("prefix", typeof(string))],
            Declared(new StorageAccountBlobArtifactQueryFinder(new StorageAccountIdentifier("storage"), null, Var.Ref<string>("prefix"))));

    [Fact]
    public void ATableQueryFinderDeclaresItsTableAndFilter()
        => Assert.Equal(
            [("table", typeof(string)), ("filter", typeof(string))],
            Declared(new StorageAccountTableEntityArtifactQueryFinder<TableEntity>(new StorageAccountIdentifier("storage"), Var.Ref<string>("table"), Var.Ref<string>("filter"))));

    [Fact]
    public void AFinderOfConstantsDeclaresNothing()
        => Assert.Empty(Declared(new StorageAccountBlobArtifactQueryFinder(new StorageAccountIdentifier("storage"), Var.Const("slips"), Var.Const("in/"))));

    private sealed class Item;
}
