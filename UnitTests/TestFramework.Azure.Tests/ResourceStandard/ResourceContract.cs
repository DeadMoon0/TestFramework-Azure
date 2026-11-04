using System;
using System.Collections.Generic;
using System.Linq;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.DB.CosmosDb;
using TestFramework.Azure.DB.SqlDatabase;
using TestFramework.Azure.StorageAccount.Blob;
using TestFramework.Azure.StorageAccount.Table;

namespace TestFramework.Azure.Tests.ResourceStandard;

/// <summary>
/// Which operations an Azure resource kind offers, and what they are called - stated once, so a resource
/// cannot quietly grow a different shape from its neighbours.
/// </summary>
/// <remarks>
/// <para>
/// Every kind sits on one axis, and the axis decides which capabilities it must have. A cell is either
/// required or not applicable with its reason written here; there is no "later". What is missing today is
/// listed in <see cref="ResourceStandardGaps"/>, which can only shrink.
/// </para>
/// <para>
/// Member names are not listed per cell: they follow from the kind's stem by one rule
/// (<see cref="MemberPath"/>). A resource that needs a name the rule does not produce has to be placed in
/// <see cref="Extras"/> with its reason, so a second spelling is a decision rather than an accident.
/// </para>
/// </remarks>
internal static class ResourceContract
{
    public static readonly ResourceKind Blob = new("Blob", Axis.Data, "StorageAccount", "containerName", typeof(StorageAccountBlobArtifactData));
    public static readonly ResourceKind Table = new("Table", Axis.Data, "StorageAccount", "tableName", typeof(StorageAccountTableEntityArtifactData<>));
    public static readonly ResourceKind CosmosDb = new("CosmosDb", Axis.Data, "DB", null, typeof(CosmosDbItemArtifactData<>));
    public static readonly ResourceKind SqlDatabase = new("SqlDatabase", Axis.Data, "DB", null, typeof(SqlDatabaseRowArtifactData<>));
    public static readonly ResourceKind ServiceBus = new("ServiceBus", Axis.Messaging);
    public static readonly ResourceKind FunctionApp = new("FunctionApp", Axis.Compute);
    public static readonly ResourceKind LogicApp = new("LogicApp", Axis.Compute);

    // Storage queues are not a kind: the configured queue name was never read by anything, and the queue comes
    // back as a messaging kind only when a consumer needs one.
    public static IReadOnlyList<ResourceKind> Kinds { get; } = [Blob, Table, CosmosDb, SqlDatabase, ServiceBus, FunctionApp, LogicApp];

