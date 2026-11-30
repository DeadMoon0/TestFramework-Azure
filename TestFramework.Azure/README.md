# TestFramework.Azure

## Introduction

TestFramework.Azure is an extension package for TestFramework.Core.

If you are new: TestFramework.Core runs your timeline, and this package adds Azure-specific triggers, events, and artifact helpers.
You usually install and learn TestFramework.Core first, then add TestFramework.Azure when your tests need Azure resources.

TestFramework.Azure adds fluent building blocks for:
- Azure Function App calls (remote and managed; in-process with `TestFramework.Azure.Functions`)
- Azure Logic App calls (Standard and Consumption, stateful and stateless)
- Service Bus send/receive flows
- Azure artifacts (SQL, Cosmos DB, Table Storage, Blob Storage)
- `IsLive` checks that a configured resource answers before the run relies on it

The Azure SDK clients are created inside the package: the factory that builds them and its adapters are internal,
so a consumer cannot substitute or stub them. To run a timeline without real Azure, point it at emulators through
`TestFramework.Container.Azure` instead.

## Install

```bash
dotnet add package TestFramework.Azure
```

## Start Here

If you are new to the Azure package, learn it in this order:

1. Pick stable identifier names such as `Default`, `MainDb`, or `MainSBQueue` and keep those names consistent between timeline code and config.
2. Register the smallest config shape that matches the resource you need.
3. Start with one canonical flow per resource family before mixing features.

Recommended first flows:

- Function App: `AzureExt.Trigger.FunctionApp.Http("Default") ... .Call()`
- Service Bus: send with `AzureExt.Trigger.ServiceBus.Send(...)`, then wait with `AzureExt.Event.ServiceBus.MessageReceived(...)`
- Logic App: use `CallAndCapture()` for stateless workflows, `Call()` plus `RunCompleted(...)` for stateful workflows
- Data systems: start with one artifact or one finder against a single named identifier before composing larger end-to-end scenarios

Once those three ideas are clear, the broader support matrix below becomes much easier to navigate.

## Minimal Setup

```csharp
using TestFramework.Azure.Extensions;
using TestFramework.Config;

ConfigInstance config = ConfigInstance.FromJsonFile("local.testsettings.json")
    .LoadAzureConfig()
    .Build();
```

## How Azure Config Fits The Core Config Model

`ConfigInstance` is still the normal setup entry point for Azure timelines.

Use it to:

- load JSON or create an empty base
- call `LoadAzureConfig()` or related helpers
- register extra services
- build the `IServiceProvider` that you pass into `SetupRun(...)`

That means the usual shape stays:

1. build the run provider with `ConfigInstance`
2. let `LoadAzureConfig()` register the shapes that describe each section
3. ask the run for a record when a step needs one: `context.Configured<CosmosDbConfig>("MainDb")`

`Configured<T>` is the only way to read a configured resource, and it deliberately does not tell you where the
answer came from. An entry someone wrote in a file and an address a container published while starting arrive
the same way, so a timeline that runs against a deployed Cosmos and one that runs against the emulator are the
same timeline.

### If you are coming from `ConfigStore<T>`

Earlier versions registered a typed `ConfigStore<T>` per record and had you resolve it from the service
provider. That type is gone. It could only ever hold what someone had written down, so a step reading it got a
placeholder for anything a container had to start before its address existed.

```csharp
// before
var config = provider.GetRequiredService<ConfigStore<CosmosDbConfig>>().GetConfig("MainDb");

// now
var config = context.Configured<CosmosDbConfig>("MainDb");
```

`AddAzure(...)` takes no `IConfiguration` either, for the same reason: the run holds the
configuration its shapes read.

## Output Binding Mental Model

When Azure-oriented APIs expose callback URLs, response payloads, workflow run identifiers, or similar values, treat them as explicit result extraction from a step.

- they are not a second hidden execution model
- they are not a replacement for normal `TimelineRun` assertions
- they are the Azure-shaped way to surface a step result that the scenario can then register, assert, or pass forward explicitly

If a scenario starts to feel too Azure-magic-heavy, pull the extracted value into a named variable or artifact and keep the rest of the assertions generic.

## Configuration Records

The Azure package reads named records from configuration sections through `LoadAzureConfig()` or `AddAzure(...)`.
Each DSL identifier such as `"MainDb"` or `"Default"` maps to one child object inside the matching section.

Supported record types:

