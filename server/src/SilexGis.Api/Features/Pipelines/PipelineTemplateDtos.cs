// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A version of a template, as a list of them shows it.</summary>
/// <param name="Reference">name@version, as a definition's <c>extends</c> names it.</param>
/// <param name="Name">namespace/name: <c>silexgis/…</c> for those shipped with SilexGIS, <c>local/…</c> for the installation's own.</param>
/// <param name="BuiltIn">Shipped with SilexGIS: the same on every installation, never edited; copy it to change it.</param>
/// <param name="CopiedFrom">The reference it was copied from, when it was.</param>
/// <param name="UsedByLinks">How many linked repositories the caller could open take their sections from it; only for those who may write templates.</param>
/// <param name="UsedByOthers">Whether repositories the caller could not open take them too, never how many; only for those who may write templates.</param>
public sealed record PipelineTemplateSummaryDto(
    string Reference,
    string Name,
    int Version,
    string Kind,
    string Title,
    string? Description,
    PipelineTemplateState State,
    bool BuiltIn,
    string? CopiedFrom,
    int? UsedByLinks,
    bool? UsedByOthers);

/// <summary>A version of a template, whole.</summary>
/// <param name="Inputs">The JSON Schema of the inputs it takes, held to what the form can draw.</param>
/// <param name="Body">The settings' sections, with <c>{ "$input": "name" }</c> where an input's value goes.</param>
/// <param name="Example">Inputs it was checked with when it was saved.</param>
/// <param name="UsedByLinks">How many linked repositories the caller could open take their sections from it; only for those who may write templates.</param>
/// <param name="UsedByOthers">Whether repositories the caller could not open take them too, never how many; only for those who may write templates.</param>
public sealed record PipelineTemplateDto(
    string Reference,
    string Name,
    int Version,
    string Kind,
    string Title,
    string? Description,
    JsonElement Inputs,
    JsonElement Body,
    JsonElement? Example,
    PipelineTemplateState State,
    bool BuiltIn,
    string? CopiedFrom,
    int? UsedByLinks,
    bool? UsedByOthers,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? RetiredAt);

/// <summary>A new template of the installation's, as version 1, a draft.</summary>
/// <param name="Name">Its name, <c>local/&lt;name&gt;</c>.</param>
/// <param name="CopyFrom">A published, retired or shipped version to start from, as name@version; or give <paramref name="Document"/>.</param>
/// <param name="Document">A template's document, as Download gives it; its name and version are replaced by the new ones.</param>
public sealed record CreatePipelineTemplateRequest(string Name, string? CopyFrom, JsonElement? Document);

/// <summary>A draft's new content, written whole.</summary>
public sealed record UpdatePipelineTemplateRequest(
    string Title, string? Description, JsonElement Inputs, JsonElement Body, JsonElement Example);

/// <summary>Retires a published version, or brings a retired one back.</summary>
public sealed record RetirePipelineTemplateRequest(bool? Retired);

/// <summary>The caps on an installation's templates; constants, stated in the user guide.</summary>
public static class PipelineTemplateLimits
{
    /// <summary>The largest document of a version, in bytes.</summary>
    public const int MaxDocumentBytes = 65_536;

    /// <summary>The most names an installation keeps.</summary>
    public const int MaxNames = 200;

    public static bool IsObject(JsonElement? element) => element is { ValueKind: JsonValueKind.Object };

    public static int Bytes(JsonElement? element) =>
        element is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } value ? Encoding.UTF8.GetByteCount(value.GetRawText()) : 0;
}

public sealed class CreatePipelineTemplateRequestValidator : AbstractValidator<CreatePipelineTemplateRequest>
{
    public CreatePipelineTemplateRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PipelineTemplateConfiguration.NameLength)
            .Must(n => PipelineTemplates.IsName(n)
                && PipelineTemplates.NamespaceOf(n!) is PipelineTemplates.LocalNamespace or PipelineTemplates.BuiltInNamespace)
            .WithMessage("A template's name is local/ and a name of lower-case letters, digits and dashes, starting with a letter.");
        RuleFor(x => x).Must(x => (x.CopyFrom is null) != (x.Document is null))
            .OverridePropertyName("copyFrom")
            .WithMessage("Give one of a version to copy and a document.");
        RuleFor(x => x.CopyFrom).Must(r => PipelineTemplates.TryParseReference(r, out _, out _))
            .When(x => x.CopyFrom is not null)
            .WithMessage("Name the version to copy as name@version.");
        RuleFor(x => x.Document).Must(PipelineTemplateLimits.IsObject)
            .When(x => x.Document is not null)
            .WithMessage("The document must be a JSON object.");
        RuleFor(x => x.Document).Must(d => PipelineTemplateLimits.Bytes(d) <= PipelineTemplateLimits.MaxDocumentBytes)
            .When(x => x.Document is not null)
            .WithMessage($"A template's document is at most {PipelineTemplateLimits.MaxDocumentBytes} bytes.");
    }
}

public sealed class UpdatePipelineTemplateRequestValidator : AbstractValidator<UpdatePipelineTemplateRequest>
{
    public UpdatePipelineTemplateRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(PipelineTemplateConfiguration.TitleLength)
            .Must(t => t is null || !t.Any(char.IsControl)).WithMessage("The title holds a control character.");
        RuleFor(x => x.Description).MaximumLength(PipelineTemplateConfiguration.DescriptionLength);
        RuleFor(x => x.Inputs).Must(e => PipelineTemplateLimits.IsObject(e)).WithMessage("The inputs must be a JSON object.");
        RuleFor(x => x.Body).Must(e => PipelineTemplateLimits.IsObject(e)).WithMessage("The body must be a JSON object.");
        RuleFor(x => x.Example).Must(e => PipelineTemplateLimits.IsObject(e)).WithMessage("The example must be a JSON object.");
        RuleFor(x => x)
            .Must(x => PipelineTemplateLimits.Bytes(x.Inputs) + PipelineTemplateLimits.Bytes(x.Body) + PipelineTemplateLimits.Bytes(x.Example)
                + Encoding.UTF8.GetByteCount(x.Title ?? "") + Encoding.UTF8.GetByteCount(x.Description ?? "") <= PipelineTemplateLimits.MaxDocumentBytes)
            .OverridePropertyName("body")
            .WithMessage($"A template's document is at most {PipelineTemplateLimits.MaxDocumentBytes} bytes.");
    }
}

public sealed class RetirePipelineTemplateRequestValidator : AbstractValidator<RetirePipelineTemplateRequest>
{
    public RetirePipelineTemplateRequestValidator()
    {
        RuleFor(x => x.Retired).NotNull();
    }
}
