using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TestFramework.Azure.Configuration.SpecificConfigs;
using TestFramework.Azure.ServiceBus;
using TestFramework.Core.Steps;

namespace TestFramework.Azure.Tests.ResourceStandard;

/// <summary>
/// The checks behind <see cref="ResourceStandardTests"/>. Each rule yields one line per violation, worded so the
/// same violation always produces the same line - that line is what <see cref="ResourceStandardGaps"/> lists.
/// </summary>
internal static class ResourceStandardRules
{
    private static readonly AzureSurface Surface = AzureSurface.Read();

    /// <summary>Every required cell resolves to a public member named by the contract's rule.</summary>
    public static IEnumerable<string> Presence()
    {
        foreach ((ResourceKind kind, Capability capability) in ResourceContract.RequiredCells())
        {
            string path = ResourceContract.MemberPath(kind, capability);
            bool present = capability == Capability.ValueAccessor
                ? Surface.HandleOverloads("Value", kind.ArtifactData!).Count > 0
                : Surface.Overloads(path).Count > 0;

            if (!present)
                yield return $"{kind}.{capability}: {path} is missing";
        }
    }

    /// <summary>Every public member of the surface is a contract cell or a placed extra.</summary>
    public static IEnumerable<string> Placement()
    {
        HashSet<string> placed = [.. ResourceContract.RequiredCells().Select(cell => ResourceContract.MemberPath(cell.Kind, cell.Capability))];
        placed.UnionWith(ResourceContract.Extras.Keys);

        return Surface.Members.Keys.Where(path => !placed.Contains(path)).Order(StringComparer.Ordinal)
            .Select(path => $"{path} is not placed in the contract");
    }

    /// <summary>
    /// References and finders take every key as a run value, so a per-run name needs no string building outside
    /// the timeline. Constants need no overload of their own: a plain value converts to a run value implicitly.
    /// </summary>
    public static IEnumerable<string> RunValues()
    {
        foreach ((ResourceKind kind, Capability capability) in ResourceContract.RequiredCells().Where(cell => cell.Capability is Capability.Reference or Capability.Finder))
        {
            IReadOnlyList<MethodInfo> overloads = Surface.Overloads(ResourceContract.MemberPath(kind, capability));
            if (overloads.Count == 0)
                continue;

            if (!overloads.Any(method => Keys(method).All(parameter => AzureSurface.IsRunValue(parameter.ParameterType))))
                yield return $"{kind}.{capability}: no overload takes every key as a run value";
        }
    }

    /// <summary>A kind whose identifier names an account lets every artifact operation name the unit inside it.</summary>
    public static IEnumerable<string> Addressing()
    {
        foreach ((ResourceKind kind, Capability capability) in ResourceContract.RequiredCells()
                     .Where(cell => cell.Kind.UnitParameter is not null && cell.Capability is Capability.Reference or Capability.Finder or Capability.Seed or Capability.SetSeed))
        {
            IReadOnlyList<MethodInfo> overloads = Surface.Overloads(ResourceContract.MemberPath(kind, capability));
            if (overloads.Count > 0 && !overloads.Any(method => method.GetParameters().Any(parameter => parameter.Name == kind.UnitParameter)))
                yield return $"{kind}.{capability}: the unit cannot be named per call ('{kind.UnitParameter}')";
        }
    }

    /// <summary>Seeding derives the keys the data already carries instead of asking for them again.</summary>
    public static IEnumerable<string> Seeding()
    {
        foreach (ResourceKind kind in ResourceContract.Kinds.Where(kind => kind.Axis == Axis.Data))
        {
            foreach (Capability seed in new[] { Capability.Seed, Capability.SetSeed })
            {
                IReadOnlyList<MethodInfo> overloads = Surface.Overloads(ResourceContract.MemberPath(kind, seed));
                if (overloads.Count > 0 && !overloads.Any(method => !method.GetParameters().Any(parameter => parameter.Name!.Contains("key", StringComparison.OrdinalIgnoreCase))))
                    yield return $"{kind}.{seed}: keys are passed although the data carries them";
            }
        }
    }

