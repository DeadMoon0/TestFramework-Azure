# TestFramework.Azure — arc42 Architecture Documentation

> **Version:** 1.1
> **Date:** April 2026
> **Audience:** Developers writing Azure integration tests with the TestFramework

---

## Table of Contents

1. [Introduction and Goals](#1-introduction-and-goals)
2. [Constraints](#2-constraints)
3. [System Scope and Context](#3-system-scope-and-context)
4. [Solution Strategy](#4-solution-strategy)
5. [Building Block View](#5-building-block-view)
6. [Runtime View](#6-runtime-view)
7. [Deployment View](#7-deployment-view)
8. [Cross-Cutting Concepts](#8-cross-cutting-concepts)
9. [Architecture Decisions](#9-architecture-decisions)
10. [Quality Requirements](#10-quality-requirements)
11. [Risks and Technical Debt](#11-risks-and-technical-debt)
12. [Glossary](#12-glossary)
13. [Quickstart](#13-quickstart)

---

## 1. Introduction and Goals

### 1.1 Purpose

**TestFramework.Azure** is the Azure extension package for TestFramework.Core. It provides ready-to-use implementations for:

- **Triggers** — Azure Functions (HTTP, Managed), sending Service Bus messages; in-process execution and attribute-driven endpoint selection come with the companion package **TestFramework.Azure.Functions**
- **Artifacts** — Blob Storage, Table Storage, Cosmos DB, SQL Server (EF Core) — automatic setup, versioning, and teardown
- **Events** — Receiving Service Bus messages (with temporary subscriptions)
- **Configuration** — Central management of connection strings and service settings via typed identifiers

**Core goal:** A team member can write a complete Azure integration test — from configuration to assertion — using only this documentation.

### 1.2 Quality Goals

| Priority | Goal | Description |
|----------|------|-------------|
| 1 | **Full Azure coverage** | Blob, Table, Cosmos, SQL, ServiceBus, FunctionApp as first-class citizens |
| 2 | **Fluent API** | `AzureExt.Trigger.FunctionApp.Http(…)` — readable, type-safe, IDE-friendly |
| 3 | **Automatic lifecycle** | Artifacts are automatically torn down after the test |
| 4 | **Identifier-based config** | Multiple instances of the same service type can be configured in parallel |
| 5 | **Isolation** | Service Bus tests use temporary subscriptions with server-side filtering |

### 1.3 Stakeholders

| Role | Expectation |
|------|-------------|
| Test developer | Simple API for Azure step definition and assertion |
| DevOps / Infra | Clear configuration structure (JSON sections, connection strings) |
| Framework developer | Extensible patterns for new Azure services |

---

## 2. Constraints

### 2.1 Technical

| Constraint | Detail |
|------------|--------|
| Runtime | .NET 8.0 and .NET 10.0 |
| Azure Functions | Isolated Worker Model (dotnet-isolated) |
| ORM | Entity Framework Core 8 on net8.0, 10 on net10.0 (SQL Server provider) |
| Configuration | Microsoft.Extensions.Configuration + DependencyInjection v10.0 |
| Azure SDKs | Azure.Storage.Blobs 12.26, Azure.Data.Tables 12.9, Azure.Messaging.ServiceBus 7.20, Microsoft.Azure.Cosmos 3.59 |

### 2.2 Organisational

| Constraint | Detail |
|------------|--------|
| Dependency | Builds on `TestFramework.Core` (engine) and `TestFramework.Config` (configuration) |
| Config source | JSON file (e.g. `local.testsettings.json`) with sections per Azure service |
| Azure resources | Must be pre-provisioned — the framework does not create infrastructure |
| Local Docker bootstrap | Explicitly out of scope here — handled by `TestFramework.Container.Azure` so Timeline and Azure triggers stay clean |

---

## 3. System Scope and Context

### 3.1 Business Context

```mermaid
C4Context
    title TestFramework.Azure — Business Context

    Person(dev, "Test Developer", "Writes Azure integration tests")
    System(azure_tf, "TestFramework.Azure", "Azure extension for the test framework")
    System_Ext(core, "TestFramework.Core", "Timeline, Steps, Variables, Artifacts")
    System_Ext(config, "TestFramework.Config", "ConfigInstance, DI builder")
    System_Ext(xunit, "xUnit", "Test runner")
    System_Ext(blob, "Azure Blob Storage", "Files / blobs")
    System_Ext(table, "Azure Table Storage", "Key-value entities")
    System_Ext(cosmos, "Azure Cosmos DB", "Documents")
    System_Ext(sql, "Azure SQL / SQL Server", "Relational data")
    System_Ext(sb, "Azure Service Bus", "Queues & topics")
    System_Ext(func, "Azure Functions", "Serverless compute")

    Rel(dev, azure_tf, "Defines tests with AzureExt.*")
    Rel(azure_tf, core, "Implements Steps, Artifacts, Events")
    Rel(azure_tf, config, "Loads configs via ConfigInstance")
    Rel(azure_tf, blob, "Upload / Download / Delete")
    Rel(azure_tf, table, "Upsert / Get / Delete entities")
    Rel(azure_tf, cosmos, "Upsert / Read / Delete items")
    Rel(azure_tf, sql, "EF Core CRUD + migrations")
    Rel(azure_tf, sb, "Send / Receive messages")
    Rel(azure_tf, func, "HTTP / Managed trigger")
    Rel(azure_tf, xunit, "ITestOutputHelper for logging")
```

### 3.2 Technical Context — Dependencies

```mermaid
graph TB
    subgraph TestFramework.Azure
        ATF[AzureExt static API]
        CFG[Configuration]
        TRG[Triggers]
        ART[Artifacts]
        EVT[Events]
    end
    subgraph NuGet packages
        ASB[Azure.Messaging.ServiceBus]
        ADT[Azure.Data.Tables]
        ABLOB[Azure.Storage.Blobs]
        MAC[Microsoft.Azure.Cosmos]
        EFC[Microsoft.EntityFrameworkCore]
        EFCS[EFCore.SqlServer]
    end
    subgraph Project references
        CORE[TestFramework.Core]
        CONF[TestFramework.Config]
    end
    ATF --> TRG
    ATF --> ART
    ATF --> EVT
    TRG --> ASB
    EVT --> ASB
    ART --> ADT
    ART --> ABLOB
    ART --> MAC
    ART --> EFC
    ART --> EFCS
    ATF --> CORE
    CFG --> CONF
```

The base package references neither ASP.NET Core nor the Azure Functions Worker, and a convention test holds it to
that. Both are needed only to run a function in-process (`HttpRequest`, `IActionResult`) and to read its `[Function]`
attribute, so those live in **TestFramework.Azure.Functions**, which references TestFramework.Azure, the
`Microsoft.AspNetCore.App` framework and `Microsoft.Azure.Functions.Worker`. It adds no builder of its own: its entry
points are extension methods on `AzureExt.FunctionAppTriggers` and `IFunctionAppHttpConnectionStage`, and it composes
its request through the base's public `FunctionAppHttpPayloadBuilder`, the payload stage the remote call uses too.

---

## 4. Solution Strategy

| Decision | Rationale |
|----------|-----------|
| **Static entry-point `AzureExt`** | Single discoverable API surface — `AzureExt.Trigger.*`, `AzureExt.Artifact.*`, etc. |
| **Identifier pattern** | Each Azure service instance is addressed by an identifier → multiple instances in parallel |
| **Artifact triple (Reference/Data/Describer)** | Reuses the Core CRTP pattern per Azure service |
| **Staged builder for Function App HTTP** | Interface-based stages prevent incomplete configurations |
| **Service Bus temp subscriptions** | Test isolation via per-run subscriptions with server-side correlation filters |
| **SQL: DbContext registry + 3-tier resolution** | Flexible Identifier → DbContext mapping without requiring compile-time binding |

---

## 5. Building Block View

### 5.1 Level 1 — Overview

```mermaid
graph TB
    subgraph TestFramework.Azure
        ATF[AzureExt]
        subgraph Triggers
            FHTTP[HttpRemoteFunctionAppTrigger]
            FMAN[ManagedRemoteFunctionAppTrigger]
            FIP["InProcessHttpFunctionAppTrigger&lt;T&gt; (TestFramework.Azure.Functions)"]
            SBS[ServiceBusSendTrigger]
        end
        subgraph Artifacts
            BLOB[StorageAccountBlobArtifact*]
            TBL["StorageAccountTableEntityArtifact*&lt;T&gt;"]
            COSM["CosmosDbItemArtifact*&lt;T&gt;"]
            SQLR["SqlRowArtifact*&lt;T&gt;"]
        end
        subgraph Events
            SBE[ServiceBusProcessEvent]
        end
        subgraph Finders
            COSMF["CosmosDbItemArtifactQueryFinder&lt;T&gt;"]
            SQLF["SqlDatabaseRowArtifactQueryFinder&lt;T&gt;"]
            TBLF["StorageAccountTableEntityArtifactQueryFinder&lt;T&gt;"]
        end
        subgraph Configuration
            CL[ConfigLoader]
            CS["ConfigShape&lt;T&gt;"]
        end
    end
    ATF --> FHTTP
    ATF --> FMAN
    ATF --> FIP
    ATF --> SBS
    ATF --> SBE
    ATF --> BLOB
    ATF --> TBL
    ATF --> COSM
    ATF --> SQLR
    ATF --> COSMF
    ATF --> SQLF
    ATF --> TBLF
```

### 5.2 AzureExt — Static API Structure

```mermaid
classDiagram
    class AzureExt {
        <<static>>
        +TriggerProxy Trigger
        +ArtifactProxy Artifact
        +ArtifactFinderProxy ArtifactFinder
        +EventProxy Event
    }
    class FunctionAppTriggerProxy {
        +Http(id) IFunctionAppHttpConnectionStage
        +ManagedFunction(id, name) ManagedRemoteFunctionAppTrigger
        +Managed~T~(id, method) extension in TestFramework.Azure.Functions
        +InProcessHttp~T~(action) extension in TestFramework.Azure.Functions
    }
    class ServiceBusTriggerProxy {
        +Send(id, message) ServiceBusSendTrigger
    }
    class DbArtifactProxy {
        +CosmosDbRef~T~(id, docId, pk) CosmosDbItemArtifactReference~T~
        +SqlDatabaseRef~T~(id, keys) SqlDatabaseRowArtifactReference~T~
    }
    class StorageAccountArtifactProxy {
        +BlobRef(id, path) StorageAccountBlobArtifactReference
        +TableRef~T~(id, table, pk, rk) StorageAccountTableEntityArtifactReference~T~
    }
    class ServiceBusEventProxy {
        +MessageReceived(id) ServiceBusProcessEvent
    }
    AzureExt --> FunctionAppTriggerProxy
    AzureExt --> ServiceBusTriggerProxy
    AzureExt --> DbArtifactProxy
    AzureExt --> StorageAccountArtifactProxy
    AzureExt --> ServiceBusEventProxy
```

### 5.3 Artifact Implementations per Azure Service

```mermaid
classDiagram
    class ArtifactReferenceGeneric {<<abstract / Core>>}
    class ArtifactDataGeneric {<<abstract / Core>>}
    class ArtifactDescriberGeneric {<<abstract / Core>>}

    class StorageAccountBlobArtifactReference {
        +StorageAccountIdentifier Identifier
        +VariableReference~string~ Path
        +ResolveToDataAsync() download blob
    }
    class StorageAccountBlobArtifactData {
        +byte[] Data
        +IDictionary Metadata
    }
    class StorageAccountBlobArtifactDescriber {
        +Setup() upload blob
        +Deconstruct() delete blob
    }

    class StorageAccountTableEntityArtifactReference~T~ {
        +StorageAccountIdentifier Identifier
        +VariableReference~string~ TableName, PartitionKey, RowKey
        +ResolveToDataAsync() GetEntity
    }
    class StorageAccountTableEntityArtifactData~T~ { +T Entity }
    class StorageAccountTableEntityArtifactDescriber~T~ {
        +Setup() UpsertEntity
        +Deconstruct() DeleteEntity
    }

    class CosmosDbItemArtifactReference~T~ {
        +CosmosDbIdentifier Identifier
        +string Id, PartitionKey
        +ResolveToDataAsync() ReadItemStream
    }
    class CosmosDbItemArtifactData~T~ { +T Item }
    class CosmosDbItemArtifactDescriber~T~ {
        +Setup() UpsertItemAsync
        +Deconstruct() DeleteItemAsync
    }

    class SqlDatabaseRowArtifactReference~T~ {
        +SqlDatabaseIdentifier Identifier
        +string[] PrimaryKeyValues
        +ResolveToDataAsync() FindAsync via EF Core
    }
    class SqlDatabaseRowArtifactData~T~ { +T Row }
    class SqlDatabaseRowArtifactDescriber~T~ {
        +Setup() Add/Update + SaveChangesAsync
        +Deconstruct() Remove + SaveChangesAsync
    }

    ArtifactReferenceGeneric <|-- StorageAccountBlobArtifactReference
    ArtifactReferenceGeneric <|-- StorageAccountTableEntityArtifactReference~T~
    ArtifactReferenceGeneric <|-- CosmosDbItemArtifactReference~T~
    ArtifactReferenceGeneric <|-- SqlDatabaseRowArtifactReference~T~
    ArtifactDataGeneric <|-- StorageAccountBlobArtifactData
    ArtifactDataGeneric <|-- StorageAccountTableEntityArtifactData~T~
    ArtifactDataGeneric <|-- CosmosDbItemArtifactData~T~
    ArtifactDataGeneric <|-- SqlDatabaseRowArtifactData~T~
    ArtifactDescriberGeneric <|-- StorageAccountBlobArtifactDescriber
    ArtifactDescriberGeneric <|-- StorageAccountTableEntityArtifactDescriber~T~
    ArtifactDescriberGeneric <|-- CosmosDbItemArtifactDescriber~T~
    ArtifactDescriberGeneric <|-- SqlDatabaseRowArtifactDescriber~T~
```

### 5.4 Function App Trigger — Three Modes

```mermaid
classDiagram
    class Step~TResult~ {<<abstract / Core>>}
    class HttpRemoteFunctionAppTrigger {
        +Step~HttpResponseResultContext~
        +Calls deployed function via HTTP (Function Key auth)
    }
    class ManagedRemoteFunctionAppTrigger {
        +Step~ManagedResult~
        +Calls deployed function via admin endpoint (AdminCode auth)
    }
    class InProcessHttpFunctionAppTrigger~TFunction~ {
        +Step~HttpResponseResultContext~
        +Invokes function class directly in test process (TestFramework.Azure.Functions)
    }
    Step~TResult~ <|-- HttpRemoteFunctionAppTrigger
    Step~TResult~ <|-- ManagedRemoteFunctionAppTrigger
    Step~TResult~ <|-- InProcessHttpFunctionAppTrigger~TFunction~
```

### 5.5 Service Bus — Trigger + Event + Temp Subscription

```mermaid
classDiagram
    class ServiceBusSendTrigger {
        +Step~void~
        +Execute() send message to queue or topic
    }
    class ServiceBusProcessEvent {
        +AsyncEvent
        +FilterOptions: MessageId, CorrelationId, Predicate
        +Execute() wait for matching message
        +IHasPreStep → ServiceBusCreateTempSubscriptionStep
        +IHasCleanupStep → ServiceBusDeleteTempSubscriptionStep
    }
    class ServiceBusCreateTempSubscriptionStep {
        +Step~void~
        +Execute() CreateSubscription with CorrelationFilter rule
    }
    class ServiceBusDeleteTempSubscriptionStep {
        +Step~void~
        +Execute() DeleteSubscription
    }
    ServiceBusProcessEvent --> ServiceBusCreateTempSubscriptionStep : pre-step
    ServiceBusProcessEvent --> ServiceBusDeleteTempSubscriptionStep : cleanup step
```

### 5.6 Configuration System

```mermaid
classDiagram
    class IConfigProvider {
        <<interface>>
        +Load~T~(IConfiguration, identifier) T
    }
    class DefaultConfigProvider {
        +Load~FunctionAppConfig~(config, id) reads "FunctionApp:id"
        +Load~StorageAccountConfig~(config, id) reads "StorageAccount:id"
        +Load~CosmosDbConfig~(config, id) reads "CosmosDb:id"
        +Load~ServiceBusConfig~(config, id) reads "ServiceBus:id"
        +Load~SqlDatabaseConfig~(config, id) reads "SqlDatabase:id"
    }
    class FunctionAppConfig { +string BaseUrl, Code, AdminCode }
    class StorageAccountConfig { +string ConnectionString, BlobContainerName, TableName }
    class CosmosDbConfig { +string ConnectionString, DatabaseName, ContainerName }
    class ServiceBusConfig { +string ConnectionString, QueueName, TopicName, SubscriptionName, RequiresSession }
    class SqlDatabaseConfig { +string ConnectionString, DatabaseName }
    IConfigProvider <|.. DefaultConfigProvider
```

### 5.7 SQL Server — DbContext Resolution

```mermaid
graph TD
    REQ["SqlDatabaseRowArtifactDescriber needs DbContext"] --> RES[SqlDbContextResolver]
    RES --> COORD["SqlDatabaseResources.Resolve(run, identifier)"]
    COORD --> OPTS["DbContextOptions pointed at the run's database"]
    OPTS --> T1{"1. Registration for this identifier?"}
    T1 -->|Yes| CTX1["caller's create(options)"]
    T1 -->|No| T3{"2. Default registration?"}
    T3 -->|Yes| CTX3["caller's create(options)"]
    T3 -->|No| ERR[FrameworkConfigurationException naming what is registered]
    CTX1 --> MIG[SqlMigrationTracker]
    CTX3 --> MIG
    MIG -->|First use for this DB| MIGRATE["MigrateAsync() or EnsureCreatedAsync()"]
    MIG -->|Already migrated| READY[Context ready for CRUD]
    MIGRATE --> READY
```

---

## 6. Runtime View

### 6.1 Scenario: Blob Upload → Function Trigger → Cosmos Assert

```mermaid
sequenceDiagram
    participant Test as Test method
    participant TL as Timeline
    participant BS as BlobDescriber
    participant BLOB as Azure Blob Storage
    participant FT as HttpRemoteFunctionAppTrigger
    participant FUNC as Azure Function App
    participant CD as CosmosDbDescriber
    participant COSMOS as Azure Cosmos DB
    participant TR as TimelineRun

    Test->>TL: .SetupArtifact("input-blob")
    Test->>TL: .Trigger(AzureExt.Trigger.FunctionApp.Http("myApp")...)
    Test->>TL: .RegisterArtifact("output-doc", cosmosRef)
    Test->>TL: .CaptureArtifactVersion("output-doc")
    Test->>TL: .Build() + .SetupRun() + .RunAsync(run => ...)

    Note over TL: Main stage begins
    TL->>BS: Setup("input-blob")
    BS->>BLOB: UploadAsync(data, metadata)

    TL->>FT: Execute()
    FT->>FUNC: HTTP POST /api/process
    FUNC->>BLOB: Download blob
    FUNC->>COSMOS: Upsert result doc
    FUNC-->>FT: 200 OK

    TL->>CD: Resolve("output-doc")
    CD->>COSMOS: ReadItemStream(id, pk)

    Note over TL: Cleanup stage
    TL->>BS: Deconstruct("input-blob")
    BS->>BLOB: DeleteAsync()

    TL-->>TR: TimelineRun (frozen), handed to the callback
    Test->>TR: run.Artifact~CosmosData~("output-doc").Should()... inside the callback
```

### 6.2 Scenario: Service Bus Send + Receive with Temp Subscription

```mermaid
sequenceDiagram
    participant TL as Timeline
    participant PRE as CreateTempSubscription
    participant SBT as ServiceBusSendTrigger
    participant SBE as ServiceBusProcessEvent
    participant CLN as DeleteTempSubscription
    participant SB as Azure Service Bus

    Note over TL: Pre-setup stage
    TL->>PRE: Execute()
    PRE->>SB: CreateSubscription("temp-xyz", CorrelationFilter)

    Note over TL: Main stage
    TL->>SBE: Execute() — waiting for message
    TL->>SBT: Execute()
    SBT->>SB: SendMessageAsync(message)
    SB-->>SBE: Message received (matching filter)
    SBE-->>TL: ServiceBusReceivedMessage

    Note over TL: Cleanup stage
    TL->>CLN: Execute()
    CLN->>SB: DeleteSubscription("temp-xyz")
```

### 6.3 Scenario: InProcess Function App Test

Needs the **TestFramework.Azure.Functions** package and `using TestFramework.Azure.Functions;`.

```mermaid
sequenceDiagram
    participant Test as Test method
    participant TL as Timeline
    participant IPT as InProcessHttpFunctionAppTrigger
    participant PROXY as FunctionAppHttpInProcessCallProxy
    participant FUNC as MyFunction.Run()

    TL->>IPT: Execute(context)
    IPT->>PROXY: new(serviceProvider, variableStore, httpRequest)
    IPT->>FUNC: action(proxy) → MyFunction.Run(proxy.Request)
    FUNC->>FUNC: business logic
    FUNC-->>IPT: IActionResult (OkObjectResult, ContentResult, JsonResult, …)
    IPT->>IPT: convert the IActionResult to an HTTP response
    IPT-->>TL: HttpResponseResultContext

    Note over Test: Full breakpoint debugging available
```

### 6.4 Scenario: Loading Configuration

```mermaid
sequenceDiagram
    participant Test as Test method
    participant CI as ConfigInstance
    participant CL as ConfigLoader
    participant DCP as DefaultConfigProvider
    participant JSON as local.testsettings.json

    Test->>CI: ConfigInstance.FromJsonFile("local.testsettings.json")
    Test->>CI: .LoadAzureConfig()
    CI->>CL: Load(configuration, DefaultConfigProvider)
    CL->>DCP: Load~FunctionAppConfig~(config, "MainFunc")
    DCP->>JSON: config["FunctionApp:MainFunc:BaseUrl"]
    DCP-->>CL: FunctionAppConfig { BaseUrl, Code }
    Note over CL: Repeat for all sections / identifiers
    Test->>CI: .BuildServiceProvider()
```

---

## 7. Deployment View

```mermaid
graph TB
    subgraph "Developer machine / CI agent"
        subgraph "Test process (dotnet test)"
            TESTS[MyTests.dll]
            AZ[TestFramework.Azure.dll]
            CORE[TestFramework.Core.dll]
            CFG[TestFramework.Config.dll]
            SETTINGS["local.testsettings.json"]
        end
    end
    subgraph "Azure Cloud"
        FUNC_APP[Azure Function App]
        STORAGE[Azure Storage Account]
        COSMOS_DB[Azure Cosmos DB]
        SQL_DB[Azure SQL Database]
        SB[Azure Service Bus]
    end
    TESTS --> AZ
    AZ --> CORE
    AZ --> CFG
    CFG --> SETTINGS
    AZ -->|HTTP/HTTPS| FUNC_APP
    AZ -->|Azure SDK| STORAGE
    AZ -->|Azure SDK| COSMOS_DB
    AZ -->|EF Core| SQL_DB
    AZ -->|AMQP| SB
    FUNC_APP -.->|may use| STORAGE
    FUNC_APP -.->|may use| COSMOS_DB
    FUNC_APP -.->|may use| SQL_DB
    FUNC_APP -.->|may use| SB
```

---

## 8. Cross-Cutting Concepts

### 8.1 Identifier Pattern

Every Azure service is addressed by a **strongly typed identifier** with implicit string conversion:

```csharp
public record StorageAccountIdentifier(string Identifier)
{
    public static implicit operator string(StorageAccountIdentifier id) => id.Identifier;
    public static implicit operator StorageAccountIdentifier(string id) => new(id);
}
```

**JSON configuration (`local.testsettings.json`):**

```json
{
  "StorageAccount": {
    "MainStorage": {
      "ConnectionString": "UseDevelopmentStorage=true",
      "BlobContainerName": "test-blobs",
      "TableName": "test-tables"
    }
  },
  "FunctionApp": {
    "MainFunc": {
      "BaseUrl": "https://my-func.azurewebsites.net",
      "Code": "function-key",
      "AdminCode": "admin-master-key"
    }
  },
  "CosmosDb": {
    "MainDb": {
      "ConnectionString": "AccountEndpoint=...;AccountKey=...",
      "DatabaseName": "TestDb",
            "ContainerName": "Items"
    }
  },
  "ServiceBus": {
        "MainSBQueue": {
            "ConnectionString": "Endpoint=sb://...;SharedAccessKey=...",
            "QueueName": "test-queue"
        },
    "MainSBTopic": {
      "ConnectionString": "Endpoint=sb://...;SharedAccessKey=...",
      "TopicName":  "test-topic",
      "SubscriptionName": "test-sub"
    }
  },
  "SqlDatabase": {
    "MainSql": {
      "ConnectionString": "Server=...;Database=...;",
      "DatabaseName": "TestDb"
    }
  }
}
```

### 8.2 Artifact Lifecycle per Azure Service

| Service | Setup (Describer) | Resolve (Reference) | Deconstruct (Describer) |
|---------|-------------------|---------------------|------------------------|
| **Blob Storage** | `BlobClient.UploadAsync` | `DownloadContentAsync` | `DeleteAsync` |
| **Table Storage** | `TableClient.UpsertEntityAsync` | `GetEntityAsync(pk, rk)` | `DeleteEntityAsync` |
| **Cosmos DB** | `Container.UpsertItemAsync` | `ReadItemStreamAsync(id, pk)` | `DeleteItemAsync(id, pk)` |
| **SQL Server** | `DbContext.Add/Update` + `SaveChangesAsync` | `FindAsync(keys)` | `Remove` + `SaveChangesAsync` |

### 8.3 Function App — Three Trigger Modes Compared

| Aspect | Remote HTTP | Managed | InProcess |
|--------|-------------|---------|-----------|
| **Target** | Deployed function via HTTP | Deployed function via admin API | Function class in test process |
| **Auth** | Function Key (`Code`) | Admin Master Key (`AdminCode`) | None (direct call) |
| **Return** | `HttpResponseResultContext` | `ManagedResult` | `HttpResponseResultContext` |
| **Ping check** | Optional | Optional | Not needed |
| **Debugging** | Not possible | Not possible | Full breakpoint debugging |
| **Prerequisite** | Deployed + online | Deployed + online + AdminCode | Project reference to FunctionApp |
| **Builder** | `AzureExt.Trigger.FunctionApp.Http(id)` | `AzureExt.Trigger.FunctionApp.ManagedFunction(id, name)`, or `Managed<T>(id, method)` | `AzureExt.Trigger.FunctionApp.InProcessHttp<T>(action)` |
| **Package** | TestFramework.Azure | TestFramework.Azure by name; TestFramework.Azure.Functions by attribute | TestFramework.Azure.Functions |

### 8.4 Supported IActionResult Types (InProcess)

The in-process trigger turns the returned `IActionResult` into the step's `HttpResponseResultContext`:

| IActionResult type | Behaviour |
|-------------------|-----------|
| `null` | 200 OK, empty body |
| `ObjectResult` (incl. `OkObjectResult`, `BadRequestObjectResult`, …) | Status from `StatusCode`; a string as text, anything else as camelCase JSON, as the host writes it |
| `ContentResult` | Status, body, and `ContentType` preserved |
| `JsonResult` | Status + `Value` as camelCase JSON (`application/json`) |
| `StatusCodeResult` (incl. `OkResult`, `NoContentResult`, …) | Status, no body |
| Any other type | `FrameworkConfigurationException` naming the supported types |

### 8.5 Service Bus Temp Subscription Lifecycle

### 8.5 Service Bus Receive Modes

| Mode | Required config fields | Runtime behaviour |
|------|------------------------|-------------------|
| Queue | `ConnectionString`, `QueueName` | `MessageReceived(...)` listens directly on the queue. No subscription is required. |
| Topic + subscription | `ConnectionString`, `TopicName`, `SubscriptionName` | `MessageReceived(...)` uses the configured subscription. |
| Topic + temp subscription | `ConnectionString`, `TopicName` | `MessageReceived(...).WithTempSubscription()` creates a filtered temp subscription during pre-step and deletes it during cleanup. |

`RequiresSession` applies to queue and topic receive modes.

### 8.6 Service Bus Temp Subscription Lifecycle

```mermaid
stateDiagram-v2
    [*] --> PreStep : Timeline run starts
    PreStep --> SubscriptionLive : CreateSubscription (CorrelationFilter + TTL ≥ 1 h)
    SubscriptionLive --> Receiving : Event waiting for message
    Receiving --> Matched : Message received and filtered
    Matched --> CleanupStep : Timeline run ends
    CleanupStep --> [*] : DeleteSubscription

    Receiving --> TimedOut : Timeout elapsed
    TimedOut --> CleanupStep

    note right of SubscriptionLive
        TTL is max(configuredTimeout, 1 h)
        Subscription auto-deletes if
        the cleanup step never runs
    end note
```

### 8.7 Cosmos Client Options

Register `ICosmosClientOptionsProvider` or call `ConfigureCosmosClientOptions(...)` to customize `CosmosClientOptions` for Cosmos SDK behavior.

`AzureExt.Trigger.IsLive.CosmosDb(...)` does not use a separate Cosmos config timeout. It uses the normal step timeout configured by the timeline, for example `.WithTimeout(...)` on the builder.

### 8.8 SQL Migration Tracking

```mermaid
stateDiagram-v2
    [*] --> CheckTracker : SqlDatabaseRowArtifactDescriber.Setup()
    CheckTracker --> AlreadyMigrated : DB already checked this process
    AlreadyMigrated --> Ready

    CheckTracker --> FirstUse : Not yet checked
    FirstUse --> HasMigrations : GetMigrations() returns entries
    HasMigrations --> ApplyMigrations : MigrateAsync()
    FirstUse --> NoMigrations
    NoMigrations --> EnsureCreated : EnsureCreatedAsync()
    ApplyMigrations --> Ready
    EnsureCreated --> Ready

    Ready --> [*] : DbContext ready for CRUD

    note right of FirstUse
        SqlMigrationTracker is static (process-wide).
        Each physical database is checked exactly
        once per process lifetime.
        table-already-exists errors are swallowed
        (SQL Server error 2714 only).
    end note
```

---

## 9. Architecture Decisions

### ADR-1: Static Entry-Point Class Instead of Extension Methods

**Context:** The Azure API must be easy to discover without needing to know which extension methods exist.

**Decision:** `AzureExt` as a static class with nested proxy classes.

**Consequence:** Auto-complete immediately shows `AzureExt.Trigger.*`, `AzureExt.Artifact.*`, etc. Trade-off: not extensible by third parties without modifying the class.

### ADR-2: VariableReference for Dynamic Artifact Identifiers

**Context:** Artifact references (e.g. blob path, table row key) must be resolvable from variables at runtime.

**Decision:** `ArtifactReference` constructors accept `VariableReference<string>` instead of `string`.

**Consequence:** `Var.Const("fixed-path")` for static tests, `Var.Ref<string>("dynamicPath")` for parametrised tests. Artifacts can be named dynamically inside `ForEach` loops.

### ADR-3: 3-Tier SQL DbContext Resolution

**Context:** A test may use multiple SQL databases with different schemas. Identifier → DbContext mapping must be flexible.

**Decision:** 3-tier lookup: (1) explicit registry entries → (2) CLR type name from config → (3) default context.

**Consequence:** Simple tests need only a default context; complex tests can register a context per identifier.

### ADR-4: Pre/Cleanup Steps for Service Bus Subscriptions

**Context:** Temporary subscriptions must be created before a message arrives and deleted afterwards.

**Decision:** `ServiceBusProcessEvent` implements `IHasPreStep` and `IHasCleanupStep`. Core's preprocessor automatically inserts these steps into the pre-setup and cleanup stages.

**Consequence:** Test developers don't manage subscription lifecycle — it's handled automatically.

### ADR-5: InProcess Trigger via Proxy Pattern

**Context:** InProcess tests need access to DI services and variables without starting the Azure Functions host.

**Decision:** `FunctionAppHttpInProcessCallProxy` provides `HttpRequest`, `GetService()`, and `GetVariable()`. The function class is resolved from the run's services. The trigger and the proxy live in TestFramework.Azure.Functions, because they need ASP.NET Core, which the base package does not bring.

**Consequence:** Full debugging support; only HTTP triggers are supported in-process.

---

## 10. Quality Requirements

### 10.1 Quality Tree

```mermaid
mindmap
  root((Quality))
    Reliability
      Automatic artifact cleanup
      Temp subscriptions with TTL as safety net
      SQL migration tracking
    Maintainability
      One artifact triple per service
      Identifier pattern is extensible
      IConfigProvider is swappable
    Usability
    AzureExt fluent API
      Staged builder for Functions
      JSON configuration
    Testability
      InProcess trigger for debugging
      VariableReference for parametrisation
      ArtifactFinder for query validation
```

### 10.2 Quality Scenarios

| Scenario | Goal | Expected behaviour |
|----------|------|--------------------|
| Write new Cosmos test | Usability | `AzureExt.Artifact.DB.CosmosDbRef<T>(…)` returns type-safe ref; describer handles upsert/delete |
| Test blob not cleaned up | Reliability | Cleanup stage calls `BlobClient.DeleteAsync()` for every artifact that was set up |
| Add new SQL database | Maintainability | Only add a config section entry; optionally register a DbContext |
| Service Bus test interferes | Testability | Temp subscription with CorrelationId filter isolates the test |
| Function App offline | Reliability | HTTP reachability probe fails → `FunctionAppPingException` with clear message |
| InProcess debugging needed | Testability | `InProcessHttp<T>` allows breakpoints inside function logic |

---

## 11. Risks and Technical Debt

| # | Risk / Debt | Impact | Mitigation |
|---|------------|--------|-----------|
| 1 | **SQL type conversion uses `Convert.ChangeType`** for composite PK values | May fail for non-standard types | Validated against EF Core key types; add guards with informative errors if needed |
| 2 | **Cosmos default resolver uses reflection** (searches for "id"/"partitionKey" properties case-insensitively) | Silent failure if domain model uses non-standard naming | Implement `ICosmosDbIdentifierResolver` to override; document naming convention |
| 3 | **InProcess `IActionResult` limited to 4 types** | Other result types (Redirect, File, …) throw `NotSupportedException` | Add further types on demand |
| 4 | **Service Bus TTL = max(timeout, 1 h)** | Subscription lives up to 1 h even if timeout is shorter | Intentional safety net; auto-delete on idle also set to 2×TTL |
| 5 | **No Queue artifact** for Storage Account | Only Blob and Table covered | Implement as a new artifact triple when needed |
| 6 | **No Event Hub / Event Grid integration** | Only Service Bus covered | Implement as a new artifact triple / async event when needed |

---

## 12. Glossary

| Term | Definition |
|------|-----------|
| **AzureExt** | Static entry-point class for all Azure operations |
| **Identifier** | Strongly typed name for an Azure service instance (e.g. `"MainStorage"`) — maps to a JSON config section |
| **ConfigShape\<T\>** | How one configuration section maps to a resource, both ways |
| **Trigger** | Step that initiates an action in Azure (Function HTTP call, send Service Bus message) |
| **Artifact** | Managed data object in Azure — automatic setup (create) and deconstruct (delete) |
| **ArtifactFinder** | Query logic for finding artifacts (Cosmos SQL, EF Core LINQ, OData filter) |
| **Event** | Step that waits for an asynchronous external event (e.g. receive Service Bus message) |
| **Temp Subscription** | One-off Service Bus topic subscription with server-side filter, auto-deleted after test |
| **InProcess trigger** | Function invocation directly in the test process — no deployment needed, full debugging; in TestFramework.Azure.Functions |
| **Managed trigger** | Function invocation via admin endpoint (POST /admin/functions/{name}) |
| **Remote HTTP trigger** | Function invocation via the normal HTTP endpoint with a function key |
| **DbContext Registry** | Maps `SqlDatabaseIdentifier` → EF Core `DbContext` type |
| **MigrationTracker** | Process-wide static tracker ensuring each database is migrated exactly once |
| **CRTP** | Curiously Recurring Template Pattern — from Core, enforces type-safe artifact triples |
| **ManagedResult** | Return type of `ManagedRemoteFunctionAppTrigger`: `StatusCode` + `Body` |

---

## 13. Quickstart

The runnable starting points live where they are compiled and run, so they cannot drift from the API:

- the package [README](../TestFramework.Azure/README.md), whose samples `ReadmeSamplesTests` runs in the suite, and
- the [Showroom's Azure lane](https://github.com/DeadMoon0/TestFramework-Showroom/tree/main/TestFramework.Showroom.Azure),
  one chapter per service, from configuration (`A0`) to a persistent hosted fixture (`A9`).
