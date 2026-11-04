using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TestFramework.Azure.Configuration;
using TestFramework.Azure.Extensions;

namespace TestFramework.Azure.Tests.ResourceStandard;

/// <summary>
/// The package's public test-authoring surface, read by reflection and keyed the way the contract names it:
/// <c>AzureExt.Group.Member</c> for the facade, <c>run.X</c> and <c>handle.X</c> for the artifact extensions.
/// </summary>
internal sealed class AzureSurface
{
    private const string IdentifierNamespace = "TestFramework.Azure.Identifier";

    private AzureSurface(IReadOnlyDictionary<string, IReadOnlyList<MethodInfo>> members)
    {
        Members = members;
    }

    public IReadOnlyDictionary<string, IReadOnlyList<MethodInfo>> Members { get; }

    public static AzureSurface Read()
    {
        Dictionary<string, List<MethodInfo>> members = [];

        foreach (PropertyInfo root in typeof(AzureExt).GetProperties(BindingFlags.Public | BindingFlags.Static))
            ReadFacade($"{nameof(AzureExt)}.{root.Name}", root.PropertyType, members);

        foreach (MethodInfo extension in typeof(AzureArtifactExtension).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Add(members, $"{ExtensionPrefix(extension)}.{extension.Name}", extension);

        foreach (MethodInfo extension in typeof(AzureAppConfig).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Add(members, $"{ExtensionPrefix(extension)}.{extension.Name}", extension);

        return new AzureSurface(members.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<MethodInfo>)pair.Value));
    }

    public IReadOnlyList<MethodInfo> Overloads(string path) => Members.TryGetValue(path, out IReadOnlyList<MethodInfo>? found) ? found : [];

    /// <summary>The value accessors that exist for one artifact data type.</summary>
    public IReadOnlyList<MethodInfo> HandleOverloads(string name, Type artifactData) =>
        [.. Overloads($"handle.{name}").Where(method => WrapsData(method.GetParameters()[0].ParameterType, artifactData))];

    public static bool IsResourceIdentifier(Type type) => type.Namespace == IdentifierNamespace;

    public static bool IsRunValue(Type type)
    {
        Type element = type.IsArray ? type.GetElementType()! : type;
        for (Type? current = element; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition().Name == "VariableReference`1")
                return true;
        }

        return false;
    }

    private static void ReadFacade(string path, Type facade, Dictionary<string, List<MethodInfo>> members)
    {
        foreach (MethodInfo method in facade.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(method => !method.IsSpecialName))
            Add(members, $"{path}.{method.Name}", method);

        foreach (PropertyInfo group in facade.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            ReadFacade($"{path}.{group.Name}", group.PropertyType, members);
    }

    private static void Add(Dictionary<string, List<MethodInfo>> members, string path, MethodInfo method)
    {
        if (!members.TryGetValue(path, out List<MethodInfo>? overloads))
            members[path] = overloads = [];

        overloads.Add(method);
    }

    private static string ExtensionPrefix(MethodInfo extension)
    {
        Type receiver = extension.GetParameters()[0].ParameterType;
        return receiver.Name switch
        {
            "ITimelineRunBuilder" or "IRunView" => "run",
            "ArtifactStore" => "store",
            "ArtifactSet" => "set",
            "AppConfigMapBuilder" => "map",
            _ when receiver.IsGenericType && receiver.GetGenericTypeDefinition().Name == "ArtifactHandle`1" => "handle",
            _ => receiver.Name,
        };
    }

    private static bool WrapsData(Type handle, Type artifactData)
    {
        if (!handle.IsGenericType || handle.GetGenericTypeDefinition().Name != "ArtifactHandle`1")
            return false;

        Type wrapped = handle.GetGenericArguments()[0];
        return wrapped == artifactData || (wrapped.IsGenericType && wrapped.GetGenericTypeDefinition() == artifactData);
    }
}
