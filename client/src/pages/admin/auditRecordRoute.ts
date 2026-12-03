// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * The page an audit row's record opens on, from its kind and identifier, or null for a kind that
 * has no page of its own. The server names a row's record only for these kinds, and only when the
 * reader may read it, so a link is offered exactly where a name is.
 */
export function auditRecordRoute(entityType: string | null | undefined, entityId: string | null | undefined): string | null {
  if (!entityType || !entityId) {
    return null;
  }
  const id = encodeURIComponent(entityId);
  if (entityType === 'Feature:Cave') {
    return `/caves/${id}`;
  }
  if (entityType === 'Feature' || entityType.startsWith('Feature:')) {
    return `/features/${id}`;
  }
  switch (entityType) {
    case 'TripLog':
      return `/trip-logs/${id}`;
    case 'Expedition':
      return `/expeditions/${id}`;
    case 'Event':
      return `/events/${id}`;
    case 'Document':
      return `/documents/${id}`;
    default:
      return null;
  }
}
