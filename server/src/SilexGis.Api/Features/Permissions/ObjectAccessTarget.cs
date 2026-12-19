// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Features.Permissions;

/// <summary>
/// What the per-object rule routes can name: a feature, a record kept in the attachments'
/// vocabulary, or a linked repository.
/// </summary>
/// <remarks>
/// A linked repository is a kind of its own here rather than another value of
/// <see cref="AttachedEntityType"/>. That enum is the stored vocabulary of attachments, comments,
/// tags and notifications; a value in it would make a linked repository a possible target of each
/// of those, in every exhaustive switch and in the database, when all it needs is to be granted.
/// </remarks>
internal abstract record ObjectAccessTarget(Guid Id)
{
    /// <summary>A feature of any kind; its rules are anchored by the feature key.</summary>
    public sealed record Feature(Guid Id) : ObjectAccessTarget(Id);

    /// <summary>A record named in the attachments' vocabulary; its rules are anchored by id.</summary>
    public sealed record Attached(AttachedEntityType Type, Guid Id) : ObjectAccessTarget(Id);

    /// <summary>A repository linked to a cave; its rules are anchored by id.</summary>
    public sealed record PipelineProject(Guid Id) : ObjectAccessTarget(Id);
}