    public static IReadOnlyList<Capability> CapabilitiesOf(Axis axis) => axis switch
    {
        Axis.Data => [Capability.Reference, Capability.Finder, Capability.Seed, Capability.SetSeed, Capability.ResultHandle, Capability.ValueAccessor, Capability.StoreAccessor, Capability.AppearanceEvent, Capability.Liveness, Capability.AppConfigAddress],
        Axis.Messaging => [Capability.SendTrigger, Capability.ReceiveEvent, Capability.Liveness, Capability.AppConfigAddress],
        Axis.Compute => [Capability.InvokeTrigger, Capability.CompletionEvent, Capability.Liveness, Capability.AppConfigAddress],
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, null),
    };

    /// <summary>Cells that stay empty on purpose, each with the reason it is not a gap.</summary>
    public static IReadOnlyDictionary<(ResourceKind Kind, Capability Capability), string> NotApplicable { get; } =
        new Dictionary<(ResourceKind, Capability), string>
        {
            [(FunctionApp, Capability.CompletionEvent)] =
                "Without Application Insights a Function App run leaves nothing to observe; ManagedFunction covers the non-HTTP case.",
        };

    /// <summary>The one naming rule every cell follows.</summary>
    public static string MemberPath(ResourceKind kind, Capability capability) => capability switch
    {
        Capability.Reference => $"AzureExt.Artifact.{kind.ArtifactGroup}.{kind.Stem}Ref",
        Capability.Finder => $"AzureExt.ArtifactFinder.{kind.ArtifactGroup}.{kind.Stem}Query",
        Capability.Seed => $"run.Add{kind.Stem}Artifact",
        Capability.SetSeed => $"set.Add{kind.Stem}Artifact",
        Capability.ResultHandle => $"run.{kind.Stem}Artifact",
        Capability.ValueAccessor => "handle.Value",
        Capability.StoreAccessor => $"store.Get{kind.Stem}Artifact",
        Capability.AppearanceEvent => $"AzureExt.Event.{kind.Stem}.Appeared",
        Capability.SendTrigger => $"AzureExt.Trigger.{kind.Stem}.Send",
        Capability.ReceiveEvent => $"AzureExt.Event.{kind.Stem}.MessageReceived",
        Capability.InvokeTrigger => $"AzureExt.Trigger.{kind.Stem}.Http",
        Capability.CompletionEvent => $"AzureExt.Event.{kind.Stem}.RunCompleted",
        Capability.Liveness => $"AzureExt.Trigger.IsLive.{kind.Stem}",
        Capability.AppConfigAddress => kind.Axis == Axis.Compute ? $"map.{kind.Stem}BaseUrl" : $"map.{kind.Stem}Connection",
        _ => throw new ArgumentOutOfRangeException(nameof(capability), capability, null),
    };

    /// <summary>Public members the naming rule does not produce, placed here on purpose.</summary>
    public static IReadOnlyDictionary<string, string> Extras { get; } = new Dictionary<string, string>
    {
        ["AzureExt.Trigger.FunctionApp.ManagedFunction"] = "Invokes a non-HTTP function through the host's admin endpoint.",
        ["AzureExt.Event.LogicApp.RunReachedStatus"] = "Waits for a named run status, not only a terminal one.",
        ["handle.Utf8Text"] = "A blob's value read as text.",
        ["handle.Metadata"] = "A blob's metadata, which its value does not carry.",
        ["map.ServiceBusEntityPath"] = "An application names its queues and topics by path, beyond the namespace's address.",
        ["map.ServiceBusSubscriptionName"] = "An application names the subscription it receives from.",
        ["map.CosmosDbDatabaseName"] = "An application names the Cosmos database it uses.",
        ["map.CosmosDbContainerName"] = "An application names the Cosmos container it uses.",
        ["map.SqlDatabaseName"] = "An application names the SQL database it uses.",
        ["map.BlobContainerName"] = "An application names blob containers, units the environment declares.",
        ["map.TableName"] = "An application names tables, units the environment declares.",
    };

    /// <summary>Getter spellings that drifted, and the one name they should share.</summary>
    public static IReadOnlyDictionary<string, string> GetterSpellings { get; } = new Dictionary<string, string>
    {
        ["GetResponseBody"] = "GetBody",
        ["GetResponseHeaders"] = "GetHeaders",
        ["GetStatus"] = "GetRunStatus",
    };

    /// <summary>
    /// Every declared configuration property, and the capability that reads it. A property nobody reads is a
    /// knob that does nothing.
    /// </summary>
    public static IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>> ConfigReaders { get; } =
        new Dictionary<Type, IReadOnlyDictionary<string, string>>
        {
            [typeof(StorageAccountConfig)] = new Dictionary<string, string>
            {
                [nameof(StorageAccountConfig.ConnectionString)] = "every Blob and Table capability",
                [nameof(StorageAccountConfig.BlobContainerName)] = "Blob: the container every blob capability addresses",
                [nameof(StorageAccountConfig.TableName)] = "Table.Liveness: the table the probe creates",
            },
            [typeof(CosmosDbConfig)] = new Dictionary<string, string>
            {
                [nameof(CosmosDbConfig.ConnectionString)] = "every CosmosDb capability",
                [nameof(CosmosDbConfig.DatabaseName)] = "CosmosDb: the database of the addressed container",
                [nameof(CosmosDbConfig.ContainerName)] = "CosmosDb: the addressed container",
                [nameof(CosmosDbConfig.ProvisionedThroughput)] = "CosmosDb: container creation",
                [nameof(CosmosDbConfig.AllowSchemaCreation)] = "CosmosDb: container creation",
            },
            [typeof(SqlDatabaseConfig)] = new Dictionary<string, string>
            {
                [nameof(SqlDatabaseConfig.ConnectionString)] = "every SqlDatabase capability",
                [nameof(SqlDatabaseConfig.DatabaseName)] = "SqlDatabase: the addressed database",
            },
            [typeof(ServiceBusConfig)] = new Dictionary<string, string>
            {
                [nameof(ServiceBusConfig.ConnectionString)] = "every ServiceBus capability",
                [nameof(ServiceBusConfig.QueueName)] = "ServiceBus: the addressed queue",
                [nameof(ServiceBusConfig.TopicName)] = "ServiceBus: the addressed topic",
                [nameof(ServiceBusConfig.SubscriptionName)] = "ServiceBus.ReceiveEvent: the subscription a topic is read through",
                [nameof(ServiceBusConfig.RequiresSession)] = "ServiceBus.ReceiveEvent: session-aware receiving",
            },
            [typeof(FunctionAppConfig)] = new Dictionary<string, string>
            {
                [nameof(FunctionAppConfig.BaseUrl)] = "FunctionApp.InvokeTrigger: where requests go",
                [nameof(FunctionAppConfig.RoutePrefix)] = "FunctionApp.InvokeTrigger: the route under the base URL",
                [nameof(FunctionAppConfig.Code)] = "FunctionApp.InvokeTrigger: the function key",
                [nameof(FunctionAppConfig.AdminCode)] = "FunctionApp.Liveness and ManagedFunction: the admin key",
            },
            [typeof(LogicAppConfig)] = new Dictionary<string, string>
            {
                [nameof(LogicAppConfig.HostingMode)] = "LogicApp: which of Standard and Consumption applies",
                [nameof(LogicAppConfig.WorkflowName)] = "LogicApp.InvokeTrigger: the default workflow",
                [nameof(LogicAppConfig.Standard)] = "LogicApp: Standard hosting settings",
                [nameof(LogicAppConfig.Consumption)] = "LogicApp: Consumption hosting settings",
            },
            [typeof(LogicAppStandardConfig)] = new Dictionary<string, string>
            {
                [nameof(LogicAppStandardConfig.BaseUrl)] = "LogicApp.InvokeTrigger and Liveness on Standard: the app's address",
                [nameof(LogicAppStandardConfig.Code)] = "LogicApp.InvokeTrigger on Standard: the workflow key",
                [nameof(LogicAppStandardConfig.AdminCode)] = "LogicApp management operations on Standard: the admin key",
            },
            [typeof(LogicAppConsumptionConfig)] = new Dictionary<string, string>
            {
                [nameof(LogicAppConsumptionConfig.InvokeUrl)] = "LogicApp.InvokeTrigger on Consumption: the callback URL",
                [nameof(LogicAppConsumptionConfig.WorkflowResourceId)] = "LogicApp management operations on Consumption: the workflow resource",
            },
        };

    public static IEnumerable<(ResourceKind Kind, Capability Capability)> RequiredCells() =>
        Kinds.SelectMany(kind => CapabilitiesOf(kind.Axis).Select(capability => (kind, capability)))
            .Where(cell => !NotApplicable.ContainsKey(cell));
}

