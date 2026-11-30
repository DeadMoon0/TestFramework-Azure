using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using TestFramework.Azure.Builder.FunctionAppBuilder;
using TestFramework.Azure.Builder.FunctionAppBuilder.Http;
using TestFramework.Azure.FunctionApp.TriggerConfigs;
using TestFramework.Core.Exceptions;
using TestFramework.Core.Steps;
using TestFramework.Core.Variables;
using Xunit;

namespace TestFramework.Azure.Tests;

/// <summary>
/// The Function App request and routing are composed from their parts as Core transforms; they resolve to what the
/// hand-written references did.
/// </summary>
public sealed class ComposedFunctionAppReferenceTests
{
    private static VariableStore Store(params (string Name, object? Value)[] variables)
    {
        VariableStore store = RunContext.Detached(new ServiceCollection().BuildServiceProvider()).Variables;
        foreach ((string name, object? value) in variables)
            store.SetVariable(name, value);
        return store;
    }

    [Fact]
    public async System.Threading.Tasks.Task ARequestResolvesItsBodyAndEveryHeaderFromTheirVariables()
    {
        FunctionAppHttpRequestBuilderState state = new();
        state.SetBody(Var.Ref<string>("body"));
        state.AddHeader(Var.Const("x-id"), Var.Ref<string>("id"));
        state.AddHeader(Var.Const("x-tags"), Var.Const<string[]>(["a", "b"]));
        state.AddHeaders(Var.Ref<Dictionary<string, string>>("extra"));

        CommonHttpRequest request = state.BuildVariable().GetRequiredValue(
            Store(("body", "{}"), ("id", "42"), ("extra", new Dictionary<string, string> { ["x-extra"] = "yes" })));

        IReadOnlyDictionary<string, string[]> headers = request.ReadHeaders();
        Assert.Equal("{}", await request.Content!.ReadAsStringAsync());
        Assert.Equal(["42"], headers["x-id"]);
        Assert.Equal(["a, b"], headers["x-tags"]); // a repeated header reads as one comma-joined value
        Assert.Equal(["yes"], headers["x-extra"]);
    }

    [Fact]
    public void ABytesBodyIsSentAsBytes()
    {
        FunctionAppHttpRequestBuilderState state = new();
        state.SetBody(Var.Const<byte[]>([1, 2]));

        Assert.IsType<ByteArrayContent>(state.BuildVariable().GetRequiredValue(Store()).Content);
    }

    [Fact]
    public void AHeaderValueThatResolvesToNothingIsRefusedByName()
    {
        FunctionAppHttpRequestBuilderState state = new();
        state.AddHeader(Var.Const("x-id"), Var.Ref<string>("id"));

        VariableResolvedToNullException exception = Assert.Throws<VariableResolvedToNullException>(
            () => state.BuildVariable().GetValue(Store(("id", null))));

        Assert.Contains("'id'", exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionNameIsTrimmedAndReadRelativeToTheRoutePrefix()
    {
        TriggerHttpRouting routing = RemoteFunctionAppBuilder.DefaultFunctionRouting(Var.Ref<string>("fn"), Var.Ref<HttpMethod>("method"))
            .GetRequiredValue(Store(("fn", " /orders "), ("method", HttpMethod.Post)));

        Assert.Equal(new TriggerHttpRouting("orders", HttpMethod.Post), routing);
    }

    [Fact]
    public void AnEndpointPathIsTrimmed()
    {
        TriggerHttpRouting routing = RemoteFunctionAppBuilder.ComposedRouting(Var.Const(" api/orders "), Var.Const(HttpMethod.Get))
            .GetRequiredValue(Store());

        Assert.Equal(new TriggerHttpRouting("api/orders", HttpMethod.Get), routing);
    }

    [Fact]
    public void ABlankFunctionNameIsRefused()
    {
        Assert.Throws<FrameworkConfigurationException>(
            () => RemoteFunctionAppBuilder.DefaultFunctionRouting(Var.Const("  "), Var.Const(HttpMethod.Get)).GetValue(Store()));
    }
}
