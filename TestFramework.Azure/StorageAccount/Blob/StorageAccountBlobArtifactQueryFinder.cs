using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.Runtime;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Steps;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.StorageAccount.Blob;

/// <summary>
/// Finds blob artifacts by listing the blobs under a path prefix.
/// </summary>
/// <remarks>
/// Blobs are listed in name order, so <see cref="FindAsync"/> returns the first name under the prefix. Each result
/// addresses the same container the finder lists, so a blob found in a named container is read and cleaned up there.
/// </remarks>
public class StorageAccountBlobArtifactQueryFinder
    : ArtifactFinder<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference>
{
    private readonly StorageAccountIdentifier _identifier;
    private readonly VariableReference<string>? _containerName;
    private readonly VariableReference<string> _prefix;

    /// <summary>
    /// Initializes a finder over the blobs under a prefix.
    /// </summary>
    /// <param name="identifier">The Storage Account identifier.</param>
    /// <param name="containerName">The blob container name variable; <c>null</c> lists the configured container.</param>
    /// <param name="prefix">The path prefix variable; an empty prefix matches every blob.</param>
    public StorageAccountBlobArtifactQueryFinder(StorageAccountIdentifier identifier, VariableReference<string>? containerName, VariableReference<string> prefix)
    {
        _identifier = identifier;
        _containerName = containerName;
        _prefix = prefix;
    }

    /// <summary>
    /// Finds the first blob under the prefix.
    /// </summary>
    public override async Task<ArtifactFinderResult?> FindAsync(RunContext context)
    {
        string? containerName = _containerName?.GetRequiredValue(context.Variables);
        IBlobContainerAdapter container = StorageAccountBlobArtifactReference.OpenContainer(context, _identifier, containerName);

        await foreach (string name in container.ListBlobNamesAsync(_prefix.GetRequiredValue(context.Variables), context.Deadline.Token))
        {
            return new ArtifactFinderResult(Found(containerName, name));
        }

        return null;
    }

    /// <inheritdoc />
    public override void DeclareIO(StepIOContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        contract.Input(_containerName);
        contract.Input(_prefix);
    }

    /// <summary>
    /// Finds every blob under the prefix.
    /// </summary>
    public override async Task<ArtifactFinderResultMulti> FindMultiAsync(RunContext context)
    {
        string? containerName = _containerName?.GetRequiredValue(context.Variables);
        IBlobContainerAdapter container = StorageAccountBlobArtifactReference.OpenContainer(context, _identifier, containerName);

        List<ArtifactFinderResult> found = [];
        await foreach (string name in container.ListBlobNamesAsync(_prefix.GetRequiredValue(context.Variables), context.Deadline.Token))
        {
            found.Add(new ArtifactFinderResult(Found(containerName, name)));
        }

        return new ArtifactFinderResultMulti([.. found]);
    }

    private StorageAccountBlobArtifactReference Found(string? containerName, string name) =>
        new(_identifier, containerName is null ? null : Var.Const(containerName), Var.Const(name));
}