internal enum Axis
{
    /// <summary>A test addresses an item: a blob, an entity, a document, a row.</summary>
    Data,

    /// <summary>A test addresses a message on an entity.</summary>
    Messaging,

    /// <summary>A test addresses an invocation or a run.</summary>
    Compute,
}

internal enum Capability
{
    Reference,
    Finder,
    Seed,

    /// <summary>Seeding one member of an artifact set, with the same parameters as seeding a run.</summary>
    SetSeed,
    ResultHandle,
    ValueAccessor,

    /// <summary>How a custom step reads the artifact from the run's store.</summary>
    StoreAccessor,
    AppearanceEvent,
    SendTrigger,
    ReceiveEvent,
    InvokeTrigger,
    CompletionEvent,
    Liveness,

    /// <summary>The kind's address in an application's settings, as an app config map pattern.</summary>
    AppConfigAddress,
}

/// <param name="Stem">The one name the kind goes by in every member.</param>
/// <param name="ArtifactGroup">The <c>AzureExt.Artifact</c> group a data kind's references and finders sit in.</param>
/// <param name="UnitParameter">
/// For a kind whose identifier names an account, the parameter that names the unit inside it per call.
/// Cosmos DB and Service Bus have none on purpose: their identifier names one container or one entity, which
/// carries its model type or its topology.
/// </param>
/// <param name="ArtifactData">The artifact data type a data kind's result handle wraps.</param>
internal sealed record ResourceKind(string Stem, Axis Axis, string? ArtifactGroup = null, string? UnitParameter = null, Type? ArtifactData = null)
{
    public override string ToString() => Stem;
}
