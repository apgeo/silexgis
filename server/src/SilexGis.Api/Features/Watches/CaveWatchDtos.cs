// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Api.Features.Watches;

/// <summary>
/// Whether the caller watches the cave. The caller's own wish and nothing else: no count, no other
/// watcher, nothing of the cave.
/// </summary>
/// <param name="Watching">True when the caller asked to be told when the cave's map is updated.</param>
public sealed record CaveWatchDto(bool Watching);