    /// <summary>A resource identifier is called <c>identifier</c> and an artifact identifier <c>artifactId</c>, everywhere.</summary>
    public static IEnumerable<string> ParameterNames()
    {
        SortedSet<string> found = new(StringComparer.Ordinal);
        foreach ((string path, IReadOnlyList<MethodInfo> overloads) in Surface.Members)
        {
            foreach (ParameterInfo parameter in overloads.SelectMany(method => method.GetParameters()))
            {
                string? expected = AzureSurface.IsResourceIdentifier(parameter.ParameterType) ? "identifier"
                    : parameter.ParameterType.Name == "ArtifactIdentifier" ? "artifactId"
                    : null;

                if (expected is not null && parameter.Name != expected)
                    found.Add($"{path}: '{parameter.Name}' should be '{expected}'");
            }
        }

        return found;
    }

    /// <summary>
    /// Every result context offers <c>GetResult</c> for the whole value, a shared field has one getter name, and a
    /// received message exposes what a sent one does.
    /// </summary>
    public static IEnumerable<string> Getters()
    {
        ILookup<Type, string> getters = typeof(AzureTimelineResultExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name.StartsWith("Get", StringComparison.Ordinal))
            .ToLookup(method => OpenType(method.GetParameters()[0].ParameterType.GetGenericArguments()[0]), method => method.Name);

        IEnumerable<Type> contexts = typeof(AzureExt).Assembly.GetExportedTypes()
            .Where(type => typeof(StepResultContext).IsAssignableFrom(type) && !type.IsAbstract)
            .OrderBy(type => type.Name, StringComparer.Ordinal);

        foreach (Type context in contexts)
        {
            if (!getters[context].Contains("GetResult"))
                yield return $"{context.Name}: GetResult is missing";

            foreach (string name in getters[context].Distinct().Order(StringComparer.Ordinal))
            {
                if (ResourceContract.GetterSpellings.TryGetValue(name, out string? shared))
                    yield return $"{context.Name}: {name} should be {shared}";
            }
        }

        foreach (string name in getters[typeof(ServiceBusSentMessageContext)].Except(getters[typeof(ServiceBusReceivedMessageContext)]).Distinct().Order(StringComparer.Ordinal))
            yield return $"{nameof(ServiceBusReceivedMessageContext)}: {name} is missing although the sent message has it";
    }

    /// <summary>Every declared configuration property is read by a capability the contract names.</summary>
    public static IEnumerable<string> Configuration()
    {
        IEnumerable<Type> configs = typeof(AzureExt).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == typeof(StorageAccountConfig).Namespace && type.Name.EndsWith("Config", StringComparison.Ordinal))
            .OrderBy(type => type.Name, StringComparer.Ordinal);

        foreach (Type config in configs)
        {
            IReadOnlyDictionary<string, string> readers = ResourceContract.ConfigReaders.TryGetValue(config, out IReadOnlyDictionary<string, string>? declared) ? declared : new Dictionary<string, string>();
            foreach (PropertyInfo property in config.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.SetMethod is { IsPublic: true }).OrderBy(property => property.Name, StringComparer.Ordinal))
            {
                if (!readers.ContainsKey(property.Name))
                    yield return $"{config.Name}.{property.Name}: nothing in the contract reads it";
            }
        }
    }

    /// <summary>A generic result type is matched by its definition, so <c>Appeared&lt;T&gt;</c> counts once whatever T is.</summary>
    private static Type OpenType(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;

    /// <summary>The parameters after the resource identifier: the keys, paths and queries a caller supplies.</summary>
    private static IEnumerable<ParameterInfo> Keys(MethodInfo method) =>
        method.GetParameters().SkipWhile(parameter => !AzureSurface.IsResourceIdentifier(parameter.ParameterType)).Skip(1);
}
