using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Data.Tables;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using TestFramework.Azure.Configuration;
using TestFramework.Azure.Extensions;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.DB.CosmosDb;
using TestFramework.Azure.DB.SqlDatabase;
using TestFramework.Azure.Exceptions;
using TestFramework.Azure.FunctionApp;
using TestFramework.Azure.FunctionApp.Results;
using TestFramework.Azure.FunctionApp.Trigger;
using TestFramework.Azure.FunctionApp.TriggerConfigs;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.LogicApp;
using TestFramework.Azure.Runtime;
using TestFramework.Azure.ServiceBus;
using TestFramework.Azure.StorageAccount.Blob;
using TestFramework.Azure.StorageAccount.Table;
using TestFramework.Config;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Debugger;
using TestFramework.Core.Exceptions;
using TestFramework.Core.Logging;
using TestFramework.Core.Steps;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Timelines;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.Tests;

public class AzureConfigurationTests
{
    [Fact]
    public void IdentifierRecords_RoundTripAsStrings()
    {
        AssertIdentifierRoundTrip("logic", value => (LogicAppIdentifier)value, id => (string)id);
        AssertIdentifierRoundTrip("func", value => (FunctionAppIdentifier)value, id => (string)id);
        AssertIdentifierRoundTrip("storage", value => (StorageAccountIdentifier)value, id => (string)id);
        AssertIdentifierRoundTrip("cosmos", value => (CosmosDbIdentifier)value, id => (string)id);
        AssertIdentifierRoundTrip("bus", value => (ServiceBusIdentifier)value, id => (string)id);
        AssertIdentifierRoundTrip("sql", value => (SqlDatabaseIdentifier)value, id => (string)id);
    }