| Section | Record type | Required fields | Optional fields | Used by |
|---------|-------------|-----------------|-----------------|---------|
| `FunctionApp:{identifier}` | `FunctionAppConfig` | `BaseUrl` | `Code` (absent or `""` sends no key, for an anonymous or locally hosted app), `AdminCode`, `RoutePrefix` | Remote Function App HTTP triggers and Function App liveness checks |
| `LogicApp:{identifier}` | `LogicAppConfig` | no single global required field | `HostingMode`, `WorkflowName`, nested `Standard` and `Consumption` settings | Logic App request triggers, timer triggers, run events, and Logic App liveness checks |
| `CosmosDb:{identifier}` | `CosmosDbConfig` | `ConnectionString`, `DatabaseName`, `ContainerName` | None | Cosmos artifacts, query finders, and Cosmos liveness checks |
| `ServiceBus:{identifier}` | `ServiceBusConfig` | `ConnectionString` plus either `QueueName` or `TopicName` | `SubscriptionName`, `RequiresSession` | Service Bus send triggers and message-received events |
| `StorageAccount:{identifier}` | `StorageAccountConfig` | `ConnectionString` | `BlobContainerName`, `TableName` | Blob artifacts, table artifacts, and storage liveness checks |
| `SqlDatabase:{identifier}` | `SqlDatabaseConfig` | `ConnectionString`, `DatabaseName` | — | SQL row artifacts, SQL query finders, and SQL liveness checks |

> **Breaking change:** `FunctionAppConfig.BaseUrl` is now strictly the site root and the `api/` prefix
> comes from the new `RoutePrefix` property. If your `BaseUrl` currently ends in `/api/`, drop that
> segment - otherwise every HTTP call resolves to `/api/api/...`. A custom `[HttpTrigger(Route = ...)]`
> now keeps the host prefix instead of losing it.

Configuration expectations:

- `FunctionAppConfig.BaseUrl` is the site root. Do not include the `api/` route prefix in it - host endpoints such as `admin/host/status` are resolved against this value directly.
- `FunctionAppConfig.RoutePrefix` defaults to `api` and mirrors `extensions.http.routePrefix` in `host.json`. It is applied exactly once, to every HTTP route the builders produce. Set it to `""` for a host configured with an empty route prefix.
- `FunctionAppConfig.Code` is the normal trigger key; `AdminCode` is the host master key, required by the `admin/...` endpoints the managed trigger and host-status checks use.
- `LogicAppConfig.HostingMode` defaults to `Standard`.
- `LogicAppConfig.Standard` contains the Standard-only values: `BaseUrl`, `Code`, and `AdminCode`.
- `LogicAppConfig.Consumption` contains the Consumption-only values: `InvokeUrl` and `WorkflowResourceId`.
- For Consumption request-trigger calls, `Consumption.InvokeUrl` is enough. Think of that as invoke-only Consumption.
- For Consumption run polling, timer triggers, recurrence triggers, and management-backed liveness checks, set `Consumption.WorkflowResourceId` and register `ILogicAppConsumptionManagementRequestAuthorizer` in DI. Think of that as managed Consumption.
- The framework still does not discover Consumption URLs, resource IDs, or tokens from Azure on the user's behalf.
- `CosmosDbConfig` is container-specific. One identifier points to one database/container pair.
- `ServiceBusConfig` should define either queue mode or topic mode. Queue mode uses `QueueName`. Topic mode uses `TopicName`, and fixed-subscription receives also require `SubscriptionName`.
- `StorageAccountConfig` only requires container names for the features you use. Blob and table liveness checks rely on `BlobContainerName` and `TableName` respectively.
- The keys `TableContainerName` (storage account) and `RequiredSession` (Service Bus) are now `TableName` and `RequiresSession`. An entry that still uses an old key is refused when it is loaded, with a message naming the new one.
- A storage account entry has no queue name: storage queues have no steps, events or artifacts, so `QueueName` (and the older `QueueContainerName`) is refused rather than silently ignored.
- A `DbContext` is registered through the SQL registry and nowhere else. There is no `AddDbContext` beside it
  and no `ContextType` in configuration: the options handed to your callback already point at the database this
  run is using, whether you wrote its address down or a container published one while starting.

  ```csharp
  services.AddSqlArtifactContexts(reg => reg
      .AddForIdentifier<AppDbContext>("MainSql", options => new AppDbContext(options)));
  ```

## Logic App Support Matrix

Treat Logic App support as three capability levels instead of one large feature bucket:

