using System.Collections.Generic;
using System.Linq;
using TestFramework.Azure.Configuration;
using TestFramework.Core.Environment.Graph;

namespace TestFramework.Azure.Tests;

/// <summary>
/// An application's Azure settings described in Azure's words: connections, entity paths, subscriptions and
/// containers land on the resource values the kinds define.
/// </summary>
public sealed class AzureAppConfigTests
{
    private sealed class OrdersMap : AppConfigMap
    {
        protected override void Map(AppConfigMapBuilder map) => map
            .ServiceBusConnection("ServiceBus:Connections:{name}:ConnectionString", match => $"bus-{match["name"]}")
            .ServiceBusEntityPath("ServiceBus:Entities:{entity}:EntityPath", match => match["entity"] == "Errors"
                ? AzureServiceBusEntity.Queue(match["entity"])
                : AzureServiceBusEntity.Topic(match["entity"]))
            .ServiceBusSubscriptionName("ServiceBus:Entities:{entity}:SubscriptionName", match => match["entity"])
            .BlobConnection("Storage:ConnectionString", _ => "files")
            .BlobContainerName("Storage:Containers:{name}", match => ("files", match["name"].ToLowerInvariant()))
            .CosmosDbConnection("Rules:ConnectionString", _ => "rules")
            .CosmosDbDatabaseName("Rules:Database", _ => "rules")
            .CosmosDbContainerName("Rules:Container", _ => "rules")
            .SqlDatabaseConnection("Partners:ConnectionString", _ => "partners")
            .FunctionAppBaseUrl("Pricing:BaseUrl", _ => "pricing");
    }

    private static AppSettings DeployedSettings() => AppSettings.From(new Dictionary<string, string>
    {
        ["ServiceBus:Connections:Default:ConnectionString"] = "Endpoint=sb://prod/",
        ["ServiceBus:Entities:Orders:EntityPath"] = "prod-orders",
        ["ServiceBus:Entities:Orders:SubscriptionName"] = "billing",
        ["ServiceBus:Entities:Errors:EntityPath"] = "prod-errors",
        ["Storage:ConnectionString"] = "UseDevelopmentStorage=true",
        ["Storage:Containers:Archive"] = "prod-archive",
        ["Rules:ConnectionString"] = "AccountEndpoint=https://rules/",
        ["Rules:Database"] = "rules-db",
        ["Rules:Container"] = "rules-container",
        ["Partners:ConnectionString"] = "Server=prod",
        ["Pricing:BaseUrl"] = "https://pricing.prod/",
    }, "orders.settings.json");

    [Fact]
    public void A_deployed_applications_entities_are_read_as_the_queues_and_topics_they_are()
    {
        IReadOnlyList<DeclaredResource> declared = new OrdersMap().Bind(DeployedSettings()).Declarations();

        DeclaredResource orders = declared.Single(resource => resource.Identifier == "Orders");
        Assert.Equal("prod-orders", orders.Values[new ValueKey(AzureResourceKinds.TopicNameValue)]);
        Assert.Equal("billing", orders.Values[new ValueKey(AzureResourceKinds.SubscriptionNameValue)]);

        DeclaredResource errors = declared.Single(resource => resource.Identifier == "Errors");
        Assert.Equal("prod-errors", errors.Values[new ValueKey(AzureResourceKinds.QueueNameValue)]);
    }

    [Fact]
    public void Every_address_lands_on_its_kinds_connection_value()
    {
        IReadOnlyList<DeclaredResource> declared = new OrdersMap().Bind(DeployedSettings()).Declarations();

        Assert.Equal(AzureResourceKinds.ServiceBus, declared.Single(resource => resource.Identifier == "bus-Default").Kind.Name);
        Assert.Equal(AzureResourceKinds.StorageAccount, declared.Single(resource => resource.Identifier == "files").Kind.Name);
        Assert.Equal(AzureResourceKinds.CosmosDb, declared.Single(resource => resource.Identifier == "rules").Kind.Name);
        Assert.Equal(AzureResourceKinds.SqlDatabase, declared.Single(resource => resource.Identifier == "partners").Kind.Name);
        Assert.Equal(AzureResourceKinds.FunctionApp, declared.Single(resource => resource.Identifier == "pricing").Kind.Name);
    }

    [Fact]
    public void A_container_is_handed_the_declared_blob_container_not_the_deployed_one()
    {
        IReadOnlyDictionary<string, string> rendered = new OrdersMap().Bind(DeployedSettings()).Render(value => $"env:{value}");

        Assert.Equal("archive", rendered["Storage:Containers:Archive"]);
        Assert.Equal("env:azure.servicebus/Orders:TopicName", rendered["ServiceBus:Entities:Orders:EntityPath"]);
    }
}
