![Icon](https://raw.githubusercontent.com/DeadMoon0/TestFramework-Common/96ef4240c1e55ba95a20b99285219a61407c6355/Assets/Icon.svg)
[![NuGet Version](https://img.shields.io/nuget/v/TestFramework.Azure?label=nuget%20TestFramework.Azure)](https://www.nuget.org/packages/TestFramework.Azure)

# TestFramework-Azure

## What TestFramework Is

TestFramework is a timeline-based test framework for building integration-style test workflows.
It lets you model a test run as an ordered flow of triggers, waits, variables, artifacts, and assertions.

This solution adds Azure-focused building blocks on top of that runtime.

## Boundary First

`TestFramework.Azure` owns Azure-facing triggers, events, artifacts, and typed configuration.

It does not own local Docker/bootstrap concerns. When you want the same Azure trigger surface against emulator-backed local infrastructure, keep the timeline and Azure APIs the same and switch the run environment through `TestFramework.Container.Azure`.

## What This Solution Covers

TestFramework-Azure contains the Azure extension packages for the ecosystem.
It is the solution you add when your timelines need to interact with Microsoft Azure services such as Function Apps, Service Bus, Blob Storage, Table Storage, Cosmos DB, or SQL-backed artifacts.

- `TestFramework.Azure` is the package every Azure timeline uses. It brings neither ASP.NET Core nor the Azure Functions Worker.
- `TestFramework.Azure.Functions` adds what needs a Function App's own code: in-process HTTP execution (`InProcessHttp<T>`) and endpoint selection from a function's attributes (`SelectEndpointWithMethod<T>`, `Managed<T>`). See [its README](./TestFramework.Azure.Functions/README.md).

## What You Can Do With It

With this solution you can:

- call Azure Function App endpoints from a timeline
- invoke Azure Logic Apps in both stateful and stateless modes
- send messages and wait for messages with Service Bus flows
- work with Azure-backed artifacts such as blobs, tables, Cosmos items, and SQL data
- seed related artifacts as one Core `ArtifactSet`: `set.AddSqlDatabaseArtifact(...)`, `set.AddBlobArtifact(...)` and
  the other seeding helpers take the same parameters as on the run, member name first
- combine Azure interactions with the core timeline engine and assertions from TestFramework-Core

Logic App mode matters:
- stateful workflows use `Call()` and can be followed by `RunCompleted(...)` or `RunReachedStatus(...)`
- stateless workflows use `CallAndCapture()` and return the callback result directly
- Consumption workflows are supported through nested `Consumption` settings, and users only need to provide the URLs required by the features they use

## Output Bindings

Azure steps now expose strongly-typed result binders so useful outputs can flow directly into timeline variables without forcing consumers to unpack raw response objects by hand.

```csharp
Timeline timeline = Timeline.Create()
	.Trigger(AzureExt.Trigger.LogicApp.Http("logic").Workflow("workflow").Manual().CallAndCapture())
	.GetInvokeUri("logicInvokeUri")
	.GetRunStatus("logicRunStatus")
	.GetBody("logicResponseBody")
	.Build();
```

The same pattern is available for Function App HTTP results, managed Function App calls, Service Bus send results, Logic App execution/run-context results, and Azure `IsLive` probes.

## Related Repositories

- [TestFramework-Core](https://github.com/DeadMoon0/TestFramework-Core) for the runtime engine this solution extends
- [TestFramework-Showroom](https://github.com/DeadMoon0/TestFramework-Showroom) for Azure example scenarios and onboarding samples
- [TestFramework-LocalIO](https://github.com/DeadMoon0/TestFramework-LocalIO) if your tests also need local machine setup or file-based preparation steps

## Where To Start

- Read the package-level overview in [TestFramework.Azure/README.md](./TestFramework.Azure/README.md)
- Use the Showroom repository for example-driven learning and begin with `TestFramework.Showroom.Azure/A1_BlobStorage.cs`, `A4_ServiceBus.cs`, and `A6_IntegratedAzure.cs`
- Keep TestFramework-Core nearby because most Azure timelines build directly on its timeline and configuration model
- For Logic Apps, prefer the package README first because it now documents the stateful vs stateless API split explicitly
- For remote Function Apps, prefer `SelectFunction(name, method)` when you want the default `api/{name}` route instead of spelling it out by hand
- For local Docker-backed Azure runs, move to `TestFramework.Container.Azure`; keep `TestFramework.Azure` focused on the Azure interaction layer, not the bootstrap layer

## CI Pull Requests

- Pull requests run unit tests through the GitHub Actions workflow `unit-tests`.
- If branch protection requires status checks, `unit-tests` must pass before merge.

Local pre-PR test command:

```bash
dotnet test TestFramework.Azure.slnx --configuration Release
```
