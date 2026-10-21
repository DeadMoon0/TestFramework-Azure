using System.Collections.Generic;

namespace TestFramework.Azure.Tests.ResourceStandard;

/// <summary>
/// What does not meet <see cref="ResourceContract"/> yet, each line with the step of the plan that closes it.
/// </summary>
/// <remarks>
/// This list only shrinks. A new violation is not added here - it is fixed, or the contract changes. An entry
/// whose violation is gone fails <see cref="ResourceStandardTests.EveryListedGapIsStillOpen"/>, so it is removed
/// in the change that closes it. A cell meant to stay empty belongs in <see cref="ResourceContract.NotApplicable"/>
/// with its reason, not here.
/// </remarks>
internal static class ResourceStandardGaps
{
    public static IReadOnlyDictionary<string, string> Open { get; } = new Dictionary<string, string>
    {
        // Step 2 - blob addressing per container and a blob finder
        ["Blob.Finder: AzureExt.ArtifactFinder.StorageAccount.BlobQuery is missing"] = "step 2",
        ["Blob.Reference: the unit cannot be named per call ('containerName')"] = "step 2",
        ["Blob.Seed: the unit cannot be named per call ('containerName')"] = "step 2",

        // Step 4 - received messages on par with sent ones
        ["ServiceBusReceivedMessageContext: GetApplicationProperties is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetContentType is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetReplyTo is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetReplyToSessionId is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetScheduledEnqueueTime is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetSessionId is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetSubject is missing although the sent message has it"] = "step 4",
        ["ServiceBusReceivedMessageContext: GetTo is missing although the sent message has it"] = "step 4",

        // Step 5 - finders and references take run values and constants
        ["Blob.Reference: no overload takes constant keys"] = "step 5",
        ["SqlDatabase.Finder: no overload takes every key as a run value"] = "step 5",
        ["SqlDatabase.Reference: no overload takes constant keys"] = "step 5",
        ["Table.Finder: no overload takes every key as a run value"] = "step 5",
        ["Table.Reference: no overload takes constant keys"] = "step 5",

        // Step 6 - seeding derives keys from the data
        ["SqlDatabase.Seed: keys are passed although the data carries them"] = "step 6",

        // Step 7 - naming unification
        ["AzureExt.ArtifactFinder.DB.CosmosDbQuery: 'dbIdentifier' should be 'identifier'"] = "step 7",
        ["AzureExt.ArtifactFinder.DB.SqlDatabaseQuery: 'dbIdentifier' should be 'identifier'"] = "step 7",
        ["AzureIsLiveResult: GetResult is missing"] = "step 7",
        ["Blob.ValueAccessor: handle.Value is missing"] = "step 7",
        ["CosmosDb.Seed: run.AddCosmosDbArtifact is missing"] = "step 7",
        ["CosmosDb.StoreAccessor: store.GetCosmosDbArtifact is missing"] = "step 7",
        ["CosmosDb.ValueAccessor: handle.Value is missing"] = "step 7",
        ["handle.Bytes is not placed in the contract"] = "step 7",
        ["handle.Entity is not placed in the contract"] = "step 7",
        ["handle.Item is not placed in the contract"] = "step 7",
        ["handle.Row is not placed in the contract"] = "step 7",
        ["HttpResponseResultContext: GetResult is missing"] = "step 7",
        ["LogicAppCapturedResult: GetResponseBody should be GetBody"] = "step 7",
        ["LogicAppCapturedResult: GetResponseHeaders should be GetHeaders"] = "step 7",
        ["LogicAppCapturedResult: GetResult is missing"] = "step 7",
        ["LogicAppExecutionResult: GetResponseBody should be GetBody"] = "step 7",
        ["LogicAppExecutionResult: GetResponseHeaders should be GetHeaders"] = "step 7",
        ["LogicAppExecutionResult: GetResult is missing"] = "step 7",
        ["LogicAppRunContext: GetResult is missing"] = "step 7",
        ["LogicAppRunDetails: GetResult is missing"] = "step 7",
        ["LogicAppRunDetails: GetStatus should be GetRunStatus"] = "step 7",
        ["LogicAppTriggerResult: GetResult is missing"] = "step 7",
        ["ManagedResult: GetResult is missing"] = "step 7",
        ["run.AddBlobArtifact: 'storageAccountId' should be 'identifier'"] = "step 7",
        ["run.AddCosmosDbItemArtifact is not placed in the contract"] = "step 7",
        ["run.AddCosmosDbItemArtifact: 'dbIdentifier' should be 'identifier'"] = "step 7",
        ["run.AddCosmosDbItemArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["run.AddSqlDatabaseArtifact: 'dbIdentifier' should be 'identifier'"] = "step 7",
        ["run.AddTableEntityArtifact is not placed in the contract"] = "step 7",
        ["run.AddTableEntityArtifact: 'storageAccountId' should be 'identifier'"] = "step 7",
        ["run.BlobArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["run.CosmosDbArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["run.SqlDatabaseArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["run.TableArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["ServiceBusReceivedMessageContext: GetResult is missing"] = "step 7",
        ["ServiceBusSentMessageContext: GetResult is missing"] = "step 7",
        ["SqlDatabase.ValueAccessor: handle.Value is missing"] = "step 7",
        ["store.GetBlobArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["store.GetCosmosDbItemArtifact is not placed in the contract"] = "step 7",
        ["store.GetCosmosDbItemArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["store.GetSqlDatabaseArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["store.GetTableEntityArtifact is not placed in the contract"] = "step 7",
        ["store.GetTableEntityArtifact: 'identifier' should be 'artifactId'"] = "step 7",
        ["Table.Seed: run.AddTableArtifact is missing"] = "step 7",
        ["Table.StoreAccessor: store.GetTableArtifact is missing"] = "step 7",
        ["Table.ValueAccessor: handle.Value is missing"] = "step 7",

        // Step 8 - appearance events for data kinds (after Core's negative wait)
        ["Blob.AppearanceEvent: AzureExt.Event.Blob.Appeared is missing"] = "step 8",
        ["CosmosDb.AppearanceEvent: AzureExt.Event.CosmosDb.Appeared is missing"] = "step 8",
        ["SqlDatabase.AppearanceEvent: AzureExt.Event.SqlDatabase.Appeared is missing"] = "step 8",
        ["Table.AppearanceEvent: AzureExt.Event.Table.Appeared is missing"] = "step 8",

        // Step 9 - storage queues removed
        ["StorageAccountConfig.QueueName: nothing in the contract reads it"] = "step 9",
    };
}
