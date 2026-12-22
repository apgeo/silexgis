// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using FluentValidation;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A pipeline definition to check without building it.</summary>
/// <param name="Text">The text of a pipeline file, read exactly as a build reads the repository's file; or give <paramref name="Document"/>.</param>
/// <param name="Document">The definition as a JSON document of the file's schema; or give <paramref name="Text"/>.</param>
/// <param name="Draft">
/// A draft template's reference (<c>local/&lt;name&gt;@&lt;version&gt;</c>), for its author before it
/// is published: the definition is resolved with that draft standing under its own reference. Needs
/// the right to write templates.
/// </param>
/// <param name="ProjectId">
/// A linked repository the definition is meant for. For a caller who may change it, the answer also
/// advises of each outside address the definition names that would not be heard from it here.
/// </param>
public sealed record ValidatePipelineRequest(string? Text, JsonElement? Document, string? Draft, Guid? ProjectId = null);

/// <summary>Something wrong with a checked definition, at its place.</summary>
/// <remarks>
/// A build's problems carry no pointer: they are read where they stand in the repository's file. A
/// definition checked here may have been given as a document, which has no lines, so its problems
/// also say where by JSON pointer.
/// </remarks>
/// <param name="Code">A stable code; the client translates by it.</param>
/// <param name="Message">A sentence in English, written by SilexGIS, for a code the client has no words for.</param>
/// <param name="Line">The line in the text given, from 1; null when a document was given.</param>
/// <param name="Column">The column in the text given, from 1; null when a document was given.</param>
/// <param name="Pointer">A JSON pointer to the place in the definition, when there is one.</param>
public sealed record ValidatedProblemDto(string Code, string Message, int? Line, int? Column, string? Pointer);

/// <summary>One output of a resolved target.</summary>
/// <param name="Id">The id it is known by.</param>
/// <param name="Export">The export of the catalogue it is; null for a file the configuration's own exports write.</param>
/// <param name="FromThconfig">The file the configuration's own exports write, relative to the repository's root; null for an export of the catalogue.</param>
public sealed record ValidatedOutputDto(string Id, string? Export, string? FromThconfig);

/// <summary>One target of the definition, resolved.</summary>
/// <param name="Thconfig">The Therion configuration, relative to the repository's root, in normal form.</param>
/// <param name="Scale">The drawings' scale as 1 to this; null for the installation's default.</param>
/// <param name="Outputs">What Therion is asked to export; null for the installation's defaults.</param>
public sealed record ValidatedTargetDto(string Id, string Thconfig, int? Scale, IReadOnlyList<ValidatedOutputDto>? Outputs);

/// <summary>What checking a definition tells, before any build.</summary>
/// <param name="Valid">Whether a build would accept it.</param>
/// <param name="Problems">Why not, in file order, each where it is.</param>
/// <param name="Template">The template it resolved through, as name@version.</param>
/// <param name="TemplateState">That template's state: <c>published</c>, <c>retired</c>, or <c>draft</c> when a draft was tried.</param>
/// <param name="Targets">What it builds, resolved.</param>
/// <param name="Warnings">What is worth knowing and refuses nothing — always that the repository itself was not looked at.</param>
public sealed record ValidatePipelineResultDto(
    bool Valid,
    IReadOnlyList<ValidatedProblemDto> Problems,
    string? Template,
    string? TemplateState,
    IReadOnlyList<ValidatedTargetDto> Targets,
    IReadOnlyList<PipelineWarningDto> Warnings);

public sealed class ValidatePipelineRequestValidator : AbstractValidator<ValidatePipelineRequest>
{
    public static bool GivesDocument(ValidatePipelineRequest request) =>
        request.Document is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) };

    /// <summary>In how many ways the definition is given; exactly one is accepted.</summary>
    public static int WaysGiven(ValidatePipelineRequest request) => (request.Text is not null ? 1 : 0) + (GivesDocument(request) ? 1 : 0);

    public ValidatePipelineRequestValidator()
    {
        RuleFor(x => WaysGiven(x)).Equal(1)
            .OverridePropertyName("text")
            .WithMessage("Give the definition one way: the text of a pipeline file, or a document.");
        RuleFor(x => x.Text)
            .Must(t => Encoding.UTF8.GetByteCount(t!) <= PipelineFile.MaxBytes)
            .When(x => x.Text is not null)
            .WithMessage($"The text is larger than a pipeline file may be ({PipelineFile.MaxBytes} bytes).");
        RuleFor(x => x.Document)
            .Must(d => d!.Value.ValueKind == JsonValueKind.Object)
            .When(GivesDocument)
            .WithMessage("The document must be a JSON object.");
        RuleFor(x => x.Document)
            .Must(d => Encoding.UTF8.GetByteCount(d!.Value.GetRawText()) <= PipelineFile.MaxBytes)
            .When(GivesDocument)
            .WithMessage($"The document is larger than a pipeline file may be ({PipelineFile.MaxBytes} bytes).");
        RuleFor(x => x.Draft)
            .Must(d => PipelineTemplates.TryParseReference(d, out var name, out _)
                && PipelineTemplates.NamespaceOf(name) == PipelineTemplates.LocalNamespace)
            .When(x => x.Draft is not null)
            .WithMessage("Name the draft as local/<name>@<version>.");
    }
}
