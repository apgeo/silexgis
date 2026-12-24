// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Features.PipelineWorkers;

/// <summary>
/// What every route a build worker calls asks first, in this order: whether workers are switched on
/// at all, whose token the call carries, and then the body — how large it is, whether it is JSON,
/// and which protocol it is in.
/// </summary>
/// <remarks>
/// <para>
/// The order is the point. With workers switched off nothing is said about any token, and without a
/// token that is known nothing is said about any message. A token unknown, withdrawn, malformed and
/// of another kind — a render node's, an account's — are one answer. The protocol is asked before
/// the message is held to its schema, because the schema is this server's: a worker of a protocol
/// it does not speak is told so, not that its message is wrong.
/// </para>
/// <para>
/// A handler behind it reads its caller with <see cref="WorkerOf"/>.
/// </para>
/// </remarks>
internal sealed class WorkerGate(IOptions<PipelineWorkerOptions> options, int maxMessageBytes) : IEndpointFilter
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The worker whose token the request carries.</summary>
    public static PipelineWorker WorkerOf(HttpContext http) =>
        http.Features.Get<PipelineWorker>() ?? throw new InvalidOperationException("The route does not stand behind the workers' gate.");

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!options.Value.Enabled)
        {
            return ApiProblems.NotFound(WorkerProtocol.Disabled);
        }

        var registry = http.RequestServices.GetRequiredService<WorkerRegistry>();
        if (await registry.AuthenticateAsync(AccessKeySchemes.BearerValue(http.Request), http.RequestAborted) is not { } worker)
        {
            return TypedResults.Problem(
                detail: "This route needs the token of a build worker, as 'Authorization: Bearer <token>'.",
                statusCode: StatusCodes.Status401Unauthorized,
                extensions: new Dictionary<string, object?> { ["code"] = WorkerProtocol.Unauthorized });
        }

        http.Features.Set(worker);
        return context.Arguments.OfType<IWorkerMessage>().FirstOrDefault() is { } message
            && await RefuseAsync(http, message) is { } refused
                ? refused
                : await next(context);
    }

    private async Task<ProblemHttpResult?> RefuseAsync(HttpContext http, IWorkerMessage message)
    {
        if (await ReadAsync(http) is not { } text)
        {
            return ApiProblems.BadRequest(
                WorkerProtocol.InvalidMessage, $"The message is not UTF-8 text of at most {maxMessageBytes} bytes.");
        }

        if (!message.Take(text))
        {
            return ApiProblems.BadRequest(WorkerProtocol.InvalidMessage, "The message is not a JSON object.");
        }

        return message.Protocol is { } protocol && !WorkerProtocol.Speaks(protocol)
            ? TypedResults.Problem(
                detail: $"This server speaks protocol {WorkerProtocol.MinVersion} to {WorkerProtocol.Version}.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = WorkerProtocol.ProtocolUnsupported,
                    ["protocolMin"] = WorkerProtocol.MinVersion,
                    ["protocolMax"] = WorkerProtocol.Version,
                })
            : null;
    }

    /// <summary>The body as text; null when it is too long, whatever length it claimed, or not UTF-8.</summary>
    private async Task<string?> ReadAsync(HttpContext http)
    {
        if (http.Request.ContentLength > maxMessageBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            if (body.Length + read > maxMessageBytes)
            {
                return null;
            }

            body.Write(buffer, 0, read);
        }

        try
        {
            return StrictUtf8.GetString(body.GetBuffer(), 0, (int)body.Length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}

internal static class WorkerGateExtensions
{
    /// <summary>
    /// Puts a route behind the workers' gate. A route with a message says so after this, with
    /// <see cref="WithWorkerMessage{T}"/>, so that nothing is said of the message before the gate.
    /// </summary>
    public static RouteHandlerBuilder BehindWorkerGate(
        this RouteHandlerBuilder route, int maxMessageBytes = WorkerProtocol.MaxMessageBytes) =>
        route
            .AddEndpointFilterFactory((_, next) => context => new WorkerGate(
                context.HttpContext.RequestServices.GetRequiredService<IOptions<PipelineWorkerOptions>>(), maxMessageBytes).InvokeAsync(context, next))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    /// <summary>The route reads a message of the protocol, held to its schema by the message's validator.</summary>
    public static RouteHandlerBuilder WithWorkerMessage<T>(this RouteHandlerBuilder route)
        where T : class =>
        route.Accepts<WorkerMessage<T>>("application/json").WithValidation<WorkerMessage<T>>();
}
