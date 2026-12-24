// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build workers' messages against their schemas: the schemas are valid ones, every message of
/// every recorded conversation meets its own, and what is missing, out of bounds or — inside a
/// document of the step contract — unknown is refused.
/// </summary>
public sealed class WorkerProtocolSchemaTests
{
    public static TheoryData<string> Schemas() => [.. WorkerSchemas.All.Keys];

    public static TheoryData<string> Conversations() => [.. WorkerConversation.Names];

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Each_schema_is_a_valid_draft_2020_12_schema(string name)
    {
        using var schema = JsonDocument.Parse(WorkerSchemas.All[name]);

        MetaSchemas.Draft202012.Evaluate(schema.RootElement).IsValid.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Conversations))]
    public void Every_message_of_a_recorded_conversation_meets_its_schema(string name)
    {
        var conversation = WorkerConversation.Read(name);

        conversation.Exchanges.ShouldNotBeEmpty();
        foreach (var exchange in conversation.Exchanges)
        {
            if (exchange.Request.Body is { } sent)
            {
                Problems(exchange.Request.Schema.ShouldNotBeNull(exchange.What), sent).ShouldBeEmpty(exchange.What);
            }

            if (exchange.Answer?.Body is { } answered)
            {
                Problems(exchange.Answer.Schema.ShouldNotBeNull(exchange.What), answered).ShouldBeEmpty(exchange.What);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Conversations))]
    public void What_a_conversation_carries_of_the_step_contract_meets_the_contracts_schemas(string name)
    {
        foreach (var exchange in WorkerConversation.Read(name).Exchanges)
        {
            if (exchange.Answer?.Body is { } answer && answer.TryGetProperty("task", out var task))
            {
                var type = PipelineSteps.Find(task.GetProperty("stepType").GetString()!).ShouldNotBeNull();
                PipelineSchemaValidation.Validate(type.ParameterSchemaJson, task.GetProperty("request").GetProperty("parameters")).ShouldBeEmpty();
            }

            if (exchange.Request.Schema == "complete")
            {
                PipelineSchemaValidation.Validate(PipelineSchemas.StepResultV1, exchange.Request.Body!.Value.GetProperty("result")).ShouldBeEmpty();
                PipelineSchemaValidation.Validate(PipelineSchemas.StepResourcesV1, exchange.Request.Body!.Value.GetProperty("resources")).ShouldBeEmpty();
            }
        }
    }

    [Fact]
    public void A_conversation_is_read_with_another_tasks_ids_and_secrets()
    {
        var task = Guid.NewGuid().ToString();
        var read = WorkerConversation.Read("complete", new Dictionary<string, string> { ["task"] = task, ["lease"] = new string('b', 43) });

        read.Exchanges.Where(e => e.Request.Lease is not null).ShouldAllBe(e =>
            e.Request.Path.StartsWith($"/tasks/{task}/") && e.Request.Lease == new string('b', 43));
        Every_message_of_a_recorded_conversation_meets_its_schema("complete");
    }

    [Theory]
    [MemberData(nameof(Schemas))]
    public void An_envelope_with_a_member_nobody_knows_is_taken_and_one_without_its_protocol_is_not(string name)
    {
        var message = Recorded(name);
        message["somethingNew"] = new JsonObject { ["a"] = 1 };
        Problems(name, message).ShouldBeEmpty();

        message.Remove("protocol");
        Problems(name, message).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_request_with_a_member_the_contract_does_not_have_is_refused_inside_a_task()
    {
        var message = Recorded("claim-answer");
        message["task"]!["request"]!["somethingNew"] = true;

        Problems("claim-answer", message).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("hello", "protocol", "0")]
    [InlineData("hello", "software", "\"\"")]
    [InlineData("hello", "capabilities", "[\"Therion\"]")]
    [InlineData("hello", "steps", "[{\"type\":\"therion.compile\",\"timeoutSeconds\":10}]")]
    [InlineData("hello", "steps", "[{\"type\":\"therion.compile@4\",\"timeoutSeconds\":0}]")]
    [InlineData("hello", "runner", "{\"confined\":true}")]
    [InlineData("hello", "freeDiskBytes", "-1")]
    [InlineData("claim", "waitSeconds", "61")]
    [InlineData("heartbeat", "phase", "\"resting\"")]
    [InlineData("heartbeat", "progress", "{\"fraction\":1.5}")]
    [InlineData("heartbeat", "log", "{\"offset\":-1,\"parts\":[{\"stream\":\"tool\",\"text\":\"a\"}]}")]
    [InlineData("heartbeat", "log", "{\"offset\":0,\"parts\":[{\"stream\":\"other\",\"text\":\"a\"}]}")]
    [InlineData("heartbeat", "log", "{\"offset\":0,\"parts\":[]}")]
    [InlineData("complete", "exitCode", "2147483648")]
    [InlineData("complete", "wallSeconds", "-1")]
    [InlineData("complete", "result", "\"done\"")]
    [InlineData("fail", "reason", "\"tired\"")]
    public void A_member_outside_its_bounds_is_refused(string name, string member, string value)
    {
        var message = Recorded(name);
        Problems(name, message).ShouldBeEmpty();
        message[member] = JsonNode.Parse(value);

        Problems(name, message).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_failures_words_are_bounded()
    {
        var message = Recorded("fail");
        message["message"] = new string('a', 2000);
        Problems("fail", message).ShouldBeEmpty();
        message["message"] = new string('a', 2001);
        Problems("fail", message).ShouldNotBeEmpty();
    }

    /// <summary>A valid message of a schema: the first recorded one, or one made here for those no conversation has.</summary>
    private static JsonObject Recorded(string schema)
    {
        object? made = schema switch
        {
            "fail" => new WorkerFail(1, WorkerProtocol.FailTransient, PipelineFailureSentences.CompilerBusy, "busy"),
            "waiting-answer" => new WorkerWaitingAnswer(1, [new WorkerWaiting("therion", 2)]),
            _ => null,
        };
        if (made is not null)
        {
            return JsonNode.Parse(WorkerProtocol.ToJson(made))!.AsObject();
        }

        var messages = WorkerConversation.Names.SelectMany(n => WorkerConversation.Read(n).Exchanges)
            .SelectMany(e => new[] { (e.Request.Schema, e.Request.Body), (e.Answer?.Schema, e.Answer?.Body) });
        return JsonNode.Parse(messages.First(m => m.Schema == schema).Body!.Value.GetRawText())!.AsObject();
    }

    private static IReadOnlyList<string> Problems(string schema, JsonElement message) =>
        PipelineSchemaValidation.Validate(WorkerSchemas.All[schema], message);

    private static IReadOnlyList<string> Problems(string schema, JsonObject message)
    {
        using var document = JsonDocument.Parse(message.ToJsonString());
        return Problems(schema, document.RootElement);
    }
}
