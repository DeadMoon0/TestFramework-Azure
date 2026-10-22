using System.Collections.Generic;
using System.Threading.Tasks;
using TestFramework.Azure.Runtime;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Environment;
using TestFramework.Core.Events;
using TestFramework.Core.Steps;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.Events;

/// <summary>
/// Waits until a blob, table entity, Cosmos item or SQL row exists, and yields what it holds.
/// </summary>
/// <remarks>
/// <para>
/// Built over the same reference an artifact uses, so "is it there" is answered by exactly the read a registered
/// artifact would make - there is no second way of addressing the item to keep in step with the first.
/// </para>
/// <para>
/// The step's timeout is the budget. Paired with <c>WaitForNoEvent</c> it also proves that something does not appear.
/// </para>
/// </remarks>
/// <typeparam name="TArtifactDescriber">The artifact describer type.</typeparam>
/// <typeparam name="TArtifactData">The artifact data type.</typeparam>
/// <typeparam name="TArtifactReference">The artifact reference type.</typeparam>
public sealed class AzureArtifactAppearedEvent<TArtifactDescriber, TArtifactData, TArtifactReference>
    : AsyncEvent<AzureArtifactAppearedEvent<TArtifactDescriber, TArtifactData, TArtifactReference>, AzureArtifactAppeared<TArtifactData>>, IHasEnvironmentRequirements
    where TArtifactDescriber : ArtifactDescriber<TArtifactDescriber, TArtifactData, TArtifactReference>, new()
    where TArtifactData : ArtifactData<TArtifactData, TArtifactDescriber, TArtifactReference>
    where TArtifactReference : ArtifactReference<TArtifactReference, TArtifactDescriber, TArtifactData>
{
    private readonly TArtifactReference reference;
    private readonly string kindName;
    private readonly EnvironmentRequirement requirement;

    internal AzureArtifactAppearedEvent(TArtifactReference reference, string kindName, EnvironmentRequirement requirement)
    {
        this.reference = reference;
        this.kindName = kindName;
        this.requirement = requirement;
    }

    /// <inheritdoc />
    public override string Name => $"{kindName} Appeared";

    /// <inheritdoc />
    public override string Description => $"Waits until the {kindName.ToLowerInvariant()} exists and yields what it holds.";

    /// <inheritdoc />
    public override bool DoesReturn => true;

    /// <inheritdoc />
    public override Step<AzureArtifactAppeared<TArtifactData>> Clone()
        => new AzureArtifactAppearedEvent<TArtifactDescriber, TArtifactData, TArtifactReference>((TArtifactReference)reference.CloneForRun(), kindName, requirement).WithClonedOptions(this);

    /// <summary>
    /// Reads the item until it exists.
    /// </summary>
    public override async Task<AzureArtifactAppeared<TArtifactData>?> DoEventPolling(RunContext context)
    {
        while (true)
        {
            ArtifactResolveResult<TArtifactDescriber, TArtifactData, TArtifactReference> read = await reference.ResolveToDataAsync(context, ArtifactVersionIdentifier.Default);
            if (read.Found && read.Data is not null)
                return new AzureArtifactAppeared<TArtifactData>(read.Data);

            await Task.Delay(AzureTimings.ArtifactAppearancePollInterval, context.Deadline.Token);
        }
    }

    /// <inheritdoc />
    public override void DeclareIO(StepIOContract contract) => reference.DeclareIO(contract);

    /// <inheritdoc />
    public IReadOnlyCollection<EnvironmentRequirement> GetEnvironmentRequirements(VariableStore variableStore) => [requirement];
}

/// <summary>
/// What an appearance wait found.
/// </summary>
/// <typeparam name="TArtifactData">The artifact data type.</typeparam>
public sealed record AzureArtifactAppeared<TArtifactData> : StepResultContext
    where TArtifactData : class
{
    internal AzureArtifactAppeared(TArtifactData data)
    {
        Data = data;
    }

    /// <summary>
    /// What the blob, entity, item or row held when it was first seen.
    /// </summary>
    public TArtifactData Data { get; }
}
