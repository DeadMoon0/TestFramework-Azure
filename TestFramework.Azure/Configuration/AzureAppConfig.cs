using System;
using TestFramework.Core.Environment.Graph;

namespace TestFramework.Azure.Configuration;

/// <summary>
/// The Azure resources an application's settings name, as patterns of an <see cref="AppConfigMap"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each pattern is a settings key of the application whose placeholders select the resource: in
/// <c>ServiceBus:Connections:{name}:ConnectionString</c>, the selector receives the match and returns the identifier
/// the connection belongs to. The value names come from the kinds, so a map never spells one by hand.
/// </para>
/// <para>
/// Every kind has its address - <c>{Kind}Connection</c>, or <c>{Kind}BaseUrl</c> for an application - and the kinds
/// whose application settings name more than the address have a pattern for each: entity paths, subscriptions,
/// database and container names.
/// </para>
/// </remarks>
public static class AzureAppConfig
{
    /// <summary>A storage account's connection string, for blobs.</summary>
    public static AppConfigMapBuilder BlobConnection(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.StorageAccountKind, ValueNames.ConnectionString, identifier));

    /// <summary>A storage account's connection string, for tables.</summary>
    public static AppConfigMapBuilder TableConnection(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.StorageAccountKind, ValueNames.ConnectionString, identifier));

    /// <summary>A Cosmos DB account's connection string.</summary>
    public static AppConfigMapBuilder CosmosDbConnection(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.CosmosDbKind, ValueNames.ConnectionString, identifier));

    /// <summary>A SQL database's connection string.</summary>
    public static AppConfigMapBuilder SqlDatabaseConnection(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.SqlDatabaseKind, ValueNames.ConnectionString, identifier));

    /// <summary>A Service Bus namespace's connection string.</summary>
    public static AppConfigMapBuilder ServiceBusConnection(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.ServiceBusKind, ValueNames.ConnectionString, identifier));

    /// <summary>A Function App's base address, for an application that calls it.</summary>
    public static AppConfigMapBuilder FunctionAppBaseUrl(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.FunctionAppKind, ValueNames.BaseUrl, identifier));

    /// <summary>A Logic App's base address, for an application that calls it.</summary>
    public static AppConfigMapBuilder LogicAppBaseUrl(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.LogicAppKind, ValueNames.BaseUrl, identifier));

    /// <summary>
    /// The path of a Service Bus entity - a queue or a topic, which the selector says, since the application's key
    /// usually does not.
    /// </summary>
    public static AppConfigMapBuilder ServiceBusEntityPath(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, AzureServiceBusEntity> entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return map.Value(pattern, match => entity(match).Target);
    }

    /// <summary>The subscription a Service Bus identifier receives from.</summary>
    public static AppConfigMapBuilder ServiceBusSubscriptionName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.ServiceBusKind, AzureResourceKinds.SubscriptionNameValue, identifier));

    /// <summary>The database of a Cosmos DB identifier.</summary>
    public static AppConfigMapBuilder CosmosDbDatabaseName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.CosmosDbKind, AzureResourceKinds.DatabaseNameValue, identifier));

    /// <summary>The container of a Cosmos DB identifier.</summary>
    public static AppConfigMapBuilder CosmosDbContainerName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.CosmosDbKind, AzureResourceKinds.ContainerNameValue, identifier));

    /// <summary>The database of a SQL identifier.</summary>
    public static AppConfigMapBuilder SqlDatabaseName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, string> identifier)
        => map.Value(pattern, Target(AzureResourceKinds.SqlDatabaseKind, AzureResourceKinds.DatabaseNameValue, identifier));

    /// <summary>
    /// A blob container of a storage account: a unit the environment declares, named by the selector as the
    /// environment declares it.
    /// </summary>
    public static AppConfigMapBuilder BlobContainerName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, (string Identifier, string Name)> container)
        => map.Unit(pattern, Unit(UnitKinds.BlobContainer, container));

    /// <summary>
    /// A table of a storage account: a unit the environment declares, named by the selector as the environment
    /// declares it.
    /// </summary>
    public static AppConfigMapBuilder TableName(this AppConfigMapBuilder map, string pattern, Func<AppConfigMatch, (string Identifier, string Name)> table)
        => map.Unit(pattern, Unit(UnitKinds.Table, table));

    /// <summary>The unit kinds a storage account has, as <see cref="AppConfigUnit.UnitKind"/> names them.</summary>
    public static class UnitKinds
    {
        /// <summary>A blob container.</summary>
        public const string BlobContainer = "BlobContainer";

        /// <summary>A table.</summary>
        public const string Table = "Table";
    }

    private static Func<AppConfigMatch, AppConfigTarget> Target(ResourceKind kind, string valueName, Func<AppConfigMatch, string> identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        return match => AppConfigTarget.Of(kind, valueName, identifier(match));
    }

    private static Func<AppConfigMatch, AppConfigUnit> Unit(string unitKind, Func<AppConfigMatch, (string Identifier, string Name)> unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return match =>
        {
            (string identifier, string name) = unit(match);
            return new AppConfigUnit { Kind = AzureResourceKinds.StorageAccountKind, Identifier = identifier, UnitKind = unitKind, Name = name };
        };
    }
}

/// <summary>
/// A Service Bus entity an application names by path: a queue or a topic of one identifier.
/// </summary>
public sealed class AzureServiceBusEntity
{
    private AzureServiceBusEntity(AppConfigTarget target) => Target = target;

    internal AppConfigTarget Target { get; }

    /// <summary>The queue of a Service Bus identifier.</summary>
    /// <param name="identifier">The identifier.</param>
    public static AzureServiceBusEntity Queue(string identifier)
        => new(AppConfigTarget.Of(AzureResourceKinds.ServiceBusKind, AzureResourceKinds.QueueNameValue, identifier));

    /// <summary>The topic of a Service Bus identifier.</summary>
    /// <param name="identifier">The identifier.</param>
    public static AzureServiceBusEntity Topic(string identifier)
        => new(AppConfigTarget.Of(AzureResourceKinds.ServiceBusKind, AzureResourceKinds.TopicNameValue, identifier));
}