    [Fact]
    public void DefaultConfigProvider_LoadsIdentifiersAndTypedValues()
    {
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["LogicApp:workflow:HostingMode"] = "Consumption",
            ["LogicApp:workflow:WorkflowName"] = "OrderProcessor",
            ["LogicApp:workflow:Standard:BaseUrl"] = "https://logic.test",
            ["LogicApp:workflow:Standard:Code"] = "logic-secret",
            ["LogicApp:workflow:Consumption:InvokeUrl"] = "https://logic-consumption.test/invoke?sig=abc",
            ["LogicApp:workflow:Consumption:WorkflowResourceId"] = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
            ["ServiceBus:orders:ConnectionString"] = "Endpoint=sb://orders/",
            ["ServiceBus:orders:QueueName"] = "orders",
            ["ServiceBus:orders:RequiresSession"] = "true",
            ["FunctionApp:notify:BaseUrl"] = "https://example.test",
            ["FunctionApp:notify:Code"] = "secret",
        });

        DefaultConfigProvider provider = new();
    LogicAppConfig logicAppConfig = provider.LoadLogicAppConfig(configuration, "workflow");
        ServiceBusConfig busConfig = provider.LoadServiceBusConfig(configuration, "orders");
        FunctionAppConfig functionAppConfig = provider.LoadFunctionAppConfig(configuration, "notify");
        CosmosDbConfig cosmosConfig = provider.LoadCosmosDbConfig(BuildConfiguration(new Dictionary<string, string?>
        {
            ["CosmosDb:cosmos:ConnectionString"] = "AccountEndpoint=https://cosmos.test/",
            ["CosmosDb:cosmos:DatabaseName"] = "db",
            ["CosmosDb:cosmos:ContainerName"] = "items",
        }), "cosmos");

        Assert.Equal(new[] { "workflow" }, provider.LoadAllLogicAppIdentifier(configuration));
        Assert.Equal(new[] { "orders" }, provider.LoadAllServiceBusIdentifier(configuration));
        Assert.Equal(new[] { "notify" }, provider.LoadAllFunctionAppIdentifier(configuration));
        Assert.Equal("https://logic.test", logicAppConfig.Standard.BaseUrl);
        Assert.Equal(LogicAppHostingMode.Consumption, logicAppConfig.HostingMode);
        Assert.Equal("OrderProcessor", logicAppConfig.WorkflowName);
        Assert.Equal("logic-secret", logicAppConfig.Standard.Code);
        Assert.Equal("https://logic-consumption.test/invoke?sig=abc", logicAppConfig.Consumption.InvokeUrl);
        Assert.Equal("/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor", logicAppConfig.Consumption.WorkflowResourceId);
        Assert.Equal("Endpoint=sb://orders/", busConfig.ConnectionString);
        Assert.Equal("orders", busConfig.EntityName);
        Assert.True(busConfig.RequiresSession);
        Assert.Equal("https://example.test", functionAppConfig.BaseUrl);
        Assert.Equal("secret", functionAppConfig.Code);
        Assert.Equal("items", cosmosConfig.ContainerName);
    }

    [Fact]
    public void AServiceBusEntryNamingAQueueAndATopic_IsRefusedByEitherReader()
    {
        // With both set, the receive mode said queue while the receiver was built for the topic with no subscription,
        // and the wait failed with a bare SDK ArgumentException.
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["ServiceBus:orders:ConnectionString"] = "Endpoint=sb://orders/",
            ["ServiceBus:orders:QueueName"] = "orders",
            ["ServiceBus:orders:TopicName"] = "order-events",
        });

        FrameworkConfigurationException fromTheFile = Assert.Throws<FrameworkConfigurationException>(
            () => new DefaultConfigProvider().LoadServiceBusConfig(configuration, "orders"));
        Assert.Contains("names both a queue ('orders') and a topic ('order-events')", fromTheFile.Message, StringComparison.Ordinal);

        // A record built in code reaches a run through the shape, which refuses it the same way.
        ServiceBusShape shape = new(new DefaultConfigProvider());
        IReadOnlyDictionary<string, string> values = shape.Values(new ServiceBusConfig { ConnectionString = "Endpoint=sb://orders/", QueueName = "orders", TopicName = "order-events" }, "orders")
            .GroupBy(pair => pair.Key.ValueName).ToDictionary(group => group.Key, group => group.First().Value);
        Assert.Throws<FrameworkConfigurationException>(() => shape.Read(values, "orders"));
    }

    [Fact]
    public void AMissingEntry_IsNamedAsMissingRatherThanAsOneMissingSetting()
    {
        DefaultConfigProvider provider = new();

        FrameworkConfigurationException exception = Assert.Throws<FrameworkConfigurationException>(
            () => provider.LoadServiceBusConfig(BuildConfiguration([]), "orders"));

        Assert.Contains("there is no 'ServiceBus:orders' entry", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("StorageAccount", "TableContainerName", "TableName")]
    [InlineData("ServiceBus", "RequiredSession", "RequiresSession")]
    public void ASettingSpelledByItsOldName_IsRefused_NamingTheEntryAndTheNewName(string section, string oldName, string newName)
    {
        // Read as it is, the entry would load as if the setting were absent. There is no bridge from the old name.
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            [$"{section}:main:ConnectionString"] = "UseDevelopmentStorage=true",
            [$"{section}:main:{(section == "ServiceBus" ? "QueueName" : "TableName")}"] = "orders",
            [$"{section}:main:{oldName}"] = "true",
        });
        DefaultConfigProvider provider = new();

        FrameworkConfigurationException exception = Assert.Throws<FrameworkConfigurationException>(() => section == "ServiceBus"
            ? provider.LoadServiceBusConfig(configuration, "main")
            : provider.LoadStorageAccountConfig(configuration, "main"));

        Assert.Contains($"'{section}:main:{oldName}'", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{newName}'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("QueueName")]
    [InlineData("QueueContainerName")]
    public void A_storage_entry_naming_a_queue_is_refused_because_nothing_reads_it(string setting)
    {
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["StorageAccount:main:ConnectionString"] = "UseDevelopmentStorage=true",
            [$"StorageAccount:main:{setting}"] = "orders",
        });

        FrameworkConfigurationException exception = Assert.Throws<FrameworkConfigurationException>(
            () => new DefaultConfigProvider().LoadStorageAccountConfig(configuration, "main"));

        Assert.Contains($"'StorageAccount:main:{setting}' is not read by anything", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntrySpelledWithTheNewNames_Loads()
    {
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["StorageAccount:main:ConnectionString"] = "UseDevelopmentStorage=true",
            ["StorageAccount:main:TableName"] = "audit",
            ["ServiceBus:main:ConnectionString"] = "Endpoint=sb://orders/",
            ["ServiceBus:main:QueueName"] = "orders",
            ["ServiceBus:main:RequiresSession"] = "true",
        });
        DefaultConfigProvider provider = new();

        StorageAccountConfig storage = provider.LoadStorageAccountConfig(configuration, "main");
        ServiceBusConfig bus = provider.LoadServiceBusConfig(configuration, "main");

        Assert.Equal("audit", storage.TableName);
        Assert.True(bus.RequiresSession);
    }

    [Fact]
    public void AnEmptyRequiredSetting_IsRefusedLikeAnAbsentOne()
    {
        DefaultConfigProvider provider = new();

        FrameworkConfigurationException exception = Assert.Throws<FrameworkConfigurationException>(
            () => provider.LoadSqlDatabaseConfig(BuildConfiguration(new Dictionary<string, string?> { ["SqlDatabase:main:ConnectionString"] = "", ["SqlDatabase:main:DatabaseName"] = "db" }), "main"));

        Assert.Contains("ConnectionString' is missing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultConfigProvider_ThrowsWhenRequiredFieldIsMissing()
    {
        IConfiguration configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["FunctionApp:notify:Code"] = "secret",
        });

        DefaultConfigProvider provider = new();

        FrameworkConfigurationException exception = Assert.Throws<FrameworkConfigurationException>(() => provider.LoadFunctionAppConfig(configuration, "notify"));

        // The full path, so the entry to open is named, and the shape to write.
        Assert.Contains("'FunctionApp:notify:BaseUrl' is missing", exception.Message, StringComparison.Ordinal);
        Assert.Contains(exception.RecoverySteps, step => step.Contains("\"FunctionApp\": { \"notify\": { \"BaseUrl\"", StringComparison.Ordinal));
    }

    /// <summary>
    /// Every section the loader reads reaches a run, and comes back as the package's own record.
    /// </summary>
    /// <remarks>
    /// This used to resolve six typed stores and read them. The stores are gone - they were filled and never
    /// read - so the case asks the only question that was ever behind it: having loaded, can a run answer for
    /// each of these? That is the stronger assertion, because it goes down the whole road the framework uses
    /// rather than stopping at the container.
    /// </remarks>
    [Fact]
    public void ConfigLoader_LoadAllConfigs_LetsARunAnswerForEverySection()
    {
        ServiceCollection services = new();
        ConfigLoader loader = new(new StubConfigProvider());

        loader.RegisterShapes(services);

        // The run's own configuration, which is the only one a shape reads.
        services.AddSingleton(BuildConfiguration(new Dictionary<string, string?>()));

        using ServiceProvider provider = services.BuildServiceProvider();
        RunContext run = RunContext.Detached(provider);

        Assert.Equal("https://logic.test", run.Configured<LogicAppConfig>("logic-app").Standard.BaseUrl);
        Assert.Equal("OrderProcessor", run.Configured<LogicAppConfig>("logic-app").WorkflowName);
        Assert.Equal("https://functions.test", run.Configured<FunctionAppConfig>("func").BaseUrl);
        Assert.Equal("db", run.Configured<CosmosDbConfig>("cosmos").DatabaseName);
        Assert.Equal("queue", run.Configured<ServiceBusConfig>("bus").EntityName);
        Assert.Equal("blob", run.Configured<StorageAccountConfig>("storage").BlobContainerNameRequired);
        Assert.Equal("main", run.Configured<SqlDatabaseConfig>("sql").DatabaseName);
    }

    [Fact]
    public void DefaultConfigExporter_ExportsSectionShapedKeys()
    {
        DefaultConfigExporter exporter = new();

        IReadOnlyDictionary<string, string> logicApp = exporter.ExportLogicAppConfig("logic", new LogicAppConfig
        {
            HostingMode = LogicAppHostingMode.Consumption,
            WorkflowName = "OrderProcessor",
            Standard = new LogicAppStandardConfig
            {
                BaseUrl = "https://logic.test",
                Code = "runtime-code",
                AdminCode = "admin-code",
            },
            Consumption = new LogicAppConsumptionConfig
            {
                InvokeUrl = "https://logic-consumption.test/invoke?sig=abc",
                WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
            },
        });

        IReadOnlyDictionary<string, string> cosmos = exporter.ExportCosmosDbConfig("cosmos", new CosmosDbConfig
        {
            ConnectionString = "AccountEndpoint=https://cosmos.test/",
            DatabaseName = "db",
            ContainerName = "items",
        });
        IReadOnlyDictionary<string, string> serviceBus = exporter.ExportServiceBusConfig("bus", new ServiceBusConfig
        {
            ConnectionString = "Endpoint=sb://localhost/;UseDevelopmentEmulator=true;",
            QueueName = null,
            TopicName = "orders",
            SubscriptionName = "Default",
            RequiresSession = false,
        });

        Assert.Equal("https://logic.test", logicApp["LogicApp:logic:Standard:BaseUrl"]);
        Assert.Equal("Consumption", logicApp["LogicApp:logic:HostingMode"]);
        Assert.Equal("OrderProcessor", logicApp["LogicApp:logic:WorkflowName"]);
        Assert.Equal("runtime-code", logicApp["LogicApp:logic:Standard:Code"]);
        Assert.Equal("admin-code", logicApp["LogicApp:logic:Standard:AdminCode"]);
        Assert.Equal("https://logic-consumption.test/invoke?sig=abc", logicApp["LogicApp:logic:Consumption:InvokeUrl"]);
        Assert.Equal("/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor", logicApp["LogicApp:logic:Consumption:WorkflowResourceId"]);
        Assert.Equal("AccountEndpoint=https://cosmos.test/", cosmos["CosmosDb:cosmos:ConnectionString"]);
        Assert.Equal("db", cosmos["CosmosDb:cosmos:DatabaseName"]);
        Assert.Equal("items", cosmos["CosmosDb:cosmos:ContainerName"]);
        Assert.Equal("Endpoint=sb://localhost/;UseDevelopmentEmulator=true;", serviceBus["ServiceBus:bus:ConnectionString"]);
        Assert.Equal("orders", serviceBus["ServiceBus:bus:TopicName"]);
        Assert.Equal("Default", serviceBus["ServiceBus:bus:SubscriptionName"]);
        Assert.Equal(bool.FalseString, serviceBus["ServiceBus:bus:RequiresSession"]);
    }

    [Fact]
    public async Task ServiceBusSendTrigger_UsesUnifiedFactoryAndAssignsSessionId()
    {
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = true,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender) });
        });

        ServiceBusMessage message = new("payload");
        ServiceBusSendTrigger trigger = new("bus", Var.Const(message));

        ServiceBusSentMessageContext? result = await trigger.Execute(runtime.Context);

        Assert.False(string.IsNullOrWhiteSpace(sender.MessageSent!.SessionId));
        Assert.Equal(sender.MessageSent.SessionId, result!.Message.SessionId);
    }

    [Fact]
    public async Task SendingAMessage_LeavesTheCallersMessageAsItWas()
    {
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = true,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender) });
        });

        ServiceBusMessage message = new("payload") { MessageId = "order-42", Subject = "orders" };
        message.ApplicationProperties["tenant"] = "north";

        await new ServiceBusSendTrigger("bus", Var.Const(message)).Execute(runtime.Context);

        Assert.Null(message.SessionId);
        Assert.NotSame(message, sender.MessageSent);
        Assert.Equal("order-42", sender.MessageSent!.MessageId);
        Assert.Equal("orders", sender.MessageSent.Subject);
        Assert.Equal("north", sender.MessageSent.ApplicationProperties["tenant"]);
        Assert.Equal("payload", sender.MessageSent.Body.ToString());
    }

    [Fact]
    public async Task AFinishedRunsRecordOfTheSentMessage_DoesNotFollowLaterChanges()
    {
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender) });
        });

        byte[] payload = Encoding.UTF8.GetBytes("payload");
        ServiceBusMessage message = new(new BinaryData(payload)) { MessageId = "order-42" };
        message.ApplicationProperties["tenant"] = "north";

        ServiceBusSentMessageContext? result = await new ServiceBusSendTrigger("bus", Var.Const(message)).Execute(runtime.Context);

        payload[0] = (byte)'X';
        message.MessageId = "changed";
        message.ApplicationProperties["tenant"] = "south";
        sender.MessageSent!.MessageId = "changed too";
        sender.MessageSent.ApplicationProperties["tenant"] = "west";

        Assert.Equal("order-42", result!.Message.MessageId);
        Assert.Equal("north", result.Message.ApplicationProperties["tenant"]);
        Assert.Equal("payload", result.Message.Body!.ToString());
    }

    [Fact]
    public async Task ServiceBusClient_IsSharedAndSurvivesPerOperationDisposal()
    {
        // Regression guard: the ServiceBusClient is cached and shared, so a per-operation sender or
        // pump must never dispose it. If it does, the second Service Bus step of a run gets an
        // ObjectDisposedException out of CreateSender/CreateProcessor.
        await using AzureClientCache clientCache = new();

        ServiceBusConfig config = new()
        {
            ConnectionString = "Endpoint=sb://localhost/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=U0FTX0tFWV9WQUxVRQ==;UseDevelopmentEmulator=true;",
            QueueName = "orders",
            TopicName = null,
            SubscriptionName = null,
            RequiresSession = false,
        };

        // Through the resolver, because that is now the only way to obtain what a factory takes - and it
        // resolves to exactly this declaration, since nothing in a detached context published anything.
        ServiceCollection services = new();
        services.Declare("orders", config);
        await using ServiceProvider provider = services.BuildServiceProvider();
        DefaultAzureComponentFactory factory = new(provider, clientCache);
        Resolved<ServiceBusConfig> serviceBus = AzureResources.For<ServiceBusConfig>(RunContext.Detached(provider), "orders");

        Exception? failure = await Record.ExceptionAsync(async () =>
        {
            IServiceBusSenderAdapter firstSender = factory.ServiceBus.CreateSender(serviceBus);
            await firstSender.DisposeAsync();

            IServiceBusSenderAdapter secondSender = factory.ServiceBus.CreateSender(serviceBus);
            await secondSender.DisposeAsync();

            IServiceBusMessagePump firstPump = factory.ServiceBus.CreateMessagePump(serviceBus, null);
            await firstPump.DisposeAsync();

            IServiceBusMessagePump secondPump = factory.ServiceBus.CreateMessagePump(serviceBus, null);
            await secondPump.DisposeAsync();
        });

        Assert.Null(failure);
    }

    [Fact]
    public async Task TwoServiceBusSendSteps_RunInOneTimeline()
    {
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender) });
        });

        ServiceBusMessage first = new("first") { MessageId = "first" };
        ServiceBusMessage second = new("second") { MessageId = "second" };

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.ServiceBus.Send("bus", Var.Const(first)))
            .Label("send-first")
            .Trigger(AzureExt.Trigger.ServiceBus.Send("bus", Var.Const(second)))
            .Label("send-second")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.Equal(["first", "second"], sender.MessagesSent.ConvertAll(message => message.MessageId));
            });
    }

    [Fact]
    public async Task ServiceBusSendTrigger_BindsUsefulOutputs_IntoTimelineVariables()
    {
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = true,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender) });
        });

        ServiceBusMessage message = new("payload")
        {
            MessageId = "message-123",
            CorrelationId = "correlation-123",
            Subject = "subject-123",
            ContentType = "text/plain",
            ReplyTo = "reply-queue",
            ReplyToSessionId = "reply-session-123",
            ScheduledEnqueueTime = new DateTimeOffset(2026, 05, 26, 12, 30, 00, TimeSpan.Zero),
            To = "orders",
        };
        message.ApplicationProperties["tenant"] = "tenant-123";
        message.ApplicationProperties["attempt"] = 2;

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.ServiceBus.Send("bus", Var.Const(message)))
            .Label("send")
            .GetMessage("sentMessage")
            .GetMessageId("sentMessageId")
            .GetCorrelationId("sentCorrelationId")
            .GetBody("sentBody")
            .GetSessionId("sentSessionId")
            .GetSubject("sentSubject")
            .GetContentType("sentContentType")
            .GetReplyTo("sentReplyTo")
            .GetReplyToSessionId("sentReplyToSessionId")
            .GetTo("sentTo")
            .GetApplicationProperties("sentApplicationProperties")
            .GetScheduledEnqueueTime("sentScheduledEnqueueTime")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<ServiceBusSentMessage>("sentMessage", out ServiceBusSentMessage? sentMessage));
                Assert.Equal("message-123", sentMessage!.MessageId);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentMessageId", out string? messageId));
                Assert.Equal("message-123", messageId);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentCorrelationId", out string? correlationId));
                Assert.Equal("correlation-123", correlationId);
                Assert.True(run.VariableStore.TryGetVariable<BinaryData>("sentBody", out BinaryData? body));
                Assert.Equal("payload", body!.ToString());
                Assert.True(run.VariableStore.TryGetVariable<string>("sentSessionId", out string? sessionId));
                Assert.False(string.IsNullOrWhiteSpace(sessionId));
                Assert.True(run.VariableStore.TryGetVariable<string>("sentSubject", out string? subject));
                Assert.Equal("subject-123", subject);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentContentType", out string? contentType));
                Assert.Equal("text/plain", contentType);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentReplyTo", out string? replyTo));
                Assert.Equal("reply-queue", replyTo);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentReplyToSessionId", out string? replyToSessionId));
                Assert.Equal("reply-session-123", replyToSessionId);
                Assert.True(run.VariableStore.TryGetVariable<string>("sentTo", out string? to));
                Assert.Equal("orders", to);
                Assert.True(run.VariableStore.TryGetVariable<IReadOnlyDictionary<string, object>>("sentApplicationProperties", out IReadOnlyDictionary<string, object>? applicationProperties));
                Assert.NotNull(applicationProperties);
                Assert.Equal("tenant-123", applicationProperties!["tenant"]);
                Assert.Equal(2, applicationProperties["attempt"]);
                Assert.True(run.VariableStore.TryGetVariable<DateTimeOffset>("sentScheduledEnqueueTime", out DateTimeOffset scheduledEnqueueTime));
                Assert.Equal(new DateTimeOffset(2026, 05, 26, 12, 30, 00, TimeSpan.Zero), scheduledEnqueueTime);
            });
    }

    [Fact]
    public async Task AnEmptyFunctionKeyInTheSettings_IsNoKey_AndTheCallGoesOutWithoutOne()
    {
        // Anonymous and locally hosted Function Apps take no key, and a settings file says so with "Code": "".
        // The provider accepted it, the run's shape dropped it, and rebuilding the record then refused it as missing -
        // so every call failed with "no Code" for a key the file plainly stated.
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.Accepted));
        ConfigInstance config = ConfigInstance.Create()
            .OverrideConfig(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["FunctionApp:local:BaseUrl"] = "http://localhost:7071/",
                ["FunctionApp:local:Code"] = "",
            })
            .LoadAzureConfig()
            .AddService(services =>
            {
                services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
                services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            })
            .Build();

        await Timeline.Create()
            .Trigger(new HttpRemoteFunctionAppTrigger("local", Var.Const(new TriggerHttpRouting("orders", HttpMethod.Post)), Var.Const(new CommonHttpRequest())))
            .Build()
            .SetupRun(config)
            .RunAsync(run =>
            {
                Assert.Equal("http://localhost:7071/api/orders", sender.Request!.RequestUri!.ToString());
                Assert.False(sender.Request.Headers.Contains("x-functions-key"));
            });
    }

    [Fact]
    public void AnEmptyKeyIsHeldAsNoKey_HoweverTheRecordIsBuilt()
    {
        FunctionAppConfig function = new() { BaseUrl = "http://localhost:7071/", Code = "", AdminCode = "" };
        LogicAppStandardConfig logicApp = new() { Code = "", AdminCode = "" };

        Assert.Null(function.Code);
        Assert.Null(function.AdminCode);
        Assert.Null(logicApp.Code);
        Assert.Null(logicApp.AdminCode);
    }

    [Fact]
    public async Task HttpRemoteFunctionAppTrigger_UsesUnifiedFactorySender()
    {
        HttpResponseMessage response = new(HttpStatusCode.Accepted);
        FakeHttpRequestSender sender = new(response);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        TriggerHttpRouting routing = new("orders", HttpMethod.Post);
        CommonHttpRequest request = new();
        request.Headers.Add("x-test", "1");
        request.Content = new StringContent("body", Encoding.UTF8, "text/plain");

        HttpRemoteFunctionAppTrigger trigger = new("func", Var.Const(routing), Var.Const(request));

        var actual = await trigger.Execute(runtime.Context);

        Assert.NotNull(actual);
        Assert.Equal(HttpStatusCode.Accepted, actual!.StatusCode);
        Assert.Equal(string.Empty, actual.Body);
        Assert.Equal("https://example.test/api/orders", sender.Request!.RequestUri!.ToString());
        Assert.Equal("secret", sender.Request.Headers.GetValues("x-functions-key").Single());
        Assert.Equal("1", sender.Request.Headers.GetValues("x-test").Single());
    }

    [Fact]
    public async Task HttpRemoteFunctionAppTrigger_CanSendTheSameRequestTwice()
    {
        // Regression guard: the HttpRequestMessage disposes its Content, so sharing the
        // CommonHttpRequest's HttpContent across sends made every second send fail.
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.Accepted));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        TriggerHttpRouting routing = new("orders", HttpMethod.Post);
        CommonHttpRequest request = new();
        request.Content = new StringContent("body", Encoding.UTF8, "text/plain");

        HttpRemoteFunctionAppTrigger trigger = new("func", Var.Const(routing), Var.Const(request));

        await trigger.Execute(runtime.Context);
        await trigger.Execute(runtime.Context);

        Assert.Equal(2, sender.Requests.Count);
        foreach (HttpRequestMessage observed in sender.Requests)
        {
            Assert.Equal("body", await observed.Content!.ReadAsStringAsync());
            Assert.Equal("text/plain", observed.Content.Headers.ContentType!.MediaType);
        }
    }

    [Fact]
    public async Task FunctionAppHttpResponse_BindsFullResponseResult_IntoTimelineVariables()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent("response-body")
        });
        sender.Responses[0].Headers.Add("x-http-test", "yes");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.FunctionApp.Http("func").SelectFunction("orders", HttpMethod.Post).WithBody(Var.Const("payload")).Call())
            .Label("http")
            .GetResult("httpResponse")
            .GetStatusCode("httpStatusCode")
            .GetBody("httpBody")
            .GetHeaders("httpHeaders")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<HttpResponseResultContext>("httpResponse", out HttpResponseResultContext? response));
                Assert.NotNull(response);
                Assert.Equal(HttpStatusCode.Accepted, response!.StatusCode);
                Assert.Equal("response-body", response.Body);
                Assert.Equal("yes", response.Headers["x-http-test"][0]);
            });
    }

    [Fact]
    public async Task FunctionAppHttpBuilder_ComposesBodyAndHeadersThroughExecution()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.FunctionApp
            .Http("func")
            .SelectEndpoint(Var.Const("orders"), Var.Const(HttpMethod.Post))
            .WithBody(Var.Const("payload"))
            .WithHeader(Var.Const("Content-Type"), Var.Const("application/json"))
            .WithHeader(Var.Const("x-test"), Var.Const("1"))
            .Call();

        await trigger.Execute(runtime.Context);

        Assert.Equal("https://example.test/api/orders", sender.Requests.Single().RequestUri!.ToString());
        Assert.Equal("1", sender.Requests.Single().Headers.GetValues("x-test").Single());
        Assert.Equal("application/json", sender.Requests.Single().Content!.Headers.ContentType!.MediaType);
        Assert.Equal("payload", await sender.Requests.Single().Content!.ReadAsStringAsync());
    }

    [Fact]
    public async Task FunctionAppSelectFunction_PrefixesDefaultApiRoute()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.FunctionApp
            .Http("func")
            .SelectFunction("HttpEchoTest", HttpMethod.Post)
            .Call();

        await trigger.Execute(runtime.Context);

        Assert.Equal("https://example.test/api/HttpEchoTest", sender.Requests.Single().RequestUri!.ToString());
    }

    [Fact]
    public void FunctionAppSelectFunction_ThrowsForBlankLiteralName()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => AzureExt.Trigger.FunctionApp
            .Http("func")
            .SelectFunction(" ", HttpMethod.Post));

        Assert.Equal("functionName", exception.ParamName);
    }

    [Fact]
    public async Task FunctionAppSelectFunction_ThrowsForBlankResolvedName()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.FunctionApp
            .Http("func")
            .SelectFunction(Var.Const("  "), Var.Const(HttpMethod.Post))
            .Call();

        FrameworkConfigurationException exception = await Assert.ThrowsAsync<FrameworkConfigurationException>(() =>
            trigger.Execute(runtime.Context));

        Assert.Contains("cannot be blank", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(sender.Requests);
    }

    [Fact]
    public async Task HttpRemoteFunctionAppTrigger_RetriesLocalhostNotFoundDuringWarmup()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.NotFound),
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        RecordingRunDebugger debugger = new();

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "http://localhost:7071/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig
            {
                DoPing = false,
                LocalNotFoundRetryDuration = TimeSpan.FromSeconds(1),
                LocalNotFoundRetryDelay = TimeSpan.Zero,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        }, debugger);

        TriggerHttpRouting routing = new("orders", HttpMethod.Post);
        CommonHttpRequest request = new();

        HttpRemoteFunctionAppTrigger trigger = new("func", Var.Const(routing), Var.Const(request));

        var actual = await trigger.Execute(runtime.Context);

        Assert.NotNull(actual);
        Assert.Equal(HttpStatusCode.InternalServerError, actual.StatusCode);
        Assert.Equal(2, sender.Requests.Count);
        Assert.All(sender.Requests, loggedRequest => Assert.Equal("http://localhost:7071/api/orders", loggedRequest.RequestUri!.ToString()));
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("FunctionApp HTTP 'func' -> POST http://localhost:7071/api/orders", StringComparison.Ordinal)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("warmup retry", StringComparison.OrdinalIgnoreCase)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
    }

    [Fact]
    public async Task LogicAppHttpTrigger_ResolvesCallbackUrlAndInvokesWorkflow()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":\"https://logic.test/invoke/manual?sig=abc\"}")
            },
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("accepted")
            });
        sender.Responses[1].Headers.Add("x-ms-workflow-run-id", "run-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody(Var.Const("payload"))
            .WithHeader(Var.Const("x-test"), Var.Const("1"))
            .Call();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("OrderProcessor", result!.WorkflowName);
        Assert.Equal("manual", result.TriggerName);
        Assert.Equal("run-123", result.RunId);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/triggers/manual/listCallbackUrl?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("logic-admin", sender.Requests[0].Headers.GetValues("x-functions-key").Single());
        Assert.Equal("https://logic.test/invoke/manual?sig=abc", sender.Requests[1].RequestUri!.ToString());
        Assert.Equal("1", sender.Requests[1].Headers.GetValues("x-test").Single());
        Assert.Equal("payload", await sender.Requests[1].Content!.ReadAsStringAsync());
    }

    [Fact]
    public async Task LogicAppHttpTrigger_RebasesLocalCallbackUrl_ToConfiguredBaseUrl()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":\"https://localhost:443/api/OrderProcessor/triggers/manual/invoke?api-version=2022-05-01&sp=%2Ftriggers%2Fmanual%2Frun&sv=1.0&sig=abc\"}")
            },
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("accepted")
            });
        sender.Responses[1].Headers.Add("x-ms-workflow-run-id", "run-local-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "http://127.0.0.1:59911/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody(Var.Const("payload"))
            .Call();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("http://127.0.0.1:59911/api/OrderProcessor/triggers/manual/invoke?api-version=2022-05-01&sp=%2Ftriggers%2Fmanual%2Frun&sv=1.0&sig=abc", sender.Requests[1].RequestUri!.ToString());
        Assert.Equal("http://127.0.0.1:59911/api/OrderProcessor/triggers/manual/invoke?api-version=2022-05-01&sp=***redacted***&sv=***redacted***&sig=***redacted***", result!.InvokeUri);
        Assert.Equal("run-local-123", result.RunId);
    }

    [Fact]
    public async Task LogicAppHttpCaptureTrigger_ReturnsCapturedCallbackResponse()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":\"https://localhost:443/api/OrderProcessor/triggers/manual/invoke?api-version=2022-05-01&sp=%2Ftriggers%2Fmanual%2Frun&sv=1.0&sig=abc\"}")
            },
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("{\"message\":\"captured\"}")
            });
        sender.Responses[1].Headers.Add("x-ms-workflow-run-id", "run-capture-123");
        sender.Responses[1].Content!.Headers.Add("x-capture", "true");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "http://127.0.0.1:59911/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody(Var.Const("payload"))
            .CallAndCapture();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("OrderProcessor", result!.WorkflowName);
        Assert.Equal("manual", result.TriggerName);
        Assert.Equal("run-capture-123", result.RunId);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.Equal(LogicAppRunStatus.Succeeded, result.RunStatus);
        Assert.Equal("{\"message\":\"captured\"}", result.ResponseBody);
        Assert.NotNull(result.ResponseHeaders);
        Assert.Equal("true", Assert.Single(result.ResponseHeaders!["x-capture"]));
        Assert.Equal("http://127.0.0.1:59911/api/OrderProcessor/triggers/manual/invoke?api-version=2022-05-01&sp=***redacted***&sv=***redacted***&sig=***redacted***", result.InvokeUri);
    }

    [Fact]
    public async Task ARepeatedResponseHeader_ReadsTheSame_FromAFunctionAppAndFromALogicApp()
    {
        static HttpResponseMessage RepeatedHeaders(HttpResponseMessage response)
        {
            response.Headers.TryAddWithoutValidation("x-trace", "first");
            response.Headers.TryAddWithoutValidation("X-Trace", "second");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "session=1");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "theme=dark");
            return response;
        }

        FakeHttpRequestSender functionSender = new(RepeatedHeaders(new HttpResponseMessage(HttpStatusCode.OK)));
        RuntimeContext functionRuntime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig { BaseUrl = "https://example.test/", Code = "secret", AdminCode = null });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(functionSender) });
        });
        HttpRemoteFunctionAppTrigger functionTrigger = new("func", Var.Const(new TriggerHttpRouting("orders", HttpMethod.Post)), Var.Const(new CommonHttpRequest()));

        HttpResponseMessage logicResponse = RepeatedHeaders(new HttpResponseMessage(HttpStatusCode.Accepted));
        logicResponse.Headers.Add("x-ms-workflow-run-id", "run-1");
        FakeHttpRequestSender logicSender = new(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"value\":\"https://logic.test/invoke/manual?sig=abc\"}") },
            logicResponse);
        RuntimeContext logicRuntime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig { BaseUrl = "https://logic.test/", Code = "logic-code", AdminCode = "logic-admin" },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(logicSender) });
        });
        Step<LogicAppExecutionResult> logicTrigger = AzureExt.Trigger.LogicApp.Http("logic").Workflow("OrderProcessor").Manual().CallAndCapture();

        IReadOnlyDictionary<string, string[]> fromFunctionApp = (await functionTrigger.Execute(functionRuntime.Context))!.Headers;
        IReadOnlyDictionary<string, string[]> fromLogicApp = (await logicTrigger.Execute(logicRuntime.Context))!.ResponseHeaders!;

        foreach (IReadOnlyDictionary<string, string[]> headers in new[] { fromFunctionApp, fromLogicApp })
        {
            Assert.Equal(["first, second"], headers["X-TRACE"]);
            Assert.Equal(["session=1", "theme=dark"], headers["set-cookie"]);
        }
    }

    [Fact]
    public async Task LogicAppHttpCaptureTrigger_MapsFailedHttpResponse_ToFailedStatus()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":\"https://logic.test/invoke/manual?sig=abc\"}")
            },
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("bad request")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .CallAndCapture();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.BadRequest, result!.StatusCode);
        Assert.Equal(LogicAppRunStatus.Failed, result.RunStatus);
        Assert.Equal("bad request", result.ResponseBody);
    }

    [Fact]
    public async Task LogicAppHttpTrigger_UsesConsumptionCallbackUrl_WhenConfigured()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("accepted")
            });
        sender.Responses[0].Headers.Add("x-ms-workflow-run-id", "run-consumption-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    InvokeUrl = "https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=abc",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody(Var.Const("payload"))
            .Call();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=abc", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("run-consumption-123", result!.RunId);
        Assert.Equal("https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=***redacted***", result.InvokeUri);
    }

    [Fact]
    public async Task LogicAppHttpTrigger_CompletesFromObservedRun_WhenInvokeRequestHangs()
    {
        RouteAwareLogicAppHttpRequestSender sender = new();

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new RouteAwareHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody(Var.Const("payload"))
            .Call();

        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(1));
        LogicAppExecutionResult? result = await trigger.Execute(runtime.ContextWith(cancellation.Token));

        Assert.NotNull(result);
        Assert.Equal("run-observed-123", result!.RunId);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/triggers/manual/listCallbackUrl?api-version=2022-03-01", sender.RequestUris[0]!.ToString());
        Assert.Contains(sender.RequestUris, uri => uri!.ToString() == "https://logic.test/invoke/manual?sig=abc");
        Assert.Contains(sender.RequestUris, uri => uri!.ToString() == "https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs?api-version=2022-03-01");
    }

    [Fact]
    public async Task LogicAppTimerTrigger_UsesConsumptionWorkflowResourceId()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.Accepted));
        sender.Responses[0].Headers.Add("x-ms-workflow-run-id", "run-consumption-timer-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "NightlyJob",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/NightlyJob",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            services.AddSingleton<ILogicAppConsumptionManagementRequestAuthorizer>(new StubLogicAppConsumptionManagementRequestAuthorizer("test-token"));
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("NightlyJob")
            .Timer()
            .Call();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("https://management.azure.com/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/NightlyJob/triggers/Recurrence/run?api-version=2019-05-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer", sender.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal("test-token", sender.Requests[0].Headers.Authorization!.Parameter);
        Assert.Equal("run-consumption-timer-123", result!.RunId);
    }

    [Fact]
    public async Task LogicAppTimerTrigger_RunsManagementTriggerEndpoint()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.Accepted));
        sender.Responses[0].Headers.Add("x-ms-workflow-run-id", "run-timer-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "NightlyJob",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
            .Http("logic")
            .Workflow("NightlyJob")
            .Timer()
            .Call();

        LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal("NightlyJob", result!.WorkflowName);
        Assert.Equal("Recurrence", result.TriggerName);
        Assert.Equal("run-timer-123", result.RunId);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/NightlyJob/triggers/Recurrence/run?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("logic-admin", sender.Requests[0].Headers.GetValues("x-functions-key").Single());
        Assert.Null(sender.Requests[0].Content);
    }

        [Fact]
        public async Task LogicAppTimerTrigger_FallsBackToObservedScheduledRun_WhenTriggerRunIsUnavailable()
        {
                FakeHttpRequestSender sender = new(
                        new HttpResponseMessage(HttpStatusCode.NotFound),
                        new HttpResponseMessage(HttpStatusCode.OK)
                        {
                                Content = new StringContent("""
                                {
                                    "value": [
                                        {
                                            "name": "run-observed-123",
                                            "properties": {
                                                "startTime": "2099-01-01T00:00:01Z",
                                                "trigger": {
                                                    "name": "Recurrence"
                                                }
                                            }
                                        }
                                    ]
                                }
                                """)
                        });

                RuntimeContext runtime = RuntimeContext.Create(services =>
                {
                        services.Declare("logic", new LogicAppConfig
                        {
                                WorkflowName = "NightlyJob",
                        Standard = new LogicAppStandardConfig
                        {
                            BaseUrl = "https://logic.test/",
                            Code = "logic-code",
                            AdminCode = "logic-admin",
                        },
                        });
                        services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
                });

                Step<LogicAppExecutionResult> trigger = AzureExt.Trigger.LogicApp
                        .Http("logic")
                        .Workflow("NightlyJob")
                        .Timer()
                    .Call();

                LogicAppExecutionResult? result = await trigger.Execute(runtime.Context);

                Assert.NotNull(result);
                Assert.Equal("run-observed-123", result!.RunId);
                Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
                Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/NightlyJob/triggers/Recurrence/run?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
                Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/NightlyJob/runs?api-version=2022-03-01", sender.Requests[1].RequestUri!.ToString());
        }

    [Fact]
    public async Task LogicAppTriggerResult_BindsUsefulOutputs_IntoTimelineVariables()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("accepted")
            });
        sender.Responses[0].Headers.Add("x-ms-workflow-run-id", "run-trigger-bind-123");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    InvokeUrl = "https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=abc",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.LogicApp
                .Http("logic")
                .Workflow("OrderProcessor")
                .Manual()
                .WithBody(Var.Const("payload"))
                .Call())
            .GetWorkflowName("logicWorkflow")
            .GetTriggerName("logicTrigger")
            .GetInvokeUri("logicInvokeUri")
            .GetRunId("logicRunId")
            .GetResult("logicExecution")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<string>("logicWorkflow", out string? workflowName));
                Assert.Equal("OrderProcessor", workflowName);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicTrigger", out string? triggerName));
                Assert.Equal("manual", triggerName);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicInvokeUri", out string? invokeUri));
                Assert.Equal("https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=***redacted***", invokeUri);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicRunId", out string? runId));
                Assert.Equal("run-trigger-bind-123", runId);
                Assert.True(run.VariableStore.TryGetVariable<LogicAppExecutionResult>("logicExecution", out LogicAppExecutionResult? execution));
                Assert.NotNull(execution);
                Assert.Equal("OrderProcessor", execution!.WorkflowName);
                Assert.Equal("manual", execution.TriggerName);
                Assert.Equal("run-trigger-bind-123", execution.RunId);
                Assert.Equal(HttpStatusCode.Accepted, execution.StatusCode);
            });
    }

    [Fact]
    public async Task LogicAppCapturedResult_BindsUsefulOutputs_IntoTimelineVariables()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("captured-body")
            });
        sender.Responses[0].Headers.Add("x-ms-workflow-run-id", "run-capture-bind-123");
        sender.Responses[0].Headers.Add("x-captured", "yes");

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    InvokeUrl = "https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?sig=abc",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.LogicApp
                .Http("logic")
                .Workflow("OrderProcessor")
                .Manual()
                .WithBody(Var.Const("payload"))
                .CallAndCapture())
            .GetWorkflowName("logicWorkflow")
            .GetTriggerName("logicTrigger")
            .GetInvokeUri("logicInvokeUri")
            .GetRunId("logicRunId")
            .GetRunStatus("logicRunStatus")
            .GetBody("logicResponseBody")
            .GetHeaders("logicResponseHeaders")
            .GetResult("logicExecution")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<LogicAppRunStatus>("logicRunStatus", out LogicAppRunStatus runStatus));
                Assert.Equal(LogicAppRunStatus.Succeeded, runStatus);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicResponseBody", out string? responseBody));
                Assert.Equal("captured-body", responseBody);
                Assert.True(run.VariableStore.TryGetVariable<IReadOnlyDictionary<string, string[]>>("logicResponseHeaders", out IReadOnlyDictionary<string, string[]>? responseHeaders));
                Assert.NotNull(responseHeaders);
                Assert.Equal("yes", responseHeaders!["x-captured"][0]);
                Assert.True(run.VariableStore.TryGetVariable<LogicAppExecutionResult>("logicExecution", out LogicAppExecutionResult? execution));
                Assert.NotNull(execution);
                Assert.Equal("captured-body", execution!.ResponseBody);
                Assert.Equal(LogicAppRunStatus.Succeeded, execution.RunStatus);
            });
    }

    [Fact]
    public async Task LogicAppRunEvent_ReturnsWhenExpectedStatusIsReached()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Running\"}}")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\",\"outputs\":{\"result\":\"done\"}}}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunReachedStatus("logic", Var.Const("run-123"), LogicAppRunStatus.Succeeded, Var.Const("OrderProcessor"));

        LogicAppExecutionResult? result = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal(LogicAppRunStatus.Succeeded, result!.RunStatus);
        Assert.Equal("OK", result.RunCode);
        Assert.Equal("{\"result\":\"done\"}", result.OutputsJson);
        Assert.Equal(2, sender.Requests.Count);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs/run-123?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task LogicAppRunDetails_BindsUsefulOutputs_IntoTimelineVariables()
    {
        RuntimeContext runtime = RuntimeContext.Create();

        await Timeline.Create()
            .Trigger(new StaticLogicAppRunDetailsStep(new LogicAppRunDetails(
                "OrderProcessor",
                "run-output-bind-123",
                LogicAppRunStatus.Succeeded,
                "OK",
                "{\"result\":\"done\"}",
                "{\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\",\"outputs\":{\"result\":\"done\"}}}")))
            .GetWorkflowName("logicWorkflow")
            .GetRunId("logicRunId")
            .GetRunStatus("logicRunStatus")
            .GetRunCode("logicRunCode")
            .GetOutputsJson("logicOutputsJson")
            .GetRawRunJson("logicRawRunJson")
            .GetExecutionResult("logicExecution")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<string>("logicWorkflow", out string? workflowName));
                Assert.Equal("OrderProcessor", workflowName);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicRunId", out string? runId));
                Assert.Equal("run-output-bind-123", runId);
                Assert.True(run.VariableStore.TryGetVariable<LogicAppRunStatus>("logicRunStatus", out LogicAppRunStatus runStatus));
                Assert.Equal(LogicAppRunStatus.Succeeded, runStatus);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicRunCode", out string? runCode));
                Assert.Equal("OK", runCode);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicOutputsJson", out string? outputsJson));
                Assert.Equal("{\"result\":\"done\"}", outputsJson);
                Assert.True(run.VariableStore.TryGetVariable<string>("logicRawRunJson", out string? rawRunJson));
                Assert.Contains("\"Succeeded\"", rawRunJson);
                Assert.True(run.VariableStore.TryGetVariable<LogicAppExecutionResult>("logicExecution", out LogicAppExecutionResult? execution));
                Assert.NotNull(execution);
                Assert.Equal(LogicAppRunStatus.Succeeded, execution!.RunStatus);
                Assert.Equal("OK", execution.RunCode);
                Assert.Equal("{\"result\":\"done\"}", execution.OutputsJson);
            });
    }

    [Fact]
    public async Task LogicAppRunEvent_RetriesUntilRunBecomesAvailable()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.NotFound),
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":[]}")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\"}}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-123"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? result = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal(LogicAppRunStatus.Succeeded, result!.RunStatus);
        Assert.Equal(3, sender.Requests.Count);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs?api-version=2022-03-01", sender.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task LogicAppRunEvent_AllowsCapturedRunContextVariableInTimeline()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\"}}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .SetVariable("logicRun", new LogicAppRunContext("OrderProcessor", "run-ctx"))
            .WaitForEvent(AzureExt.Event.LogicApp.RunCompleted("logic", Var.Ref<LogicAppRunContext>("logicRun")))
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.Single(sender.Requests);
                Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs/run-ctx?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
            });
    }

    [Fact]
    public async Task LogicAppRunCompleted_ReturnsTerminalDetails_WhenWorkflowFails()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Failed\",\"code\":\"ActionFailed\"}}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-500"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? completed = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(completed);
        Assert.Equal(LogicAppRunStatus.Failed, completed!.RunStatus);
        Assert.Equal("ActionFailed", completed.RunCode);
        Assert.Equal("run-500", completed.RunId);
    }

    [Fact]
        public async Task LogicAppRunCompleted_UsesRunsListFallback_WhenSingleRunEndpointIsMissing()
    {
        FakeHttpRequestSender sender = new(
                        new HttpResponseMessage(HttpStatusCode.NotFound),
                        new HttpResponseMessage(HttpStatusCode.OK)
                        {
                                Content = new StringContent("""
                                {
                                    "value": [
                                        {
                                            "name": "run-123",
                                            "properties": {
                                                "status": "Succeeded",
                                                "code": "OK"
                                            }
                                        }
                                    ]
                                }
                                """)
                        });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-123"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? completed = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(completed);
        Assert.Equal(LogicAppRunStatus.Succeeded, completed!.RunStatus);
        Assert.Equal(2, sender.Requests.Count);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs/run-123?api-version=2022-03-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs?api-version=2022-03-01", sender.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task LogicAppRunCompleted_UsesNestedResponseTerminalStatus_FromRunsListFallback()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {
                    "value": [
                        {
                            "name": "run-123",
                            "properties": {
                                "status": "Running",
                                "response": {
                                    "status": "TimedOut",
                                    "code": "ClientClosedRequest",
                                    "error": {
                                        "code": "ClientClosedRequest"
                                    }
                                }
                            }
                        }
                    ]
                }
                """)
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-123"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? completed = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(completed);
        Assert.Equal(LogicAppRunStatus.TimedOut, completed!.RunStatus);
        Assert.Equal("ClientClosedRequest", completed.RunCode);
    }

    [Fact]
    public async Task LogicAppRunCompleted_UsesCancellation_WhenRunEndpointDoesNotRespond()
    {
        HangingHttpRequestSender sender = new();

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new HangingHttpComponentFactory(sender) });
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-nonresponsive"), Var.Const("OrderProcessor"));
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            evt.DoEventPolling(runtime.ContextWith(cancellation.Token)));

        Assert.Single(sender.RequestUris);
        Assert.Equal("https://logic.test/runtime/webhooks/workflow/api/management/workflows/OrderProcessor/runs/run-nonresponsive?api-version=2022-03-01", sender.RequestUris[0]!.ToString());
    }


    [Fact]
    public async Task LogicAppRunCompleted_ThrowsHelpfulMessage_ForKnownStatelessWorkflow()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "StatelessOrders",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            services.AddSingleton<ILogicAppWorkflowMetadataProvider>(new StubLogicAppWorkflowMetadataProvider(("logic", "StatelessOrders"), LogicAppWorkflowMode.Stateless));
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-stateless"), Var.Const("StatelessOrders"));

        UnsupportedFrameworkValueException exception = await Assert.ThrowsAsync<UnsupportedFrameworkValueException>(() =>
            evt.DoEventPolling(runtime.Context));

        Assert.Contains("stateless", exception.Message, StringComparison.OrdinalIgnoreCase);

        // The verb the message hands over has to be one that compiles.
        Assert.Contains("CallAndCapture()", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("CaptureResponse()", exception.Message, StringComparison.Ordinal);
        Assert.Empty(sender.Requests);
    }


    [Fact]
    public async Task LogicAppRunEvent_UsesConsumptionWorkflowResourceId()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\"}}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            services.AddSingleton<ILogicAppConsumptionManagementRequestAuthorizer>(new StubLogicAppConsumptionManagementRequestAuthorizer("test-token"));
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-123"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? completed = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(completed);
        Assert.Equal("https://management.azure.com/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor/runs/run-123?api-version=2019-05-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer", sender.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal(LogicAppRunStatus.Succeeded, completed!.RunStatus);
    }

    [Fact]
    public async Task ManagedRemoteFunctionAppTrigger_UsesUnifiedFactorySender()
    {
        HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            Content = new StringContent("managed")
        };
        FakeHttpRequestSender sender = new(response);
        RecordingRunDebugger debugger = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        }, debugger);

        ManagedRemoteFunctionAppTrigger trigger = new("func", Var.Const(new TriggerRouting("cleanup")));

        ManagedResult? result = await trigger.Execute(runtime.Context);

        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.OK, result!.StatusCode);
        Assert.Equal("managed", result.Body);
        Assert.Equal("https://example.test/admin/functions/cleanup", sender.Request!.RequestUri!.ToString());
        Assert.Equal("secret", sender.Request.Headers.GetValues("x-functions-key").Single());
        Assert.Equal("{}", await sender.Request.Content!.ReadAsStringAsync());
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("FunctionApp managed 'func' -> POST https://example.test/admin/functions/cleanup", StringComparison.Ordinal)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("FunctionApp managed 'func' <- OK", StringComparison.Ordinal)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
    }

    [Fact]
    public async Task ManagedRemoteFunctionAppTrigger_PrefersAdminCode_ForTheAdminEndpoint()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "function-key",
                AdminCode = "master-key",
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        ManagedRemoteFunctionAppTrigger trigger = new("func", Var.Const(new TriggerRouting("cleanup")));

        await trigger.Execute(runtime.Context);

        Assert.Equal("master-key", sender.Request!.Headers.GetValues("x-functions-key").Single());
    }

    [Fact]
    public async Task ManagedRemoteFunctionAppTrigger_ExplainsThatTheAdminEndpointNeedsTheMasterKey()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "function-key",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        ManagedRemoteFunctionAppTrigger trigger = new("func", Var.Const(new TriggerRouting("cleanup")));

        TestFramework.Core.Exceptions.FrameworkConfigurationException exception =
            await Assert.ThrowsAsync<TestFramework.Core.Exceptions.FrameworkConfigurationException>(
                () => trigger.Execute(runtime.Context));

        Assert.Contains("AdminCode", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManagedRemoteFunctionAppTrigger_BindsFullManagedResult_IntoTimelineVariables()
    {
        HttpResponseMessage response = new(HttpStatusCode.Accepted)
        {
            Content = new StringContent("managed-body")
        };
        FakeHttpRequestSender sender = new(response);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .Trigger(new ManagedRemoteFunctionAppTrigger("func", Var.Const(new TriggerRouting("cleanup"))))
            .Label("managed")
            .GetResult("managedResult")
            .GetStatusCode("managedStatusCode")
            .GetBody("managedBody")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<ManagedResult>("managedResult", out ManagedResult? result));
                Assert.NotNull(result);
                Assert.Equal(HttpStatusCode.Accepted, result!.StatusCode);
                Assert.Equal("managed-body", result.Body);
            });
    }

    [Fact]
    public async Task FunctionAppIsLiveTrigger_UsesHostStatusEndpointAndConfiguredKey()
    {
        HttpResponseMessage response = new(HttpStatusCode.OK);
        FakeHttpRequestSender sender = new(response);
        RecordingRunDebugger debugger = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "function-code",
                AdminCode = "admin-code",
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        }, debugger);

        var trigger = AzureExt.Trigger.IsLive.FunctionApp("func");

        await trigger.Execute(runtime.Context);

        Assert.Equal("https://example.test/admin/host/status", sender.Request!.RequestUri!.ToString());
        Assert.Equal("admin-code", sender.Request.Headers.GetValues("x-functions-key").Single());
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("probing host status", StringComparison.OrdinalIgnoreCase)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
    }

    [Fact]
    public async Task FunctionAppIsLiveTrigger_BindsUsefulOutputs_IntoTimelineVariables()
    {
        HttpResponseMessage response = new(HttpStatusCode.OK);
        FakeHttpRequestSender sender = new(response);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "function-code",
                AdminCode = "admin-code",
            });
            services.AddSingleton(new FunctionAppTriggerConfig { DoPing = false });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        await Timeline.Create()
            .Trigger(AzureExt.Trigger.IsLive.FunctionApp("func", AlivenessLevel.Authenticated))
            .Label("is-live")
            .GetResult("probeResult")
            .GetResourceKind("probeKind")
            .GetResourceIdentifier("probeIdentifier")
            .GetAlivenessLevel("probeLevel")
            .GetStatusCode("probeStatusCode")
            .Build()
            .SetupRun(runtime.ServiceProvider)
            .RunAsync(run =>
            {
                Assert.True(run.VariableStore.TryGetVariable<TestFramework.Azure.Trigger.IsLive.AzureIsLiveResult>("probeResult", out TestFramework.Azure.Trigger.IsLive.AzureIsLiveResult? result));
                Assert.NotNull(result);
                Assert.Equal(AzureResourceKinds.FunctionApp, result!.ResourceKind);
                Assert.Equal("func", result.ResourceIdentifier);
                Assert.Equal(AlivenessLevel.Authenticated, result.AlivenessLevel);
                Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            });
    }

    [Fact]
    public async Task LogicAppIsLiveTrigger_UsesHostStatusEndpointAndConfiguredKey()
    {
        HttpResponseMessage response = new(HttpStatusCode.OK);
        FakeHttpRequestSender sender = new(response);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                Standard = new LogicAppStandardConfig
                {
                    BaseUrl = "https://logic.test/api/",
                    Code = "logic-code",
                    AdminCode = "logic-admin",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.IsLive.LogicApp("logic");

        await trigger.Execute(runtime.Context);

        Assert.Equal("https://logic.test/api/admin/host/status", sender.Request!.RequestUri!.ToString());
        Assert.Equal("logic-admin", sender.Request.Headers.GetValues("x-functions-key").Single());
    }

    [Fact]
    public async Task LogicAppIsLiveTrigger_UsesConsumptionWorkflowResourceId_WhenConfigured()
    {
        HttpResponseMessage response = new(HttpStatusCode.OK);
        FakeHttpRequestSender sender = new(response);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            services.AddSingleton<ILogicAppConsumptionManagementRequestAuthorizer>(new StubLogicAppConsumptionManagementRequestAuthorizer("test-token"));
        });

        var trigger = AzureExt.Trigger.IsLive.LogicApp("logic");

        await trigger.Execute(runtime.Context);

        Assert.Equal("https://management.azure.com/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor/runs?api-version=2019-05-01", sender.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer", sender.Request.Headers.Authorization!.Scheme);
    }

    private const string InvokeOnlySignature = "invoke-only-signature-value";

    private static LogicAppConfig InvokeOnlyConsumptionLogicApp() => new()
    {
        WorkflowName = "OrderProcessor",
        HostingMode = LogicAppHostingMode.Consumption,
        Consumption = new LogicAppConsumptionConfig
        {
            InvokeUrl = $"https://logic-consumption.test/workflows/OrderProcessor/triggers/manual/paths/invoke?api-version=2016-10-01&sp=%2Ftriggers%2Fmanual%2Frun&sv=1.0&sig={InvokeOnlySignature}",
        },
    };

    [Fact]
    public async Task LogicAppIsLiveTrigger_NeverPrintsTheInvokeSignature_WhenAReachableProbeFails()
    {
        // For an invoke-only Consumption entry the probe target is the invoke URL itself, and its sig
        // is the credential. A probe that times out must say which host did not answer without handing
        // the signature to the log or to the failure a run keeps.
        RecordingRunDebugger debugger = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", InvokeOnlyConsumptionLogicApp());
            services.AddSingleton(new FunctionAppTriggerConfig { ReachabilityProbeTimeout = TimeSpan.FromMilliseconds(50) });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new HangingHttpComponentFactory(new HangingHttpRequestSender()) });
        }, debugger);

        Exception failure = await Assert.ThrowsAnyAsync<Exception>(
            () => AzureExt.Trigger.IsLive.LogicApp("logic", AlivenessLevel.Reachable).Execute(runtime.Context));

        Assert.Contains("logic-consumption.test", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(InvokeOnlySignature, failure.ToString(), StringComparison.Ordinal);

        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("using reachable probe", StringComparison.Ordinal)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
        Assert.DoesNotContain(debugger.LogEntries, entry => DebugLogTemplate.Render(entry).Contains(InvokeOnlySignature, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogicAppIsLiveTrigger_SendsButNeverLogsTheInvokeSignature_WhenProbingTheResource()
    {
        // The probe needs the real URL to be answered at all; only what is written about it is redacted.
        HttpResponseMessage response = new(HttpStatusCode.OK);
        FakeHttpRequestSender sender = new(response);
        RecordingRunDebugger debugger = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", InvokeOnlyConsumptionLogicApp());
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        }, debugger);

        await AzureExt.Trigger.IsLive.LogicApp("logic").Execute(runtime.Context);

        Assert.Contains(InvokeOnlySignature, sender.Request!.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.True(await debugger.WaitForLogAsync(entry => DebugLogTemplate.Render(entry).Contains("probing", StringComparison.Ordinal)), $"Expected log entry was not delivered. Delivered: {debugger.Delivered}");
        Assert.DoesNotContain(debugger.LogEntries, entry => DebugLogTemplate.Render(entry).Contains(InvokeOnlySignature, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogicAppIsLiveTrigger_ThrowsHelpfulMessage_WhenConsumptionManagementCapabilityIsMissing()
    {
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.OK));

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.IsLive.LogicApp("logic");

        FrameworkConfigurationException exception = await Assert.ThrowsAsync<FrameworkConfigurationException>(() =>
            trigger.Execute(runtime.Context));

        Assert.Contains("management capability", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(ILogicAppConsumptionManagementRequestAuthorizer), exception.Message, StringComparison.Ordinal);
        Assert.Null(sender.Request);
    }

    [Fact]
    public async Task LogicAppRunEvent_UsesConsumptionRunsListFallback_WhenRunEndpointReturnsNotFound()
    {
        FakeHttpRequestSender sender = new(
            new HttpResponseMessage(HttpStatusCode.NotFound),
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":[{\"name\":\"run-123\",\"properties\":{\"status\":\"Succeeded\",\"code\":\"OK\"}}]}")
            });

        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("logic", new LogicAppConfig
            {
                WorkflowName = "OrderProcessor",
                HostingMode = LogicAppHostingMode.Consumption,
                Consumption = new LogicAppConsumptionConfig
                {
                    WorkflowResourceId = "/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor",
                },
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
            services.AddSingleton<ILogicAppConsumptionManagementRequestAuthorizer>(new StubLogicAppConsumptionManagementRequestAuthorizer("test-token"));
        });

        var evt = AzureExt.Event.LogicApp.RunCompleted("logic", Var.Const("run-123"), Var.Const("OrderProcessor"));

        LogicAppExecutionResult? completed = await evt.DoEventPolling(runtime.Context);

        Assert.NotNull(completed);
        Assert.Equal(2, sender.Requests.Count);
        Assert.Equal("https://management.azure.com/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor/runs/run-123?api-version=2019-05-01", sender.Requests[0].RequestUri!.ToString());
        Assert.Equal("https://management.azure.com/subscriptions/test-sub/resourceGroups/test-rg/providers/Microsoft.Logic/workflows/OrderProcessor/runs?api-version=2019-05-01", sender.Requests[1].RequestUri!.ToString());
        Assert.Equal(LogicAppRunStatus.Succeeded, completed!.RunStatus);
    }

    [Fact]
    public async Task FunctionAppIsLiveTrigger_ReachableLevel_UsesHttpHeadProbe_AndAcceptsAnyStatus()
    {
        // Azure never answers ICMP, so 'Reachable' is an HTTP probe where any status proves a listener.
        FakeHttpRequestSender sender = new(new HttpResponseMessage(HttpStatusCode.NotFound));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("func", new FunctionAppConfig
            {
                BaseUrl = "https://example.test/",
                Code = "secret",
                AdminCode = null,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { HttpFactory = new FakeHttpComponentFactory(sender) });
        });

        var trigger = AzureExt.Trigger.IsLive.FunctionApp("func", AlivenessLevel.Reachable);

        await trigger.Execute(runtime.Context);

        Assert.Single(sender.Requests);
        Assert.Equal(HttpMethod.Head, sender.Request!.Method);
        Assert.Equal("https://example.test/", sender.Request.RequestUri!.ToString());
    }

    [Fact]
    public void FunctionAppTriggerConfig_DoesNotPingByDefault_AndBoundsTheReachabilityProbe()
    {
        FunctionAppTriggerConfig config = new();

        Assert.False(config.DoPing);
        Assert.Equal(TimeSpan.FromSeconds(10), config.ReachabilityProbeTimeout);
    }

    [Fact]
    public async Task ServiceBusIsLiveTrigger_UsesAdministrationValidation()
    {
        FakeServiceBusAdministrationAdapter administration = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(admin: administration) });
        });

        var trigger = AzureExt.Trigger.IsLive.ServiceBus("bus");

        await trigger.Execute(runtime.Context);

        Assert.True(administration.ValidateCalled);
    }

    [Fact]
    public async Task ServiceBusIsLiveTrigger_AuthenticatedLevel_UsesNamespaceValidation()
    {
        FakeServiceBusAdministrationAdapter administration = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("bus", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(admin: administration) });
        });

        var trigger = AzureExt.Trigger.IsLive.ServiceBus("bus", AlivenessLevel.Authenticated);

        await trigger.Execute(runtime.Context);

        Assert.True(administration.NamespaceValidateCalled);
        Assert.False(administration.ValidateCalled);
    }

    [Fact]
    public async Task StorageAccountBlobIsLiveTrigger_UsesContainerValidation()
    {
        FakeBlobContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { BlobFactory = new FakeBlobComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.Blob("storage");

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateCalled);
    }

    [Fact]
    public async Task StorageAccountBlobIsLiveTrigger_AuthenticatedLevel_UsesServiceValidation()
    {
        FakeBlobContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { BlobFactory = new FakeBlobComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.Blob("storage", AlivenessLevel.Authenticated);

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateServiceCalled);
        Assert.False(container.ValidateCalled);
    }

    [Fact]
    public async Task StorageAccountTableIsLiveTrigger_UsesTableValidation()
    {
        FakeTableAdapter table = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });

        var trigger = AzureExt.Trigger.IsLive.Table("storage");

        await trigger.Execute(runtime.Context);

        Assert.True(table.ValidateCalled);
        Assert.Equal("table", table.LastTableName);
    }

    [Fact]
    public async Task StorageAccountTableIsLiveTrigger_AuthenticatedLevel_UsesServiceValidation()
    {
        FakeTableAdapter table = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });

        var trigger = AzureExt.Trigger.IsLive.Table("storage", AlivenessLevel.Authenticated);

        await trigger.Execute(runtime.Context);

        Assert.True(table.ValidateServiceCalled);
        Assert.False(table.ValidateCalled);
        Assert.Equal("table", table.LastTableName);
    }

    [Fact]
    public async Task CosmosDbIsLiveTrigger_UsesContainerValidation()
    {
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.CosmosDb("cosmos");

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateCalled);
    }

    [Fact]
    public async Task CosmosDbIsLiveTrigger_AuthenticatedLevel_DoesNotRequireContainerValidation()
    {
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.CosmosDb("cosmos", AlivenessLevel.Authenticated);
        trigger.TimeoutOptions.Timeout = Var.Const(TimeSpan.FromMilliseconds(150));

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateAccountCalled);
        Assert.False(container.ValidateCalled);
        Assert.False(container.ValidateReachabilityCalled);
    }

    [Fact]
    public async Task CosmosDbIsLiveTrigger_ReachableLevel_UsesEndpointReachabilityValidation()
    {
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.CosmosDb("cosmos", AlivenessLevel.Reachable);
        trigger.TimeoutOptions.Timeout = Var.Const(TimeSpan.FromMilliseconds(150));

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateReachabilityCalled);
        Assert.False(container.ValidateAccountCalled);
        Assert.False(container.ValidateCalled);
    }

    [Fact]
    public async Task CosmosDbIsLiveTrigger_UsesConfiguredTimeoutForLocalEndpoint()
    {
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://localhost:8081/;AccountKey=emulator;",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.CosmosDb("cosmos");
        trigger.TimeoutOptions.Timeout = Var.Const(TimeSpan.FromMilliseconds(150));

        await trigger.Execute(runtime.Context);

        Assert.True(container.ValidateCalled);
    }

    [Fact]
    public async Task CosmosDbIsLiveTrigger_TimesOutHungValidation()
    {
        FakeCosmosContainerAdapter container = new()
        {
            ValidateConnectionAsyncHandler = _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task,
        };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://localhost:8081/;AccountKey=emulator;",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        var trigger = AzureExt.Trigger.IsLive.CosmosDb("cosmos");
        trigger.TimeoutOptions.Timeout = Var.Const(TimeSpan.FromMilliseconds(50));

        FrameworkTimeoutException exception = await Assert.ThrowsAsync<FrameworkTimeoutException>(() =>
            trigger.Execute(runtime.Context));

        Assert.Contains("WithTimeout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACosmosItemThatIsNotTheOneItsReferenceNames_IsRefusedBeforeItIsWritten()
    {
        // Setup writes the item and teardown deletes what the reference names. Before, setup silently re-aimed the
        // reference at the item's own id, so the named item was never the one cleaned up.
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        CosmosDbItemArtifactReference<TestItem> reference = AzureExt.Artifact.DB.CosmosDbRef<TestItem>("cosmos", "41", new PartitionKey("tenant-1"));
        CosmosDbItemArtifactData<TestItem> data = new(new TestItem("42", "tenant-1", "Ada"));
        runtime.Context.Artifacts.Add<CosmosDbItemArtifactDescriber<TestItem>, CosmosDbItemArtifactData<TestItem>, CosmosDbItemArtifactReference<TestItem>>("item", reference, data);

        FrameworkConfigurationException refusal = await Assert.ThrowsAsync<FrameworkConfigurationException>(
            () => new CosmosDbItemArtifactDescriber<TestItem>().Setup(runtime.Context, data, reference));

        Assert.Contains("its reference names '41'", refusal.Message, StringComparison.Ordinal);
        Assert.Null(container.UpsertedItem);
        Assert.Equal("41", reference.GetId(runtime.VariableStore));
    }

    [Fact]
    public async Task An_item_written_into_a_container_nobody_created_is_refused_naming_the_container()
    {
        FakeCosmosContainerAdapter container = new() { UpsertFailure = new CosmosException("not found", HttpStatusCode.NotFound, 0, "", 0) };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        CosmosDbItemArtifactReference<TestItem> reference = new("cosmos");
        CosmosDbItemArtifactData<TestItem> data = new(new TestItem("42", "tenant-1", "Ada"));
        runtime.Context.Artifacts.Add<CosmosDbItemArtifactDescriber<TestItem>, CosmosDbItemArtifactData<TestItem>, CosmosDbItemArtifactReference<TestItem>>("item", reference, data);

        FrameworkConfigurationException refused = await Assert.ThrowsAsync<FrameworkConfigurationException>(() => new CosmosDbItemArtifactDescriber<TestItem>().Setup(runtime.Context, data, reference));

        Assert.Contains("'items'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'db'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CosmosDbItemArtifactDescriber_UsesUnifiedFactoryContainer()
    {
        FakeCosmosContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        CosmosDbItemArtifactDescriber<TestItem> describer = new();
        CosmosDbItemArtifactReference<TestItem> reference = new("cosmos");
        CosmosDbItemArtifactData<TestItem> data = new(new TestItem("42", "tenant-1", "Ada"));

        // Held by the run's store, as every set-up artifact is: setup records the item's identity through it.
        runtime.Context.Artifacts.Add<CosmosDbItemArtifactDescriber<TestItem>, CosmosDbItemArtifactData<TestItem>, CosmosDbItemArtifactReference<TestItem>>("item", reference, data);

        await describer.Setup(runtime.Context, data, reference);
        await describer.Deconstruct(runtime.Context, reference);

        Assert.Equal("42", reference.GetId(runtime.VariableStore));
        Assert.Equal(new PartitionKey("tenant-1"), reference.GetPartitionKey(runtime.VariableStore));
        Assert.Equal("42", container.UpsertedItem!.id);
        Assert.Equal(new PartitionKey("tenant-1"), container.UpsertedPartitionKey);
        Assert.Equal("42", container.DeletedId);
        Assert.Equal(new PartitionKey("tenant-1"), container.DeletedPartitionKey);
    }

    [Fact]
    public async Task CosmosDbItemArtifactReference_ResolveToData_UsesUnifiedFactoryContainer()
    {
        FakeCosmosContainerAdapter container = new()
        {
            ReadResponse = new CosmosReadResponse(true, new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":\"42\",\"partitionKey\":\"tenant-1\",\"name\":\"Ada\"}")))
        };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        CosmosDbItemArtifactReference<TestItem> reference = new("cosmos", Var.Const(new PartitionKey("tenant-1")), Var.Const("42"));

        ArtifactResolveResult<CosmosDbItemArtifactDescriber<TestItem>, CosmosDbItemArtifactData<TestItem>, CosmosDbItemArtifactReference<TestItem>> result =
            await reference.ResolveToDataAsync(runtime.Context, ArtifactVersionIdentifier.Default);

        Assert.True(result.Found);
        Assert.Equal("Ada", result.Data!.Item.name);
        Assert.Equal("42", container.ReadId);
        Assert.Equal(new PartitionKey("tenant-1"), container.ReadPartitionKey);
    }

    [Fact]
    public async Task CosmosDbItemArtifactQueryFinder_FindMultiAsync_UsesUnifiedFactoryContainer()
    {
        FakeCosmosContainerAdapter container = new();
        container.QueryItems.Add(new TestItem("1", "p1", "Ada"));
        container.QueryItems.Add(new TestItem("2", "p2", "Grace"));
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("cosmos", new CosmosDbConfig
            {
                ConnectionString = "AccountEndpoint=https://cosmos.test/",
                DatabaseName = "db",
                ContainerName = "items",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { CosmosFactory = new FakeCosmosComponentFactory(container) });
        });

        CosmosDbItemArtifactQueryFinder<TestItem> finder = new("cosmos", Var.Const(new QueryDefinition("SELECT * FROM c")));

        ArtifactFinderResultMulti results = await finder.FindMultiAsync(runtime.Context);

        Assert.Equal(2, results.ArtifactReferences.Length);
        Assert.Equal("SELECT * FROM c", container.LastQuery?.QueryText);
    }

    [Fact]
    public void CosmosModelSchemaResolver_UsesSameSerializedPartitionKeyForValueAndPath()
    {
        JsonNamedCosmosItem item = new("42", "tenant-json");

        string id = CosmosModelSchemaResolver.ResolveId(item);
        PartitionKey partitionKey = CosmosModelSchemaResolver.ResolvePartitionKey(item);
        string partitionKeyPath = CosmosModelSchemaResolver.ResolvePartitionKeyPath<JsonNamedCosmosItem>();

        Assert.Equal("42", id);
        Assert.Equal(new PartitionKey("tenant-json"), partitionKey);
        Assert.Equal("/partitionKey", partitionKeyPath);
    }

    [Fact]
    public async Task StorageAccountBlobArtifactDescriber_UsesUnifiedFactoryContainer()
    {
        FakeBlobContainerAdapter container = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { BlobFactory = new FakeBlobComponentFactory(container) });
        });

        StorageAccountBlobArtifactDescriber describer = new();
        StorageAccountBlobArtifactReference reference = new("storage", Var.Const("samples/a.txt"));
        StorageAccountBlobArtifactData data = new(Encoding.UTF8.GetBytes("hello"), new Dictionary<string, string> { ["env"] = "test" });

        await describer.Setup(runtime.Context, data, reference);
        await describer.Deconstruct(runtime.Context, reference);

        Assert.Equal("samples/a.txt", container.UploadedPath);
        Assert.Equal("hello", Encoding.UTF8.GetString(container.UploadedData!));
        Assert.Equal("test", container.UploadedMetadata!["env"]);
        Assert.Equal("samples/a.txt", container.DeletedPath);
    }

    [Fact]
    public async Task StorageAccountBlobArtifactReference_ResolveToData_UsesUnifiedFactoryContainer()
    {
        FakeBlobContainerAdapter container = new()
        {
            ReadResponse = new BlobReadResponse(true, Encoding.UTF8.GetBytes("hello"), new Dictionary<string, string> { ["env"] = "test" })
        };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { BlobFactory = new FakeBlobComponentFactory(container) });
        });

        StorageAccountBlobArtifactReference reference = new("storage", Var.Const("samples/a.txt"));

        ArtifactResolveResult<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference> result =
            await reference.ResolveToDataAsync(runtime.Context, ArtifactVersionIdentifier.Default);

        Assert.True(result.Found);
        Assert.Equal("hello", Encoding.UTF8.GetString(result.Data!.Data));
        Assert.Equal("test", result.Data.MetaData["env"]);
        Assert.Equal("samples/a.txt", container.ReadPath);
    }

    [Fact]
    public async Task A_blob_in_a_named_container_is_written_read_and_removed_in_that_container()
    {
        FakeBlobContainerAdapter container = new() { ReadResponse = new BlobReadResponse(true, [1], null) };
        RuntimeContext runtime = BlobRuntime(container);
        StorageAccountBlobArtifactReference reference = AzureExt.Artifact.StorageAccount.BlobRef("storage", "archives", "2026/a.zip");

        await new StorageAccountBlobArtifactDescriber().Setup(runtime.Context, new StorageAccountBlobArtifactData([1], []), reference);
        await reference.ResolveToDataAsync(runtime.Context, ArtifactVersionIdentifier.Default);
        await new StorageAccountBlobArtifactDescriber().Deconstruct(runtime.Context, reference);

        Assert.Equal(["archives", "archives", "archives"], container.OpenedContainers);
    }

    [Fact]
    public async Task A_blob_without_a_named_container_lives_in_the_configured_one()
    {
        FakeBlobContainerAdapter container = new();
        RuntimeContext runtime = BlobRuntime(container);

        await new StorageAccountBlobArtifactDescriber().Setup(runtime.Context, new StorageAccountBlobArtifactData([1], []), AzureExt.Artifact.StorageAccount.BlobRef("storage", "a.txt"));

        Assert.Equal(["blob"], container.OpenedContainers);
    }

    [Fact]
    public async Task A_blob_query_finds_every_blob_under_the_prefix_and_each_stays_in_the_queried_container()
    {
        FakeBlobContainerAdapter container = new() { BlobNames = ["slips/b.json", "slips/a.json", "other/c.json"] };
        RuntimeContext runtime = BlobRuntime(container);

        ArtifactFinderResultMulti found = await AzureExt.ArtifactFinder.StorageAccount.BlobQuery("storage", "routing-slips", "slips/").FindMultiAsync(runtime.Context);

        StorageAccountBlobArtifactReference[] references = [.. found.ArtifactReferences.Select(result => (StorageAccountBlobArtifactReference)result.Reference)];
        Assert.Equal(["slips/a.json", "slips/b.json"], references.Select(reference => reference.GetPath(runtime.Context.Variables)));
        Assert.All(references, reference => Assert.Equal("routing-slips", reference.GetContainerName(runtime.Context.Variables)));
    }

    [Fact]
    public async Task A_blob_query_with_nothing_under_the_prefix_finds_nothing()
    {
        RuntimeContext runtime = BlobRuntime(new FakeBlobContainerAdapter { BlobNames = ["other/c.json"] });

        Assert.Null(await AzureExt.ArtifactFinder.StorageAccount.BlobQuery("storage", "slips/").FindAsync(runtime.Context));
    }

    [Fact]
    public async Task A_blob_that_appears_later_is_waited_for_and_what_it_holds_is_returned()
    {
        FakeBlobContainerAdapter container = new() { ReadResponse = new BlobReadResponse(true, Encoding.UTF8.GetBytes("arrived"), null) };
        container.UpcomingReads.Enqueue(new BlobReadResponse(false, null, null));
        container.UpcomingReads.Enqueue(new BlobReadResponse(false, null, null));
        RuntimeContext runtime = BlobRuntime(container);

        var appeared = await AzureExt.Event.Blob.Appeared("storage", "archives", "out/result.zip").DoEventPolling(runtime.Context);

        Assert.Equal("arrived", Encoding.UTF8.GetString(appeared!.Data.Data));
        Assert.Empty(container.UpcomingReads);
        Assert.All(container.OpenedContainers, opened => Assert.Equal("archives", opened));
    }

    [Fact]
    public void An_appearance_wait_asks_the_environment_for_the_resource_it_watches()
    {
        (string Kind, string Identifier)[] asked =
        [
            Requirement(AzureExt.Event.Blob.Appeared("storage", "a.txt")),
            Requirement(AzureExt.Event.Table.Appeared<TestTableEntity>("storage", "orders", "p", "r")),
            Requirement(AzureExt.Event.CosmosDb.Appeared<object>("cosmos", "id", Var.Const(new PartitionKey("p")))),
            Requirement(AzureExt.Event.SqlDatabase.Appeared<object>("sql", "1")),
        ];

        Assert.Equal(
            [(AzureResourceKinds.StorageAccount, "storage"), (AzureResourceKinds.StorageAccount, "storage"), (AzureResourceKinds.CosmosDb, "cosmos"), (AzureResourceKinds.SqlDatabase, "sql")],
            asked);

        static (string, string) Requirement(TestFramework.Core.Environment.IHasEnvironmentRequirements step)
        {
            TestFramework.Core.Environment.EnvironmentRequirement requirement = Assert.Single(step.GetEnvironmentRequirements(null!));
            return (requirement.ResourceKind, requirement.ResourceIdentifier);
        }
    }

    private static RuntimeContext BlobRuntime(FakeBlobContainerAdapter container) => RuntimeContext.Create(services =>
    {
        services.Declare("storage", new StorageAccountConfig
        {
            ConnectionString = "UseDevelopmentStorage=true",
            BlobContainerName = "blob",
        });
        services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { BlobFactory = new FakeBlobComponentFactory(container) });
    });

    [Fact]
    public async Task StorageAccountTableEntityArtifactDescriber_UsesUnifiedFactoryTable()
    {
        FakeTableAdapter table = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });

        StorageAccountTableEntityArtifactDescriber<TestTableEntity> describer = new();
        StorageAccountTableEntityArtifactReference<TestTableEntity> reference = new("storage", Var.Const("orders"), Var.Const("partition"), Var.Const("row"));
        TestTableEntity entity = new() { PartitionKey = "partition", RowKey = "row", Name = "Ada" };
        StorageAccountTableEntityArtifactData<TestTableEntity> data = new(entity);

        await describer.Setup(runtime.Context, data, reference);
        await describer.Deconstruct(runtime.Context, reference);

        Assert.Equal("orders", table.LastTableName);
        Assert.Same(entity, table.UpsertedEntity);
        Assert.Equal(("partition", "row"), table.DeletedEntity);
    }

    [Fact]
    public async Task StorageAccountTableEntityArtifactReference_ResolveToData_UsesUnifiedFactoryTable()
    {
        FakeTableAdapter table = new()
        {
            ReadEntity = new TestTableEntity { PartitionKey = "partition", RowKey = "row", Name = "Grace" }
        };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });

        StorageAccountTableEntityArtifactReference<TestTableEntity> reference = new("storage", Var.Const("orders"), Var.Const("partition"), Var.Const("row"));

        ArtifactResolveResult<StorageAccountTableEntityArtifactDescriber<TestTableEntity>, StorageAccountTableEntityArtifactData<TestTableEntity>, StorageAccountTableEntityArtifactReference<TestTableEntity>> result =
            await reference.ResolveToDataAsync(runtime.Context, ArtifactVersionIdentifier.Default);

        Assert.True(result.Found);
        Assert.Equal("Grace", result.Data!.Entity.Name);
        Assert.Equal(("partition", "row"), table.ReadKeys);
    }

    [Fact]
    public async Task StorageAccountTableEntityArtifactQueryFinder_FindMultiAsync_UsesUnifiedFactoryTable()
    {
        FakeTableAdapter table = new();
        table.QueryResults.Add(new TestTableEntity { PartitionKey = "p1", RowKey = "r1", Name = "Ada" });
        table.QueryResults.Add(new TestTableEntity { PartitionKey = "p2", RowKey = "r2", Name = "Grace" });
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig
            {
                ConnectionString = "UseDevelopmentStorage=true",
                BlobContainerName = "blob",
                TableName = "table",
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });

        StorageAccountTableEntityArtifactQueryFinder<TestTableEntity> finder = new("storage", Var.Const("orders"), "PartitionKey ne ''");

        ArtifactFinderResultMulti results = await finder.FindMultiAsync(runtime.Context);

        Assert.Equal(2, results.ArtifactReferences.Length);
        Assert.Equal("PartitionKey ne ''", table.LastFilter);
        Assert.Equal("orders", table.LastTableName);
    }

    [Fact]
    public async Task A_table_query_filters_by_a_value_the_run_supplies()
    {
        FakeTableAdapter table = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("storage", new StorageAccountConfig { ConnectionString = "UseDevelopmentStorage=true" });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { TableFactory = new FakeTableComponentFactory(table) });
        });
        runtime.VariableStore.SetVariable("customerId", "c-42");

        await AzureExt.ArtifactFinder.StorageAccount
            .TableQuery<TestTableEntity>("storage", "orders", Var.Ref<string>("customerId").Transform(id => $"PartitionKey eq '{id}'"))
            .FindMultiAsync(runtime.Context);

        Assert.Equal("PartitionKey eq 'c-42'", table.LastFilter);
    }

    [Fact]
    public async Task ServiceBusCreateTempSubscriptionStep_UsesUnifiedFactoryAdministration()
    {
        FakeServiceBusAdministrationAdapter administration = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = "default-sub",
                RequiresSession = true,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(admin: administration) });
        });

        ServiceBusCreateTempSubscriptionStep step = new("topic", "tmp-123", Var.Const("m1"), Var.Const("c1"), TimeSpan.FromMinutes(5));

        await step.Execute(runtime.Context);

        Assert.Equal("orders-topic", administration.CreatedOptions!.TopicName);
        Assert.Equal("tmp-123", administration.CreatedOptions.SubscriptionName);
        CorrelationRuleFilter filter = Assert.IsType<CorrelationRuleFilter>(administration.CreatedRuleOptions!.Filter);
        Assert.Equal("m1", filter.MessageId);
        Assert.Equal("c1", filter.CorrelationId);
    }

    [Fact]
    public async Task ServiceBusDeleteTempSubscriptionStep_UsesUnifiedFactoryAdministration()
    {
        FakeServiceBusAdministrationAdapter administration = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = "default-sub",
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(admin: administration) });
        });

        ServiceBusDeleteTempSubscriptionStep step = new("topic", "tmp-123");

        await step.Execute(runtime.Context);

        Assert.Equal(("orders-topic", "tmp-123"), administration.DeletedSubscription);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_UsesUnifiedFactoryPumpAndHonorsPredicate()
    {
        ServiceBusReceivedMessage receivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "m1", correlationId: "c1", body: new BinaryData("payload"));
        FakeServiceBusMessagePump pump = new() { MessageToReturn = receivedMessage };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = "default-sub",
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });

        ServiceBusProcessEvent step = AzureExt.Event.ServiceBus.MessageReceived("topic").WithMessageId(Var.Const("m1")).WithCorrelationId(Var.Const("c1")).Where(Var.Const<Func<ServiceBusReceivedMessage, bool>>(message => message.MessageId == "m1")).CompleteMessage(Var.Const(true));

        var result = await step.DoEventPolling(runtime.Context);

        Assert.NotNull(result);
        Assert.Same(receivedMessage, result!.Message);
        Assert.Equal("m1", pump.LastRequest!.Value.MessageId);
        Assert.Equal("c1", pump.LastRequest.Value.CorrelationId);
        Assert.True(pump.LastRequest.Value.CompleteMessage);
        Assert.Equal("default-sub", pump.SubscriptionName);
        Assert.True(pump.LastRequest.Value.Predicate!(receivedMessage));
    }

    /// <summary>A filter's state: remembers what it has seen, so a later message is judged against earlier ones.</summary>
    private sealed class SeenIds
    {
        private readonly HashSet<string> seen = [];

        public bool FirstSighting(ServiceBusReceivedMessage message) => seen.Add(message.MessageId);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_AStatefulFilterReadsItsStateFromTheRun()
    {
        ServiceBusReceivedMessage receivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "m1", body: new BinaryData("payload"));
        FakeServiceBusMessagePump pump = new() { MessageToReturn = receivedMessage };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = "default-sub",
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });
        SeenIds seen = new();
        runtime.VariableStore.SetVariable("seen", seen);

        ServiceBusProcessEvent step = AzureExt.Event.ServiceBus.MessageReceived("topic")
            .Where(Var.Ref<SeenIds>("seen"), (state, message) => state!.FirstSighting(message));

        await step.DoEventPolling(runtime.Context);

        Func<ServiceBusReceivedMessage, bool> predicate = pump.LastRequest!.Value.Predicate!;
        Assert.True(predicate(receivedMessage));
        Assert.False(predicate(receivedMessage));
        Assert.False(seen.FirstSighting(receivedMessage));
    }

    [Fact]
    public void ServiceBusProcessEvent_AStatefulFilterRequiresItsStateTyped()
    {
        StepIOContract contract = new();

        AzureExt.Event.ServiceBus.MessageReceived("topic")
            .Where(Var.Ref<SeenIds>("seen"), (state, message) => state!.FirstSighting(message))
            .DeclareIO(contract);

        StepIOEntry input = Assert.Single(contract.Inputs);
        Assert.Equal(("seen", typeof(SeenIds), true), (input.Key, input.DeclaredType, input.Required));
    }

    [Fact]
    public void ServiceBusProcessEvent_APlainFilterStaysAnOptionalInput()
    {
        StepIOContract contract = new();

        AzureExt.Event.ServiceBus.MessageReceived("topic")
            .Where(Var.Ref<Func<ServiceBusReceivedMessage, bool>>("filter"))
            .DeclareIO(contract);

        StepIOEntry input = Assert.Single(contract.Inputs);
        Assert.Equal(("filter", false), (input.Key, input.Required));
    }

    [Fact]
    public void ServiceBusProcessEvent_TheLastFilterWins()
    {
        StepIOContract contract = new();

        AzureExt.Event.ServiceBus.MessageReceived("topic")
            .Where(Var.Ref<SeenIds>("seen"), (state, message) => state!.FirstSighting(message))
            .Where(Var.Ref<Func<ServiceBusReceivedMessage, bool>>("filter"))
            .DeclareIO(contract);

        Assert.Equal("filter", Assert.Single(contract.Inputs).Key);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_AllowsQueueConfigWithoutSubscription_NonSession()
    {
        ServiceBusReceivedMessage receivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "q1", body: new BinaryData("payload"));
        FakeServiceBusMessagePump pump = new() { MessageToReturn = receivedMessage };
        FakeServiceBusSender sender = new();
        FakeServiceBusComponentFactory serviceBusFactory = new(sender: sender, pump: pump);
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("queue", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders-queue",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = serviceBusFactory });
        });

        ServiceBusMessage sendMessage = new("payload") { MessageId = "q1" };
        ServiceBusSendTrigger sendTrigger = AzureExt.Trigger.ServiceBus.Send("queue", Var.Const(sendMessage));
        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("queue").WithMessageId(Var.Const("q1"));

        await sendTrigger.Execute(runtime.Context);
        var result = await receiveEvent.DoEventPolling(runtime.Context);

        Assert.Equal(sendMessage.MessageId, sender.MessageSent!.MessageId);
        Assert.NotNull(result);
        Assert.Same(receivedMessage, result!.Message);
        Assert.Null(pump.SubscriptionName);
        Assert.Equal("q1", pump.LastRequest!.Value.MessageId);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_AllowsQueueConfigWithoutSubscription_Session()
    {
        ServiceBusReceivedMessage receivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "q2", body: new BinaryData("payload"));
        FakeServiceBusMessagePump pump = new() { MessageToReturn = receivedMessage };
        FakeServiceBusSender sender = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("queue", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders-session-queue",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = true,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(sender: sender, pump: pump) });
        });

        ServiceBusMessage sendMessage = new("payload") { MessageId = "q2" };
        ServiceBusSendTrigger sendTrigger = AzureExt.Trigger.ServiceBus.Send("queue", Var.Const(sendMessage));
        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("queue").WithMessageId(Var.Const("q2"));

        await sendTrigger.Execute(runtime.Context);
        var result = await receiveEvent.DoEventPolling(runtime.Context);

        Assert.Equal(sendMessage.MessageId, sender.MessageSent!.MessageId);
        Assert.False(string.IsNullOrWhiteSpace(sender.MessageSent.SessionId));
        Assert.NotNull(result);
        Assert.Same(receivedMessage, result!.Message);
        Assert.Null(pump.SubscriptionName);
        Assert.Equal("q2", pump.LastRequest!.Value.MessageId);
    }

    /// <summary>
    /// A mistyped identifier names what the run does have.
    /// </summary>
    /// <remarks>
    /// The store owned this refusal and the one reader owns it now, so the case moved rather than being
    /// deleted with the type. What it pins is unchanged: the identifiers belong in the exception's Available
    /// list rather than concatenated into the sentence, because that is what renders as a list.
    /// </remarks>
    [Fact]
    public void AMistypedIdentifierNamesWhatTheRunHas()
    {
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("orders", new FunctionAppConfig { BaseUrl = "https://example.test/", Code = "secret" });
            services.Declare("billing", new FunctionAppConfig { BaseUrl = "https://example.test/", Code = "secret" });
        });

        TestFramework.Core.Exceptions.FrameworkConfigurationException exception =
            Assert.Throws<TestFramework.Core.Exceptions.FrameworkConfigurationException>(
                () => runtime.Context.Configured<FunctionAppConfig>("Orders"));

        Assert.Contains("'Orders'", exception.Message, StringComparison.Ordinal);
        Assert.Equal(["billing", "orders"], exception.AvailableOptions);
        Assert.Contains("billing", exception.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A run that was told how to read a record but given none says so.
    /// </summary>
    [Fact]
    public void ARunWithNothingConfiguredSaysSo()
    {
        RuntimeContext runtime = RuntimeContext.Create(
            services => services.AddSingleton(AzureConfigShapes.For<FunctionAppConfig>()));

        TestFramework.Core.Exceptions.FrameworkConfigurationException exception =
            Assert.Throws<TestFramework.Core.Exceptions.FrameworkConfigurationException>(
                () => runtime.Context.Configured<FunctionAppConfig>("orders"));

        Assert.Contains("Nothing in this run supplies", exception.Message, StringComparison.Ordinal);
        Assert.Empty(exception.AvailableOptions);
    }

    [Fact]
    public void ServiceBusProcessEvent_PreStep_ResolvesAVariableBackedTimeout()
    {
        // Regression guard: CreatePreStep used to resolve the timeout against a null store, which only
        // worked because the default timeout is a ConstVariable that ignores it.
        RuntimeContext runtime = RuntimeContext.Create(_ => { });
        runtime.VariableStore.SetVariable("waitTimeout", TimeSpan.FromSeconds(42));

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("topic").WithCorrelationId(Var.Const("c1")).WithTempSubscription();
        receiveEvent.TimeoutOptions.Timeout = Var.Ref<TimeSpan>("waitTimeout");

        StepGeneric? preStep = ((IHasPreStep)receiveEvent).CreatePreStep(runtime.VariableStore);

        Assert.NotNull(preStep);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_CompletesByDefault_AndAbandonsNonMatchingOnAQueue()
    {
        FakeServiceBusMessagePump pump = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("queue", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders-queue",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("queue").WithMessageId(Var.Const("q1"));

        await receiveEvent.DoEventPolling(runtime.Context);

        Assert.True(pump.LastRequest!.Value.CompleteMessage);
        Assert.True(pump.LastRequest.Value.AbandonNonMatching);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_HonoursAnExplicitOptOutFromCompletion()
    {
        FakeServiceBusMessagePump pump = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("queue", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = "orders-queue",
                TopicName = null,
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("queue").WithMessageId(Var.Const("q1")).CompleteMessage(Var.Const(false));

        await receiveEvent.DoEventPolling(runtime.Context);

        Assert.False(pump.LastRequest!.Value.CompleteMessage);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_DoesNotAbandonOnATemporarySubscription()
    {
        // A temp subscription filters server-side, so every delivered message matches by construction.
        FakeServiceBusMessagePump pump = new();
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("topic").WithCorrelationId(Var.Const("c1")).WithTempSubscription();

        // Planning first, like the runner: the pre-step decision arms the temporary subscription, and
        // polling refuses a flag that differs from what planning saw.
        ((IHasPreStep)receiveEvent).CreatePreStep(runtime.VariableStore);
        await receiveEvent.DoEventPolling(runtime.Context);

        Assert.False(pump.LastRequest!.Value.AbandonNonMatching);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_UsesTemporarySubscriptionForTopicReceive()
    {
        ServiceBusReceivedMessage receivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "t1", body: new BinaryData("payload"));
        FakeServiceBusMessagePump pump = new() { MessageToReturn = receivedMessage };
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory { ServiceBusFactory = new FakeServiceBusComponentFactory(pump: pump) });
        });

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("topic").WithMessageId(Var.Const("t1")).WithTempSubscription();

        StepGeneric? preStep = ((IHasPreStep)receiveEvent).CreatePreStep(runtime.VariableStore);
        StepGeneric? cleanupStep = ((IHasCleanupStep)receiveEvent).CreateCleanupStep(runtime.VariableStore);
        var result = await receiveEvent.DoEventPolling(runtime.Context);

        Assert.IsType<ServiceBusCreateTempSubscriptionStep>(preStep);
        Assert.IsType<ServiceBusDeleteTempSubscriptionStep>(cleanupStep);
        Assert.NotNull(result);
        Assert.Same(receivedMessage, result!.Message);
        Assert.NotNull(pump.SubscriptionName);
        Assert.StartsWith("tmp-", pump.SubscriptionName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServiceBusProcessEvent_ThrowsWhenTopicConfigIsMissingSubscription()
    {
        RuntimeContext runtime = RuntimeContext.Create(services =>
        {
            services.Declare("topic", new ServiceBusConfig
            {
                ConnectionString = "Endpoint=sb://orders/",
                QueueName = null,
                TopicName = "orders-topic",
                SubscriptionName = null,
                RequiresSession = false,
            });
            services.AddSingleton<IAzureComponentFactory>(new FakeAzureComponentFactory());
        });

        ServiceBusProcessEvent receiveEvent = AzureExt.Event.ServiceBus.MessageReceived("topic").WithMessageId(Var.Const("missing-sub"));

        FrameworkConfigurationException exception = await Assert.ThrowsAsync<FrameworkConfigurationException>(() =>
            receiveEvent.DoEventPolling(runtime.Context));

        Assert.Contains("createTempSubscription", exception.Message, StringComparison.Ordinal);
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static void AssertIdentifierRoundTrip<TIdentifier>(string value, Func<string, TIdentifier> create, Func<TIdentifier, string> toString)
    {
        TIdentifier identifier = create(value);

        Assert.Equal(value, toString(identifier));
        Assert.Equal(value, identifier?.ToString());
    }

    /// <summary>
    /// What a test hands a step it drives directly.
    /// </summary>
    /// <remarks>
    /// This used to build Core's logger and stores by reflection, because their constructors are internal
    /// and a package cannot reach them. <c>RunContext.Detached</c> exists now, so the reflection is gone -
    /// the hole it was working around was in Core's public surface, not in this suite.
    /// </remarks>
    private sealed class RuntimeContext
    {
        private RuntimeContext(Action<IServiceCollection>? configureServices, IRunDebugger? debugger)
        {
            ServiceCollection services = new();
            configureServices?.Invoke(services);

            Context = RunContext.Detached(new DetachedContextOptions { Services = services.BuildServiceProvider(), Debugger = debugger });
        }

        /// <summary>The context to pass to a step, with stores nothing else shares.</summary>
        public RunContext Context { get; }

        public IServiceProvider ServiceProvider => Context.Services;

        public ScopedLogger Logger => Context.Logger;

        public VariableStore VariableStore => Context.Variables;

        public ArtifactStore ArtifactStore => Context.Artifacts;

        /// <summary>
        /// The same stores and services, with a token the test can cancel.
        /// </summary>
        /// <param name="cancellationToken">What stops the step.</param>
        /// <returns>The context.</returns>
        public RunContext ContextWith(CancellationToken cancellationToken)
            => RunContext.Ambient(ServiceProvider, VariableStore, ArtifactStore, Logger, Context.Values, cancellationToken);

        public static RuntimeContext Create(Action<IServiceCollection>? configureServices = null, IRunDebugger? debugger = null) => new(configureServices, debugger);
    }

    private sealed class RecordingRunDebugger : IRunDebugger
    {
        private readonly object logGate = new();
        private readonly List<DebugLogEntry> logEntries = [];

        public IReadOnlyList<DebugLogEntry> LogEntries
        {
            get { lock (logGate) { return [.. logEntries]; } }
        }

        /// <summary>
        /// Waits until a log entry matching <paramref name="predicate"/> has been delivered.
        /// </summary>
        /// <remarks>
        /// Log delivery is asynchronous: the run session queues entries and a single consumer
        /// drains them. A test that finishes a timeline run is flushed automatically, but one that
        /// invokes a step directly never finishes the session, so asserting immediately races the
        /// drain. Waiting is what makes those assertions deterministic.
        /// </remarks>
        /// <summary>What was delivered by the time a wait gave up, so a failure can be read.</summary>
        public string Delivered { get; private set; } = string.Empty;

        public async Task<bool> WaitForLogAsync(Func<DebugLogEntry, bool> predicate, TimeSpan? timeout = null)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout ?? TimeSpan.FromSeconds(5));
            while (true)
            {
                if (LogEntries.Any(predicate))
                    return true;

                if (DateTime.UtcNow >= deadline)
                {
                    Delivered = string.Join(" | ", LogEntries.Select(DebugLogTemplate.Render));
                    return false;
                }

                await Task.Delay(15).ConfigureAwait(false);
            }
        }

        public Task SignalInitTimelineRunAsync(string sessionId, DebugRunStart start) => Task.CompletedTask;

        public Task SignalEntityTransitionAsync(string sessionId, DebugEntityTransition transition) => Task.CompletedTask;

        public Task SignalValueUpdateAsync(string sessionId, DebugValueUpdate update) => Task.CompletedTask;

        public Task SignalLogEntryAsync(string sessionId, DebugLogEntry entry)
        {
            // Written from the session's drain thread, read from the test thread.
            lock (logGate) { logEntries.Add(entry); }
            return Task.CompletedTask;
        }

        public Task SignalAssertionAsync(string sessionId, DebugAssertionEntry entry) => Task.CompletedTask;

        public Task SignalTimelineRunFinishedAsync(string sessionId, DebugRunJudgement judgement) => Task.CompletedTask;

        public Task SignalAndWaitBreakpointHitAsync(string sessionId, string stage, int stepId) => Task.CompletedTask;
    }

    private sealed class NullRunDebugger : IRunDebugger
    {
        public Task SignalInitTimelineRunAsync(string sessionId, DebugRunStart start) => Task.CompletedTask;

        public Task SignalEntityTransitionAsync(string sessionId, DebugEntityTransition transition) => Task.CompletedTask;

        public Task SignalValueUpdateAsync(string sessionId, DebugValueUpdate update) => Task.CompletedTask;

        public Task SignalLogEntryAsync(string sessionId, DebugLogEntry entry) => Task.CompletedTask;

        public Task SignalAssertionAsync(string sessionId, DebugAssertionEntry entry) => Task.CompletedTask;

        public Task SignalTimelineRunFinishedAsync(string sessionId, DebugRunJudgement judgement) => Task.CompletedTask;

        public Task SignalAndWaitBreakpointHitAsync(string sessionId, string stage, int stepId) => Task.CompletedTask;
    }

    private sealed class FakeAzureComponentFactory : IAzureComponentFactory
    {
        public ICosmosComponentFactory Cosmos { get; init; } = new FakeCosmosComponentFactory(new FakeCosmosContainerAdapter());
        public IBlobComponentFactory Blob { get; init; } = new FakeBlobComponentFactory(new FakeBlobContainerAdapter());
        public ITableComponentFactory Table { get; init; } = new FakeTableComponentFactory(new FakeTableAdapter());
        public IServiceBusComponentFactory ServiceBus { get; init; } = new FakeServiceBusComponentFactory();
        public IHttpComponentFactory Http { get; init; } = new FakeHttpComponentFactory(new FakeHttpRequestSender(new HttpResponseMessage(HttpStatusCode.OK)));

        public ICosmosComponentFactory CosmosFactory { init => Cosmos = value; }
        public IBlobComponentFactory BlobFactory { init => Blob = value; }
        public ITableComponentFactory TableFactory { init => Table = value; }
        public IServiceBusComponentFactory ServiceBusFactory { init => ServiceBus = value; }
        public IHttpComponentFactory HttpFactory { init => Http = value; }
    }

    private sealed class FakeCosmosComponentFactory(FakeCosmosContainerAdapter container) : ICosmosComponentFactory
    {
        public ICosmosContainerAdapter CreateContainer(Resolved<CosmosDbConfig> cosmos) => container;
    }

    private sealed class FakeCosmosContainerAdapter : ICosmosContainerAdapter
    {
        public bool ValidateReachabilityCalled { get; private set; }
        public bool ValidateAccountCalled { get; private set; }
        public bool ValidateCalled { get; private set; }
        public Func<CancellationToken, Task>? ValidateReachabilityAsyncHandler { get; set; }
        public Func<CancellationToken, Task>? ValidateAccountConnectionAsyncHandler { get; set; }
        public Func<CancellationToken, Task>? ValidateConnectionAsyncHandler { get; set; }
        public TestItem? UpsertedItem { get; private set; }
        public PartitionKey UpsertedPartitionKey { get; private set; } = PartitionKey.Null;
        public string? DeletedId { get; private set; }
        public PartitionKey DeletedPartitionKey { get; private set; } = PartitionKey.Null;
        public string? ReadId { get; private set; }
        public PartitionKey ReadPartitionKey { get; private set; } = PartitionKey.Null;
        public CosmosReadResponse ReadResponse { get; set; } = new(false, null);
        public QueryDefinition? LastQuery { get; private set; }
        public List<object> QueryItems { get; } = [];

        public Task ValidateAccountReachabilityAsync(CancellationToken cancellationToken)
        {
            ValidateReachabilityCalled = true;
            return ValidateReachabilityAsyncHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }

        public Task ValidateAccountConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateAccountCalled = true;
            return ValidateAccountConnectionAsyncHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }

        public Task ValidateConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateCalled = true;
            return ValidateConnectionAsyncHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }

        public Task DeleteItemAsync<TItem>(string id, PartitionKey partitionKey, CancellationToken cancellationToken)
        {
            DeletedId = id;
            DeletedPartitionKey = partitionKey;
            return Task.CompletedTask;
        }

        public Exception? UpsertFailure { get; init; }

        public Task UpsertItemAsync<TItem>(TItem item, PartitionKey partitionKey, CancellationToken cancellationToken)
        {
            if (UpsertFailure is not null)
                throw UpsertFailure;

            UpsertedItem = item as TestItem;
            UpsertedPartitionKey = partitionKey;
            return Task.CompletedTask;
        }

        public Task<CosmosReadResponse> ReadItemAsync(string id, PartitionKey partitionKey, CancellationToken cancellationToken)
        {
            ReadId = id;
            ReadPartitionKey = partitionKey;
            return Task.FromResult(ReadResponse);
        }

        public async IAsyncEnumerable<TItem> QueryItemsAsync<TItem>(QueryDefinition query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastQuery = query;
            foreach (object item in QueryItems)
            {
                yield return (TItem)item;
                await Task.Yield();
            }
        }
    }

    private sealed class FakeBlobComponentFactory(FakeBlobContainerAdapter container) : IBlobComponentFactory
    {
        public IBlobContainerAdapter CreateContainer(Resolved<StorageAccountConfig> account, string containerName)
        {
            container.OpenedContainers.Add(containerName);
            return container;
        }
    }

    private sealed class FakeBlobContainerAdapter : IBlobContainerAdapter
    {
        public bool ValidateServiceCalled { get; private set; }
        public bool ValidateCalled { get; private set; }
        public string? UploadedPath { get; private set; }
        public byte[]? UploadedData { get; private set; }
        public IReadOnlyDictionary<string, string>? UploadedMetadata { get; private set; }
        public string? DeletedPath { get; private set; }
        public string? ReadPath { get; private set; }
        public BlobReadResponse ReadResponse { get; set; } = new(false, null, null);

        public Task ValidateServiceConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateServiceCalled = true;
            return Task.CompletedTask;
        }

        public Task ValidateConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateCalled = true;
            return Task.CompletedTask;
        }

        public Task DeleteBlobAsync(string path, CancellationToken cancellationToken)
        {
            DeletedPath = path;
            return Task.CompletedTask;
        }

        public Task UploadBlobAsync(string path, byte[] data, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken)
        {
            UploadedPath = path;
            UploadedData = data;
            UploadedMetadata = metadata;
            return Task.CompletedTask;
        }

        public Queue<BlobReadResponse> UpcomingReads { get; } = new();

        public Task<BlobReadResponse> ReadBlobAsync(string path, CancellationToken cancellationToken)
        {
            ReadPath = path;
            return Task.FromResult(UpcomingReads.Count > 0 ? UpcomingReads.Dequeue() : ReadResponse);
        }

        public List<string> OpenedContainers { get; } = [];
        public string[] BlobNames { get; init; } = [];

        public async IAsyncEnumerable<string> ListBlobNamesAsync(string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (string name in BlobNames.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
                yield return name;
        }
    }

    private sealed class FakeTableComponentFactory(FakeTableAdapter table) : ITableComponentFactory
    {
        public ITableAdapter CreateTable(Resolved<StorageAccountConfig> account, string tableName)
        {
            table.LastTableName = tableName;
            return table;
        }
    }

    private sealed class FakeTableAdapter : ITableAdapter
    {
        public bool ValidateServiceCalled { get; private set; }
        public bool ValidateCalled { get; private set; }
        public string? LastTableName { get; set; }
        public object? UpsertedEntity { get; private set; }
        public (string PartitionKey, string RowKey)? DeletedEntity { get; private set; }
        public (string PartitionKey, string RowKey)? ReadKeys { get; private set; }
        public object? ReadEntity { get; set; }
        public string? LastFilter { get; private set; }
        public List<object> QueryResults { get; } = [];

        public Task ValidateServiceConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateServiceCalled = true;
            return Task.CompletedTask;
        }

        public Task ValidateConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateCalled = true;
            return Task.CompletedTask;
        }

        public Task UpsertEntityAsync<T>(T entity, CancellationToken cancellationToken) where T : class, ITableEntity
        {
            UpsertedEntity = entity;
            return Task.CompletedTask;
        }

        public Task DeleteEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken)
        {
            DeletedEntity = (partitionKey, rowKey);
            return Task.CompletedTask;
        }

        public Task<TableReadResponse<T>> GetEntityAsync<T>(string partitionKey, string rowKey, CancellationToken cancellationToken) where T : class, ITableEntity
        {
            ReadKeys = (partitionKey, rowKey);
            return Task.FromResult(ReadEntity is T entity
                ? new TableReadResponse<T>(true, entity)
                : new TableReadResponse<T>(false, null));
        }

        public async IAsyncEnumerable<T> QueryEntitiesAsync<T>(string filter, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) where T : class, ITableEntity
        {
            LastFilter = filter;
            foreach (object result in QueryResults)
            {
                yield return (T)result;
                await Task.Yield();
            }
        }
    }

    private sealed class FakeServiceBusComponentFactory(
        FakeServiceBusSender? sender = null,
        FakeServiceBusMessagePump? pump = null,
        FakeServiceBusAdministrationAdapter? admin = null) : IServiceBusComponentFactory
    {
        private readonly FakeServiceBusSender _sender = sender ?? new FakeServiceBusSender();
        private readonly FakeServiceBusMessagePump _pump = pump ?? new FakeServiceBusMessagePump();
        private readonly FakeServiceBusAdministrationAdapter _admin = admin ?? new FakeServiceBusAdministrationAdapter();

        public FakeServiceBusSender Sender => _sender;

        public IServiceBusSenderAdapter CreateSender(Resolved<ServiceBusConfig> serviceBus) => _sender;

        public IServiceBusMessagePump CreateMessagePump(Resolved<ServiceBusConfig> serviceBus, string? subscriptionName)
        {
            _pump.SubscriptionName = subscriptionName;
            return _pump;
        }

        public IServiceBusAdministrationAdapter CreateAdministration(Resolved<ServiceBusConfig> serviceBus) => _admin;
    }

    private sealed class FakeServiceBusSender : IServiceBusSenderAdapter
    {
        public ServiceBusMessage? MessageSent { get; private set; }

        public List<ServiceBusMessage> MessagesSent { get; } = [];

        public Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken)
        {
            MessageSent = message;
            MessagesSent.Add(message);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeServiceBusMessagePump : IServiceBusMessagePump
    {
        public ServiceBusReceiveRequest? LastRequest { get; private set; }
        public string? SubscriptionName { get; set; }
        public ServiceBusReceivedMessage MessageToReturn { get; set; } = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "default", body: new BinaryData("payload"));

        public Task<ServiceBusReceivedMessage> ReceiveMessageAsync(ServiceBusReceiveRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(MessageToReturn);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeServiceBusAdministrationAdapter : IServiceBusAdministrationAdapter
    {
        public bool NamespaceValidateCalled { get; private set; }
        public bool ValidateCalled { get; private set; }
        public CreateSubscriptionOptions? CreatedOptions { get; private set; }
        public CreateRuleOptions? CreatedRuleOptions { get; private set; }
        public (string TopicName, string SubscriptionName)? DeletedSubscription { get; private set; }

        public Task ValidateNamespaceConnectionAsync(CancellationToken cancellationToken)
        {
            NamespaceValidateCalled = true;
            return Task.CompletedTask;
        }

        public Task ValidateConnectionAsync(CancellationToken cancellationToken)
        {
            ValidateCalled = true;
            return Task.CompletedTask;
        }

        public Task CreateSubscriptionAsync(CreateSubscriptionOptions options, CreateRuleOptions? ruleOptions, CancellationToken cancellationToken)
        {
            CreatedOptions = options;
            CreatedRuleOptions = ruleOptions;
            return Task.CompletedTask;
        }

        public Task DeleteSubscriptionAsync(string topicName, string subscriptionName, CancellationToken cancellationToken)
        {
            DeletedSubscription = (topicName, subscriptionName);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHttpComponentFactory(FakeHttpRequestSender sender) : IHttpComponentFactory
    {
        public IHttpRequestSender CreateSender() => sender;
    }

    private sealed class StubLogicAppWorkflowMetadataProvider((string Identifier, string WorkflowName) match, LogicAppWorkflowMode mode) : ILogicAppWorkflowMetadataProvider
    {
        public bool TryGetWorkflowMode(LogicAppIdentifier identifier, string workflowName, out LogicAppWorkflowMode resolvedMode)
        {
            if (string.Equals(identifier.Identifier, match.Identifier, StringComparison.Ordinal)
                && string.Equals(workflowName, match.WorkflowName, StringComparison.Ordinal))
            {
                resolvedMode = mode;
                return true;
            }

            resolvedMode = LogicAppWorkflowMode.Unknown;
            return false;
        }
    }

    private sealed class StubLogicAppConsumptionManagementRequestAuthorizer(string token) : ILogicAppConsumptionManagementRequestAuthorizer
    {
        public Task AuthorizeAsync(LogicAppIdentifier identifier, LogicAppConfig config, HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return Task.CompletedTask;
        }
    }

    private sealed class HangingHttpComponentFactory(HangingHttpRequestSender sender) : IHttpComponentFactory
    {
        public IHttpRequestSender CreateSender() => sender;
    }

    private sealed class RouteAwareHttpComponentFactory(RouteAwareLogicAppHttpRequestSender sender) : IHttpComponentFactory
    {
        public IHttpRequestSender CreateSender() => sender;
    }

    private sealed class FakeHttpRequestSender(params HttpResponseMessage[] responses) : IHttpRequestSender
    {
        private int _nextResponseIndex;

        public List<HttpRequestMessage> Requests { get; } = [];
        public IReadOnlyList<HttpResponseMessage> Responses => responses;

        public HttpRequestMessage? Request => Requests.LastOrDefault();

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await CloneRequestAsync(request, cancellationToken));
            HttpResponseMessage response = _nextResponseIndex < responses.Length
                ? responses[_nextResponseIndex++]
                : responses.Last();
            return await CloneResponseAsync(response, cancellationToken);
        }

        private static async Task<HttpResponseMessage> CloneResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            HttpResponseMessage clone = new(response.StatusCode)
            {
                ReasonPhrase = response.ReasonPhrase,
                Version = response.Version,
            };

            foreach (var header in response.Headers)
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

            if (response.Content is not null)
            {
                byte[] contentBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                ByteArrayContent contentClone = new(contentBytes);
                foreach (var header in response.Content.Headers)
                    contentClone.Headers.TryAddWithoutValidation(header.Key, header.Value);

                clone.Content = contentClone;
            }

            if (response.RequestMessage is not null)
                clone.RequestMessage = await CloneRequestAsync(response.RequestMessage, cancellationToken);

            return clone;
        }

        private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpRequestMessage clone = new(request.Method, request.RequestUri);

            foreach (var header in request.Headers)
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

            if (request.Content is not null)
            {
                byte[] contentBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                ByteArrayContent contentClone = new(contentBytes);
                foreach (var header in request.Content.Headers)
                    contentClone.Headers.TryAddWithoutValidation(header.Key, header.Value);

                clone.Content = contentClone;
            }

            return clone;
        }
    }

    private sealed class HangingHttpRequestSender : IHttpRequestSender
    {
        public List<Uri?> RequestUris { get; } = [];

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The hanging sender should be canceled before completing.");
        }
    }

    private sealed class RouteAwareLogicAppHttpRequestSender : IHttpRequestSender
    {
        public List<Uri?> RequestUris { get; } = [];

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri);

            string uri = request.RequestUri!.ToString();
            if (uri.Contains("/listCallbackUrl?api-version=2022-03-01", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"value\":\"https://logic.test/invoke/manual?sig=abc\"}")
                };
            }

            if (uri.Contains("/runs?api-version=2022-03-01", StringComparison.Ordinal))
            {
                string startTime = DateTimeOffset.UtcNow.AddSeconds(1).ToString("O");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""
                    {
                        "value": [
                            {
                                "name": "run-observed-123",
                                "properties": {
                                    "trigger": {
                                        "name": "manual",
                                        "startTime": "{{startTime}}"
                                    }
                                }
                            }
                        ]
                    }
                    """)
                };
            }

            if (uri.Contains("/invoke/manual?sig=abc", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The hanging invoke request should be canceled before completing.");
            }

            throw new InvalidOperationException($"Unexpected request URI '{uri}'.");
        }
    }

    private sealed class StaticLogicAppRunDetailsStep(LogicAppRunDetails result) : Step<LogicAppRunDetails>
    {
        public override string Name => "Static LogicApp Run Details";

        public override string Description => "Returns a static Logic App run details result for output binding tests.";

        public override bool DoesReturn => true;

        public override Step<LogicAppRunDetails> Clone() => new StaticLogicAppRunDetailsStep(result).WithClonedOptions(this);

        public override Task<LogicAppRunDetails?> Execute(RunContext context)
            => Task.FromResult<LogicAppRunDetails?>(result);

        public override StepInstance<Step<LogicAppRunDetails>, LogicAppRunDetails> GetInstance() => new(this);

        public override void DeclareIO(StepIOContract contract)
        {
        }
    }

    private sealed record TestItem(string id, string partitionKey, string name);
    private sealed record JsonNamedCosmosItem([property: JsonProperty("id")] string Identifier, [property: JsonProperty("partitionKey")] string TenantKey);

    private sealed class TestTableEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public global::Azure.ETag ETag { get; set; }
        public string? Name { get; set; }
    }

    private sealed class StubConfigProvider : IConfigProvider
    {
        public string[] LoadAllLogicAppIdentifier(IConfiguration configuration) => new[] { "logic-app" };
        public LogicAppConfig LoadLogicAppConfig(IConfiguration configuration, string identifier) => new() { WorkflowName = "OrderProcessor", HostingMode = LogicAppHostingMode.Standard, Standard = new LogicAppStandardConfig { BaseUrl = "https://logic.test", Code = "logic-code", AdminCode = "logic-admin" } };
        public string[] LoadAllFunctionAppIdentifier(IConfiguration configuration) => new[] { "func" };
        public FunctionAppConfig LoadFunctionAppConfig(IConfiguration configuration, string identifier) => new() { BaseUrl = "https://functions.test", Code = "function-code", AdminCode = "admin" };
        public string[] LoadAllStorageAccountIdentifier(IConfiguration configuration) => new[] { "storage" };
        public StorageAccountConfig LoadStorageAccountConfig(IConfiguration configuration, string identifier) => new() { ConnectionString = "UseDevelopmentStorage=true", BlobContainerName = "blob", TableName = "table" };
        public string[] LoadAllCosmosDbIdentifier(IConfiguration configuration) => new[] { "cosmos" };
        public CosmosDbConfig LoadCosmosDbConfig(IConfiguration configuration, string identifier) => new() { ConnectionString = "AccountEndpoint=https://cosmos.test/", DatabaseName = "db", ContainerName = "items" };
        public string[] LoadAllServiceBusIdentifier(IConfiguration configuration) => new[] { "bus" };
        public ServiceBusConfig LoadServiceBusConfig(IConfiguration configuration, string identifier) => new() { ConnectionString = "Endpoint=sb://bus/", QueueName = "queue", TopicName = null, SubscriptionName = null, RequiresSession = false };
        public string[] LoadAllSqlDatabaseIdentifier(IConfiguration configuration) => new[] { "sql" };
        public SqlDatabaseConfig LoadSqlDatabaseConfig(IConfiguration configuration, string identifier) => new() { ConnectionString = "Server=(localdb)\\MSSQLLocalDB;", DatabaseName = "main" };
    }
}