| Mode | Required config | Works without ARM access | Supported features |
|------|-----------------|--------------------------|--------------------|
| Standard | `Standard.BaseUrl`, optional `Standard.Code` / `Standard.AdminCode` | yes | invoke, run polling, timer/recurrence triggers, authenticated liveness |
| Consumption invoke-only | `Consumption.InvokeUrl` | yes | manual request-trigger `Call()` and `CallAndCapture()`, basic reachability |
| Consumption managed | `Consumption.InvokeUrl`, `Consumption.WorkflowResourceId`, `ILogicAppConsumptionManagementRequestAuthorizer` | no | everything from invoke-only plus `RunCompleted(...)`, `RunReachedStatus(...)`, timer/recurrence triggers, management-backed liveness |

Example JSON:

```json
{
    "FunctionApp": {
        "Default": {
            "BaseUrl": "https://my-functions.azurewebsites.net/",
            "Code": "function-key",
            "AdminCode": "admin-key"
        }
    },
    "LogicApp": {
        "StandardOrders": {
            "WorkflowName": "OrderProcessor",
            "Standard": {
                "BaseUrl": "https://my-logic.azurewebsites.net/",
                "Code": "workflow-key",
                "AdminCode": "host-admin-key"
            }
        },
        "ConsumptionOrders": {
            "HostingMode": "Consumption",
            "WorkflowName": "OrderProcessor",
            "Consumption": {
                "InvokeUrl": "https://prod-04.germanywestcentral.logic.azure.com/workflows/.../triggers/manual/paths/invoke?api-version=...&sp=...&sv=1.0&sig=...",
                "WorkflowResourceId": "/subscriptions/.../resourceGroups/.../providers/Microsoft.Logic/workflows/OrderProcessor"
            }
        }
    },
    "CosmosDb": {
        "MainDb": {
            "ConnectionString": "AccountEndpoint=...;AccountKey=...;",
            "DatabaseName": "AppDb",
            "ContainerName": "Orders"
        }
    },
    "ServiceBus": {
        "MainSBQueue": {
            "ConnectionString": "Endpoint=sb://...",
            "QueueName": "orders",
            "RequiresSession": false
        },
        "MainSBTopic": {
            "ConnectionString": "Endpoint=sb://...",
            "TopicName": "events",
            "SubscriptionName": "integration-tests",
            "RequiresSession": false
        }
    },
    "StorageAccount": {
        "MainStorage": {
            "ConnectionString": "DefaultEndpointsProtocol=https;...",
            "BlobContainerName": "exports",
            "TableName": "OrderAudit"
        }
    },
    "SqlDatabase": {
        "MainSql": {
            "ConnectionString": "Server=...;Database=AppDb;...",
            "DatabaseName": "AppDb"
        }
    }
}
```

## Sample: Function App HTTP Call

```csharp
using System.Net.Http;
using TestFramework.Azure;
using TestFramework.Core.Timelines;

Timeline timeline = Timeline.Create()
    .Trigger(AzureExt.Trigger.FunctionApp.Http("Default").SelectFunction("Run", HttpMethod.Post).Call())
    .Build();

// The provider owns the cached Azure SDK clients - a Service Bus connection, a Cosmos pool - so dispose it.
await using ServiceProvider services = config.BuildServiceProvider();
await timeline.SetupRun(services).RunAsync();
```

`SelectFunction(name, method)` calls `{RoutePrefix}/{name}` and needs nothing from the function's code. To read the
route and verb off the function method's `[Function]` and `[HttpTrigger]` attributes instead, add
`TestFramework.Azure.Functions` and use `SelectEndpointWithMethod<T>(...)` (see below).

## Function App Execution Modes

`AzureExt.Trigger.FunctionApp` exposes these execution styles:

| Mode | Package | Use when | Runtime dependency |
|------|---------|----------|--------------------|
| `Http(...)` | `TestFramework.Azure` | you want to call a deployed or container-hosted Function App over HTTP | reachable HTTP host plus `FunctionAppConfig` |
| `ManagedFunction(identifier, name)` | `TestFramework.Azure` | you want the host to run a non-HTTP function (timer, queue) through its admin endpoint | reachable host plus its master key as `AdminCode` |
| `Managed<T>(identifier, method)` | `TestFramework.Azure.Functions` | the same, with the function name read off the method's `[Function]` attribute | as above, plus the function type in the test process |
| `InProcessHttp<T>(...)` | `TestFramework.Azure.Functions` | you want to execute the function handler directly in-process | the function type registered in the run's services |

Choose `Http(...)` for end-to-end behavior, `ManagedFunction(...)` or `Managed<T>(...)` for a function that has no
HTTP trigger, and `InProcessHttp<T>(...)` when the test should stay entirely local to the current process.

The last two need ASP.NET Core and the Azure Functions Worker, so they live in their own package and this one brings
neither:

```bash
dotnet add package TestFramework.Azure.Functions
```

