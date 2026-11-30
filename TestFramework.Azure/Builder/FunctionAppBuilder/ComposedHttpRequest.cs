using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using TestFramework.Azure.FunctionApp.TriggerConfigs;
using TestFramework.Azure.Http;
using TestFramework.Core.Exceptions;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.Builder.FunctionAppBuilder;

/// <summary>
/// Composes a request from its body and header references as one Core transform, so the step that sends it
/// declares every variable the request reads and the run is planned with them.
/// </summary>
internal static class ComposedHttpRequest
{
    public static VariableReference<CommonHttpRequest> Compose(
        VariableReference<string>? bodyText,
        VariableReference<byte[]>? bodyBytes,
        IReadOnlyList<(VariableReference<string> key, VariableReference<string> value)> singleHeaders,
        IReadOnlyList<(VariableReference<string> key, VariableReference<string[]> values)> multiHeaders,
        IReadOnlyList<VariableReference<Dictionary<string, string>>> headersDicts,
        IReadOnlyList<VariableReference<Dictionary<string, string[]>>> headersDictMultis)
    {
        ReadList reads = new();
        Read<string>? text = bodyText is null ? null : reads.Add(bodyText);
        Read<byte[]>? bytes = bodyBytes is null ? null : reads.Add(bodyBytes);
        List<(Read<string> Key, Read<string> Value)> singles = [.. singleHeaders.Select(header => (reads.Add(header.key), reads.Add(header.value)))];
        List<(Read<string> Key, Read<string[]> Values)> multis = [.. multiHeaders.Select(header => (reads.Add(header.key), reads.Add(header.values)))];
        List<Read<Dictionary<string, string>>> dicts = [.. headersDicts.Select(reads.Add)];
        List<Read<Dictionary<string, string[]>>> dictMultis = [.. headersDictMultis.Select(reads.Add)];

        return Var.Const<object?>(null).Transform<CommonHttpRequest>(
            (_, values) =>
            {
                HttpContent? body = text is not null ? new StringContent(text.From(values))
                    : bytes is not null ? new ByteArrayContent(bytes.From(values))
                    : null;

                return HttpShaping.ComposeRequest(body, Headers(values, singles, multis, dicts, dictMultis));
            },
            [.. reads.References]);
    }

    private static IEnumerable<KeyValuePair<string, IEnumerable<string>>> Headers(
        object?[] values,
        List<(Read<string> Key, Read<string> Value)> singles,
        List<(Read<string> Key, Read<string[]> Values)> multis,
        List<Read<Dictionary<string, string>>> dicts,
        List<Read<Dictionary<string, string[]>>> dictMultis)
    {
        foreach (var (key, value) in singles)
            yield return new(key.From(values), [value.From(values)]);

        foreach (var (key, multiValues) in multis)
            yield return new(key.From(values), multiValues.From(values));

        foreach (var dict in dicts)
            foreach (var (key, value) in dict.From(values))
                yield return new(key, [value]);

        foreach (var dict in dictMultis)
            foreach (var (key, multiValues) in dict.From(values))
                yield return new(key, multiValues);
    }

    /// <summary>
    /// Hands out each reference's position among the transform's resolved values.
    /// </summary>
    private sealed class ReadList
    {
        public List<VariableReferenceGeneric> References { get; } = [];

        public Read<T> Add<T>(VariableReference<T> reference)
        {
            References.Add(reference);
            return new Read<T>(References.Count - 1, reference);
        }
    }

    /// <summary>
    /// One reference's resolved value, required to be present - what <c>GetRequiredValue</c> did before.
    /// </summary>
    private sealed record Read<T>(int Index, VariableReference<T> Source)
    {
        public T From(object?[] values)
            => values[Index] is { } value ? (T)value : throw new VariableResolvedToNullException(Source.Identifier?.Identifier ?? "ConstVariable", string.Empty);
    }
}
