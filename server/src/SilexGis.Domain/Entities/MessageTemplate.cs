// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Messaging;

namespace SilexGis.Domain.Entities;

/// <summary>
/// An operator's rewrite of one message in one language.
/// </summary>
/// <remarks>
/// <para>
/// Only edited templates are stored. A missing row means "use the wording shipped with the
/// product", which has two consequences worth keeping: an installation that never touches the
/// text picks up improvements to it on upgrade, and resetting a template to the default is a
/// delete rather than a copy of whatever the default happened to be when the row was written.
/// </para>
/// <para>
/// The row carries no channel. Which transport a message travels on is a property of the message
/// itself and is settled by the in-code catalogue, so storing a copy of it here could only ever
/// disagree with the contract — and nothing read it.
/// </para>
/// <para>
/// In the change history under its key and language rather than its number: the number is the
/// store's, and a rewrite removed and written again is the same message.
/// </para>
/// </remarks>
public class MessageTemplate : ITimestamped, IAuditable
{
    public string AuditId => $"{Key}:{Locale}";

    public long Id { get; set; }

    /// <summary>A key from <see cref="MessageTemplateCatalog"/>. Unique together with the locale.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Language of this wording — one of <see cref="MessageTemplateCatalog.Locales"/>.</summary>
    public string Locale { get; set; } = MessageTemplateCatalog.FallbackLocale;

    /// <summary>Null for SMS, which has no subject.</summary>
    public string? Subject { get; set; }

    public string Body { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
