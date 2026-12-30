// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace SilexGis.Api.Common;

/// <summary>
/// The words one parameter of a route takes, put on the route as metadata for a parameter that is
/// a plain string to the framework because its words are not the names of one enumeration.
/// </summary>
public sealed record ParameterWords(string Parameter, IReadOnlyList<string> Words);

/// <summary>
/// Publishes <see cref="ParameterWords"/> as the values of the parameter. Without it a generated
/// client is told "any string", and one that keeps its own list of the words has no way to notice
/// that the server's has grown. It is a description only: a word is still read whatever its case.
/// </summary>
public sealed class ParameterWordsTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        foreach (var words in context.Description.ActionDescriptor.EndpointMetadata.OfType<ParameterWords>())
        {
            var parameter = operation.Parameters?.SingleOrDefault(p => p.Name == words.Parameter)
                ?? throw new InvalidOperationException(
                    $"{context.Description.RelativePath} lists the words of '{words.Parameter}', a parameter it does not have.");
            if (parameter.Schema is OpenApiSchema schema)
            {
                schema.Enum = [.. words.Words.Select(word => JsonValue.Create(word))];
            }
        }

        return Task.CompletedTask;
    }
}