```csharp
using TestFramework.Azure;
using TestFramework.Azure.Functions;

AzureExt.Trigger.FunctionApp.InProcessHttp<HttpTests>((function, call) => function.Run(call.HttpRequest)).Call();
```

The call reads the same as before the split; only the package and the `using` are new. Its README covers the
`InProcessHttp(...)` overloads and `SelectEndpointWithMethod<T>(...)`.

For remote calls, start with `Http(...)`, then choose `SelectFunction(name, method)` when you want the normal
`api/{functionName}` route without spelling out the prefix yourself, or `SelectEndpoint(path, method)` when the test
should supply the path and HTTP verb explicitly.

Example with explicit path, body, and headers:

```csharp
Timeline timeline = Timeline.Create()
    .Trigger(
        AzureExt.Trigger.FunctionApp.Http("Default")
            .SelectEndpoint("orders/42", HttpMethod.Post)
            .WithHeader("x-correlation-id", "order-42")
            .WithHeaders(new Dictionary<string, string> { ["x-tenant"] = "lab" })
            .WithBody("{\"id\":42}")
            .Call())
    .Build();
```

Example with the default Function App route prefix:

```csharp
Timeline timeline = Timeline.Create()
    .Trigger(
        AzureExt.Trigger.FunctionApp.Http("Default")
            .SelectFunction("HttpEchoTest", HttpMethod.Post)
            .WithBody("payload")
            .Call())
    .Build();
```

## Sample: Stateless Logic App Call And Capture

Use `CallAndCapture()` when the target workflow is stateless and completes inline with the callback response instead of exposing durable run history.

```csharp
using TestFramework.Azure;
using TestFramework.Core.Timelines;
using TestFramework.Core.Variables;

Timeline timeline = Timeline.Create()
    .Trigger(
        AzureExt.Trigger.LogicApp.Http("logic")
            .Workflow("StatelessOrders")
            .Manual()
            .WithBody("{\"id\":42}")
            .CallAndCapture())
    .Label("logic-call")
    .Build();

// The provider owns the cached Azure SDK clients - a Service Bus connection, a Cosmos pool - so dispose it.
await using ServiceProvider services = config.BuildServiceProvider();
await timeline.SetupRun(services).RunAsync(run =>
{
    LogicAppExecutionResult result = Assert.IsType<LogicAppExecutionResult>(run.Step("logic-call").LastResult.Result);
    Assert.Equal(LogicAppRunStatus.Succeeded, result.RunStatus);
    Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
});
```

Use `RunCompleted(...)` and `RunReachedStatus(...)` only for stateful workflows. When Docker-hosted Logic App definitions are known to be stateless, the framework now fails fast with a message that points you to `CallAndCapture()`.

## Sample: Consumption Logic App Run Tracking

Consumption workflows now use a smaller config surface: provide the invoke URL for request triggers and add the workflow resource ID only when the test host should perform durable management operations.

```csharp
using TestFramework.Azure.LogicApp;

Timeline timeline = Timeline.Create()
    .Trigger(
        AzureExt.Trigger.LogicApp.Http("ConsumptionOrders")
            .Workflow("OrderProcessor")
            .Manual()
            .WithBody("{\"id\":42}")
            .Call())
    .Label("logic-call")
    .GetRunContext("logicRun")
    .WaitForEvent(
        AzureExt.Event.LogicApp.RunCompleted(
            "ConsumptionOrders",
            Var.Ref<LogicAppRunContext>("logicRun")))
    .Build();
```

This run-tracking flow is managed Consumption. It needs `Consumption.InvokeUrl` plus `Consumption.WorkflowResourceId`, and the host must register `ILogicAppConsumptionManagementRequestAuthorizer` so the framework can authenticate ARM management requests for `RunCompleted(...)` and timer/recurrence trigger operations.

Use `CallAndCapture()` when the Consumption workflow is effectively stateless and returns the meaningful result directly in the callback response. That is the invoke-only path and does not require ARM access.

## Service Bus Support Matrix

`ServiceBusConfig` supports three receive modes:

| Mode | Required fields | Notes |
|------|-----------------|-------|
| Queue | `ConnectionString`, `QueueName` | `SubscriptionName` must be omitted. Works with session and non-session queues. Non-matching messages are abandoned so their lock is released. |
| Topic + subscription | `ConnectionString`, `TopicName`, `SubscriptionName` | Use when the test should receive from a fixed subscription. Non-matching messages are abandoned so their lock is released. |
| Topic + temp subscription | `ConnectionString`, `TopicName` | Chain `.WithTempSubscription()` onto `AzureExt.Event.ServiceBus.MessageReceived(...)` to create and clean up a filtered temp subscription automatically. Filtering happens server-side, so nothing is abandoned. |

