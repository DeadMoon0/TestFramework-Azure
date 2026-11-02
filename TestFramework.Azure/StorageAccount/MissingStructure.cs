using System;
using TestFramework.Core.Exceptions;

namespace TestFramework.Azure.StorageAccount;

/// <summary>
/// The refusal for an artifact written into a container or table that does not exist.
/// </summary>
/// <remarks>
/// Artifacts write content only. The service's own answer - a 404 with an error code - says what is missing but not
/// that creating it is somebody else's job, so the first write says so instead.
/// </remarks>
internal static class MissingStructure
{
    internal static FrameworkConfigurationException For(string kind, string? name, string identifier, Exception inner)
        => new($"{kind} '{name}' does not exist in storage account '{identifier}'. Artifacts write into it and never create it.", inner)
        {
            RecoverySteps =
            [
                "In a container environment, declare it on the storage definition, in ConfigureStorage(...) or as its BlobContainerName/TableName.",
                "Against a deployed account, create it with the deployment.",
            ],
        };
}
