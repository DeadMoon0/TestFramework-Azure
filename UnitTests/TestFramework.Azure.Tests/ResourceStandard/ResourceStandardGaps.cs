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
        // Step 8 - appearance events for data kinds (after Core's negative wait)
        ["Blob.AppearanceEvent: AzureExt.Event.Blob.Appeared is missing"] = "step 8",
        ["CosmosDb.AppearanceEvent: AzureExt.Event.CosmosDb.Appeared is missing"] = "step 8",
        ["SqlDatabase.AppearanceEvent: AzureExt.Event.SqlDatabase.Appeared is missing"] = "step 8",
        ["Table.AppearanceEvent: AzureExt.Event.Table.Appeared is missing"] = "step 8",

        // Step 9 - storage queues removed
        ["StorageAccountConfig.QueueName: nothing in the contract reads it"] = "step 9",
    };
}
