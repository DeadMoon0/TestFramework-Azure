using System;
using System.Net.Http;
using TestFramework.Azure.Builder.FunctionAppBuilder.Http;
using TestFramework.Azure.Builder.FunctionAppBuilder.Http.Stages;
using TestFramework.Azure.FunctionApp.Trigger;
using TestFramework.Azure.FunctionApp.TriggerConfigs;
using TestFramework.Azure.Identifier;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.Builder.FunctionAppBuilder;

internal sealed class RemoteFunctionAppBuilder(FunctionAppIdentifier appIdentifier) : IFunctionAppHttpConnectionStage
{
    public IFunctionAppHttpPayloadStage SelectEndpoint(VariableReference<string> subPath, VariableReference<HttpMethod> method) =>
        Payload(ComposedRouting(subPath, method));

    public IFunctionAppHttpPayloadStage SelectFunction(string functionName, HttpMethod method)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        return SelectFunction(Var.Const(functionName), Var.Const(method));
    }

    public IFunctionAppHttpPayloadStage SelectFunction(VariableReference<string> functionName, VariableReference<HttpMethod> method) =>
        Payload(DefaultFunctionRouting(functionName, method));

    // The payload stage exists only once an endpoint is chosen, so a call without one does not compile.
    private FunctionAppHttpPayloadBuilder Payload(VariableReference<TriggerHttpRouting> routing) =>
        new(request => new HttpRemoteFunctionAppTrigger(appIdentifier, routing, request));

    // Each routing is one Core transform with the method as its dependency, so the trigger declares both variables.
    internal static VariableReference<TriggerHttpRouting> ComposedRouting(VariableReference<string> path, VariableReference<HttpMethod> method) =>
        path.Transform<TriggerHttpRouting>(
            (resolvedPath, resolved) =>
            {
                if (string.IsNullOrWhiteSpace(resolvedPath))
                    throw new TestFramework.Core.Exceptions.FrameworkConfigurationException("Function App endpoint path cannot be blank.");

                return new TriggerHttpRouting(resolvedPath.Trim(), RequiredMethod(resolved[0], method));
            },
            method);

    internal static VariableReference<TriggerHttpRouting> DefaultFunctionRouting(VariableReference<string> functionName, VariableReference<HttpMethod> method) =>
        functionName.Transform<TriggerHttpRouting>(
            (resolvedFunctionName, resolved) =>
            {
                if (string.IsNullOrWhiteSpace(resolvedFunctionName))
                    throw new TestFramework.Core.Exceptions.FrameworkConfigurationException("Function App function name cannot be blank.");

                // Relative to the host route prefix, which HttpRemoteFunctionAppTrigger applies from
                // FunctionAppConfig.RoutePrefix.
                string normalized = resolvedFunctionName.Trim().TrimStart('/');
                return new TriggerHttpRouting(normalized, RequiredMethod(resolved[0], method));
            },
            method);

    private static HttpMethod RequiredMethod(object? resolved, VariableReference<HttpMethod> method) =>
        resolved as HttpMethod ?? throw new TestFramework.Core.Exceptions.VariableResolvedToNullException(method.Identifier?.Identifier ?? "ConstVariable", string.Empty);
}
