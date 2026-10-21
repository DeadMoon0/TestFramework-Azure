using System;
using System.Collections.Generic;
using System.Linq;
using Xunit.Abstractions;

namespace TestFramework.Azure.Tests.ResourceStandard;

/// <summary>
/// Holds every Azure resource kind to <see cref="ResourceContract"/>. A rule fails on a violation that is not a
/// listed gap, and on a listed gap that is no longer a violation - so the gap list cannot grow by accident and
/// cannot go stale.
/// </summary>
public class ResourceStandardTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryRequiredCellExists() => AssertOnlyListedGaps(ResourceStandardRules.Presence());

    [Fact]
    public void EveryPublicMemberIsPlacedInTheContract() => AssertOnlyListedGaps(ResourceStandardRules.Placement());

    [Fact]
    public void ReferencesAndFindersTakeRunValues() => AssertOnlyListedGaps(ResourceStandardRules.RunValues());

    [Fact]
    public void AnAccountLevelKindNamesItsUnitPerCall() => AssertOnlyListedGaps(ResourceStandardRules.Addressing());

    [Fact]
    public void SeedingDerivesTheKeysTheDataCarries() => AssertOnlyListedGaps(ResourceStandardRules.Seeding());

    [Fact]
    public void IdentifierParametersAreNamedAlike() => AssertOnlyListedGaps(ResourceStandardRules.ParameterNames());

    [Fact]
    public void ResultGettersAreSymmetric() => AssertOnlyListedGaps(ResourceStandardRules.Getters());

    [Fact]
    public void EveryConfigurationPropertyIsRead() => AssertOnlyListedGaps(ResourceStandardRules.Configuration());

    [Fact]
    public void EveryListedGapIsStillOpen()
    {
        // A gap that was fixed - or whose rule was reworded - would otherwise sit in the list forever, matched by
        // nothing. Remove the entry in the change that closes it.
        HashSet<string> all = [.. ResourceStandardRules.Presence(), .. ResourceStandardRules.Placement(), .. ResourceStandardRules.RunValues(),
            .. ResourceStandardRules.Addressing(), .. ResourceStandardRules.Seeding(), .. ResourceStandardRules.ParameterNames(),
            .. ResourceStandardRules.Getters(), .. ResourceStandardRules.Configuration()];

        Assert.Empty(ResourceStandardGaps.Open.Keys.Where(gap => !all.Contains(gap)));
    }

    private void AssertOnlyListedGaps(IEnumerable<string> violations)
    {
        string[] found = [.. violations];
        foreach (string violation in found)
            output.WriteLine(ResourceStandardGaps.Open.TryGetValue(violation, out string? step) ? $"  gap ({step}): {violation}" : $"  NEW: {violation}");

        string[] unexpected = [.. found.Where(violation => !ResourceStandardGaps.Open.ContainsKey(violation))];
        Assert.True(unexpected.Length == 0,
            "Violations of the resource standard that are not listed gaps. Fix them, or - if the contract is wrong - change the contract:"
            + Environment.NewLine + string.Join(Environment.NewLine, unexpected));
    }
}