Message settlement:

- A matching message is **completed by default**. Chain `.CompleteMessage(false)` to leave it on the entity.
- Narrow the wait with `.WithMessageId(...)`, `.WithCorrelationId(...)` and `.Where(...)`; each returns a new event.
- A filter that needs state the run holds takes it as a variable: `.Where(Var.Ref<SeenIds>("seen"), (seen, message) => seen!.FirstSighting(message))`. The state is read once when the wait starts and is a required input, so a run that never sets it is refused while it is planned.
- Leaving a matched message uncompleted returns it to the entity, where it can satisfy a *later* run's wait - a cross-run false pass. Only opt out when another consumer owns the message.
- In the shared modes, a non-matching message is abandoned rather than ignored. Ignoring it would hold its lock for the SDK's renewal window and starve concurrent runs; abandoning increases the message's `DeliveryCount`, which is the accepted tradeoff. The first abandon of a run is logged as a warning.

## Sample: Service Bus Queue Send + Wait

```csharp
using Azure.Messaging.ServiceBus;
using TestFramework.Azure;
using TestFramework.Core.Timelines;

Timeline timeline = Timeline.Create()
    .Trigger(AzureExt.Trigger.ServiceBus.Send("MainSBQueue", new ServiceBusMessage("Test message") { CorrelationId = "order-42" }))
    .WaitForEvent(AzureExt.Event.ServiceBus.MessageReceived("MainSBQueue").WithCorrelationId("order-42").CompleteMessage(true))
        .WithTimeout(TimeSpan.FromSeconds(10))
    .Build();
```

## Sample: Service Bus Topic Send + Temp Subscription Wait

```csharp
Timeline timeline = Timeline.Create()
    .WaitForEvent(AzureExt.Event.ServiceBus.MessageReceived("MainSBTopic").WithCorrelationId("topic-1234").CompleteMessage(true).WithTempSubscription())
        .WithTimeout(TimeSpan.FromSeconds(10))
    .Trigger(AzureExt.Trigger.ServiceBus.Send("MainSBTopic", new ServiceBusMessage("Test message") { CorrelationId = "topic-1234" }))
    .Build();
```

## Cosmos Client Options Note

Use `ConfigureCosmosClientOptions(...)` when you need to customize the underlying Cosmos SDK client.

For `AzureExt.Trigger.IsLive.CosmosDb(...)`, timeout control comes from the normal timeline step timeout, for example via `.WithTimeout(...)` on the builder. The overload taking an `AlivenessLevel` lets you choose whether the check should stop at endpoint reachability, account authentication, or require the configured container to exist; without it the container must exist (`AlivenessLevel.Resource`).

```csharp
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using TestFramework.Azure;
using TestFramework.Azure.Extensions;
using TestFramework.Config;
using TestFramework.Core.Timelines;

ConfigInstance config = ConfigInstance.FromJsonFile("local.testsettings.json")
    .AddService(services =>
    {
        services.AddAzure()
            .ConfigureCosmosClientOptions(_ => new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
            });
    })
    .Build();

Timeline timeline = Timeline.Create()
    .Trigger(AzureExt.Trigger.IsLive.CosmosDb("MainDb", AlivenessLevel.Authenticated))
        .WithTimeout(TimeSpan.FromSeconds(5))
    .Build();
```

## Sample: Find Data Artifact

```csharp
using Microsoft.Azure.Cosmos;
using TestFramework.Azure;

Timeline timeline = Timeline.Create()
    .FindArtifacts(
        "cosmosItemQuery",
        AzureExt.ArtifactFinder.DB.CosmosDbQuery<MyCosmosItem>(
            "MainDb",
            new QueryDefinition("SELECT * FROM c WHERE c.number = 1")))
    .Build();
```

## Defaults

A step's timeout is the budget for anything it waits on. Inside it, these fixed values apply:

| What | Value |
|---|---|
| Pause between two reads of a Logic App's run history | 1 s |
| Pause between two looks for a blob, entity, item or row an `Appeared` event waits for | 0.5 s |
| Pause between two looks at a Cosmos database or container that schema setup created | 1 s |
| Total wait for that database or container to become readable | 30 s |
| One Cosmos schema request | 20 s |
| Opening a connection to any Azure HTTP endpoint | 15 s |
| Reuse of a pooled HTTP connection, so a DNS change is noticed | 2 min |

## Target Frameworks

- .NET 8 (`net8.0`), with EF Core 8
- .NET 10 (`net10.0`), with EF Core 10

EF Core follows the framework, so a `DbContext` you register is built against the EF Core major your test
project's runtime ships.
