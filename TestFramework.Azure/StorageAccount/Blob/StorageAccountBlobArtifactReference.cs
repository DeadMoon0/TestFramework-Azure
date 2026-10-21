using TestFramework.Core.Steps;
using System.Linq;
using System.Threading.Tasks;
using TestFramework.Azure.Configuration;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.Identifier;
using TestFramework.Azure.Runtime;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.StorageAccount.Blob;

/// <summary>
/// Reference to a blob inside a blob container of a Storage Account.
/// </summary>
/// <remarks>
/// The identifier names the account; the container is named per reference and defaults to the account's
/// configured <see cref="StorageAccountConfig.BlobContainerName"/>. One account with several containers therefore
/// needs one identifier, not one per container - the same way a table is named per reference.
/// </remarks>
public class StorageAccountBlobArtifactReference : ArtifactReference<StorageAccountBlobArtifactReference, StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData>
{
    private readonly VariableReference<string>? _containerName;
    private readonly VariableReference<string> _path;

    private string? _pinnedContainer;
    private string _pinnedPath = "";

    /// <summary>
    /// Initializes a reference to a blob in the account's configured container.
    /// </summary>
    /// <param name="identifier">The Storage Account identifier.</param>
    /// <param name="path">The blob path variable.</param>
    public StorageAccountBlobArtifactReference(StorageAccountIdentifier identifier, VariableReference<string> path)
        : this(identifier, null, path)
    {
    }

    /// <summary>
    /// Initializes a reference to a blob in a named container.
    /// </summary>
    /// <param name="identifier">The Storage Account identifier.</param>
    /// <param name="containerName">The blob container name variable; <c>null</c> uses the configured container.</param>
    /// <param name="path">The blob path variable.</param>
    public StorageAccountBlobArtifactReference(StorageAccountIdentifier identifier, VariableReference<string>? containerName, VariableReference<string> path)
    {
        Identifier = identifier;
        _containerName = containerName;
        _path = path;
    }

    /// <summary>
    /// The Storage Account identifier used to resolve the blob container.
    /// </summary>
    public StorageAccountIdentifier Identifier { get; }

    /// <summary>
    /// Pins the reference to a concrete container and blob path.
    /// </summary>
    public override void OnPinReference(RunContext context)
    {
        _pinnedContainer = _containerName?.GetRequiredValue(context.Variables);
        _pinnedPath = _path.GetRequiredValue(context.Variables);
        CanDeconstruct = true;
    }

    /// <summary>
    /// Resolves the reference into concrete blob artifact data.
    /// </summary>
    public override async Task<ArtifactResolveResult<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference>> ResolveToDataAsync(RunContext context, ArtifactVersionIdentifier versionIdentifier)
    {
        BlobReadResponse blob = await OpenContainer(context).ReadBlobAsync(GetPath(context.Variables), context.Deadline.Token);
        if (!blob.Found) return new ArtifactResolveResult<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference> { Found = false };
        return new ArtifactResolveResult<StorageAccountBlobArtifactDescriber, StorageAccountBlobArtifactData, StorageAccountBlobArtifactReference>
        {
            Found = true,
            Data = new StorageAccountBlobArtifactData(blob.Data ?? [], blob.Metadata?.ToDictionary() ?? [])
            {
                Identifier = versionIdentifier
            }
        };
    }

    /// <summary>
    /// Declares the variable inputs required by the reference.
    /// </summary>
    public override void DeclareIO(StepIOContract contract)
    {
        if (_containerName is not null)
            contract.Input(_containerName);

        contract.Input(_path);
    }

    /// <summary>
    /// Gets the blob path, using the pinned value when the reference has been pinned.
    /// </summary>
    /// <returns>The blob path.</returns>
    public string GetPath(VariableStore variableStore)
    {
        if (IsPinned) return _pinnedPath;
        return _path.GetRequiredValue(variableStore);
    }

    /// <summary>
    /// Gets the container name the reference names, or <c>null</c> when it uses the account's configured container.
    /// </summary>
    /// <returns>The container name, or <c>null</c>.</returns>
    public string? GetContainerName(VariableStore variableStore)
    {
        if (IsPinned) return _pinnedContainer;
        return _containerName?.GetRequiredValue(variableStore);
    }

    /// <summary>
    /// Opens the container this reference addresses.
    /// </summary>
    internal IBlobContainerAdapter OpenContainer(RunContext context) => OpenContainer(context, Identifier, GetContainerName(context.Variables));

    /// <summary>
    /// Opens a named container of an account, or its configured one when no name is given.
    /// </summary>
    internal static IBlobContainerAdapter OpenContainer(RunContext context, StorageAccountIdentifier identifier, string? containerName)
    {
        Resolved<StorageAccountConfig> account = AzureResources.For<StorageAccountConfig>(context, identifier);
        return context.Services.GetAzureComponentFactory().Blob.CreateContainer(account, containerName ?? account.Value.BlobContainerNameRequired);
    }

    /// <summary>
    /// Returns a readable string representation of the reference.
    /// </summary>
    /// <returns>A string representation of the reference.</returns>
    public override string ToString() => IsPinned
        ? $"Azure Blob: {Identifier}/{(_pinnedContainer is null ? "" : _pinnedContainer + "/")}{_pinnedPath}"
        : "Azure Blob (unresolved)";
}
