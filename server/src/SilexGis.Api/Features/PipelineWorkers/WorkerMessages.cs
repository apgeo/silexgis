// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using SilexGis.Api.Common;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Features.PipelineWorkers;

/// <summary>A message body the gate of the workers' routes reads, once it knows whose call it is.</summary>
internal interface IWorkerMessage
{
    /// <summary>Takes the body's text; false when it is not a JSON object, or gives a name twice at any depth.</summary>
    bool Take(string text);

    /// <summary>The protocol the message says it is in; null when it says none that is a number.</summary>
    int? Protocol { get; }
}

/// <summary>
/// A message of the build workers' protocol, as its schema describes it.
/// </summary>
/// <remarks>
/// Not bound by the framework: that reads a body before any filter runs, and would answer a machine
/// with no token, or a server with workers switched off, about the shape of what it sent. Binding
/// makes an empty message; the gate (<see cref="WorkerGate"/>) fills it, and the validation filter
/// after it checks it against the protocol's schema. <see cref="Value"/> is what the handler reads.
/// </remarks>
/// <typeparam name="T">The message's record.</typeparam>
public sealed class WorkerMessage<T> : IWorkerMessage
    where T : class
{
    private JsonElement? json;
    private T? value;

    /// <summary>The message. Only read behind the validation filter, which passes nothing that has none.</summary>
    [JsonIgnore]
    public T Value => value ?? throw new InvalidOperationException("The message was not checked.");

    int? IWorkerMessage.Protocol =>
        json is { } message && message.TryGetProperty("protocol", out var protocol)
        && protocol.ValueKind == JsonValueKind.Number && protocol.TryGetInt32(out var number) ? number : null;

    bool IWorkerMessage.Take(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, WorkerProtocol.DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            json = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return false;
        }

        value = WorkerProtocol.Parse<T>(text);
        return true;
    }

    /// <summary>What is wrong with the message against <paramref name="schema"/>; empty when it is one.</summary>
    internal IReadOnlyList<string> Problems(string schema)
    {
        if (json is not { } message)
        {
            return ["/: is not a JSON object"];
        }

        if (!IsStorable(message))
        {
            return ["/: holds text that is not text: a zero character, or half of one"];
        }

        var problems = PipelineSchemaValidation.Validate(schema, message);
        return problems.Count > 0 || value is not null ? problems : ["/: a number is not one of the kind asked for"];
    }

    /// <summary>
    /// Whether every string in the message is text a database column takes. JSON can spell a zero
    /// character, which PostgreSQL has no room for, and half of a surrogate pair, which is no
    /// character at all.
    /// </summary>
    private static bool IsStorable(JsonElement element)
    {
        try
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => !element.GetString()!.Contains('\0', StringComparison.Ordinal),
                JsonValueKind.Array => element.EnumerateArray().All(IsStorable),
                JsonValueKind.Object => element.EnumerateObject()
                    .All(p => !p.Name.Contains('\0', StringComparison.Ordinal) && IsStorable(p.Value)),
                _ => true,
            };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>An empty message, for the gate to fill.</summary>
    public static ValueTask<WorkerMessage<T>?> BindAsync(HttpContext context, ParameterInfo parameter) => new(new WorkerMessage<T>());
}

/// <summary>
/// The one rule of every message: it is what its schema says, whose bounds are stated there and
/// nowhere else.
/// </summary>
public abstract class WorkerMessageValidator<T> : AbstractValidator<WorkerMessage<T>>
    where T : class
{
    private const int ProblemsTold = 10;

    protected WorkerMessageValidator(string schema) =>
        RuleFor(m => m)
            .Must((_, message, context) =>
            {
                var problems = message.Problems(schema);
                if (problems.Count == 0)
                {
                    problems = Beyond(message.Value);
                }

                context.MessageFormatter.AppendArgument("Problems", string.Join("; ", problems.Take(ProblemsTold)));
                return problems.Count == 0;
            })
            .WithMessage("{Problems}")
            .WithProblemCode(WorkerProtocol.InvalidMessage)
            .OverridePropertyName("message");

    /// <summary>What is wrong with a message that meets its schema; nothing, unless a message says otherwise.</summary>
    protected virtual IReadOnlyList<string> Beyond(T message) => [];
}

/// <summary>A check-in, small enough to be kept.</summary>
public sealed class WorkerHelloValidator() : WorkerMessageValidator<WorkerAnnouncement>(WorkerSchemas.Hello)
{
    /// <summary>What is too large to be kept of an announcement; empty when it is not.</summary>
    internal static IReadOnlyList<string> TooLarge(WorkerAnnouncement announcement) =>
        Encoding.UTF8.GetByteCount(WorkerProtocol.ToJson(announcement)) > WorkerProtocol.MaxAnnouncementBytes
            ? [$"/: is more than the {WorkerProtocol.MaxAnnouncementBytes} bytes that are kept of an announcement"]
            : [];

    protected override IReadOnlyList<string> Beyond(WorkerAnnouncement message) => TooLarge(message);
}

/// <summary>A claim: an announcement, small enough to be kept, and how long to wait.</summary>
public sealed class WorkerClaimValidator() : WorkerMessageValidator<WorkerClaim>(WorkerSchemas.Claim)
{
    protected override IReadOnlyList<string> Beyond(WorkerClaim message) => WorkerHelloValidator.TooLarge(message.Announcement());
}

/// <summary>A sign of life, with no more of the log than one may carry.</summary>
public sealed class WorkerHeartbeatValidator() : WorkerMessageValidator<WorkerHeartbeat>(WorkerSchemas.Heartbeat)
{
    protected override IReadOnlyList<string> Beyond(WorkerHeartbeat message) =>
        message.Log is { } piece && piece.ByteCount > WorkerProtocol.MaxLogPieceBytes
            ? [$"/log: is more than {WorkerProtocol.MaxLogPieceBytes} bytes"]
            : [];
}

public sealed class WorkerCompleteValidator() : WorkerMessageValidator<WorkerComplete>(WorkerSchemas.Complete);

public sealed class WorkerFailValidator() : WorkerMessageValidator<WorkerFail>(WorkerSchemas.Fail);
