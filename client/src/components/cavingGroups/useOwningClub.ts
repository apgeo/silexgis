// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { useCreateDoor, type AccessDomainName, type CreatableCavingGroup } from '../../api/hooks.ts';

/** Which caving group something about to be created has to belong to, and whether that is settled. */
export interface OwningClub {
  /** Whether the caller may create here at all, over the domain or through a group. */
  canCreate: boolean;
  /**
   * The caller's right comes only through their caving groups, so the server takes nothing from
   * them that names none. False for everybody else, for whom nothing is asked and nothing changes.
   */
  mustBind: boolean;
  /** The groups the server said it would accept, and no other. */
  groups: readonly CreatableCavingGroup[];
  /** The group to send: the only one there is, or the one chosen. Undefined when none is needed or none is chosen yet. */
  groupId: string | undefined;
  /** A group is needed and has not been chosen, or it is not known yet whether one is. */
  waiting: boolean;
  choose: (groupId: string) => void;
}

/**
 * The group a request has to name, given the one named so far.
 *
 * With one group there is nothing to choose. With several nothing is guessed between them: a guess
 * would file somebody's work under a club that has nothing to do with it. A group named earlier that
 * the server would no longer accept — a stored review of somebody who has since left the club — is
 * asked for again rather than sent to be refused.
 */
function settledGroup(groups: readonly CreatableCavingGroup[], named: string | null | undefined): string | undefined {
  if (groups.length === 1) {
    return groups[0].id;
  }
  return groups.find((group) => group.id === named)?.id;
}

/** The owning group of files about to be uploaded, chosen on the page that uploads them. */
export function useOwningClub(domain: AccessDomainName): OwningClub {
  const door = useCreateDoor(domain);
  const [chosen, setChosen] = useState<string>();
  const mustBind = !door.unbound && door.cavingGroups.length > 0;
  const groupId = mustBind ? settledGroup(door.cavingGroups, chosen) : undefined;
  return {
    canCreate: door.canCreate,
    mustBind,
    groups: door.cavingGroups,
    groupId,
    waiting: mustBind && groupId === undefined,
    choose: setChosen,
  };
}

/** The group a file was just uploaded into, handed to the review it opens through the navigation. */
export function uploadedInto(state: unknown): string | undefined {
  const named = (state as { uploadedInto?: unknown } | null)?.uploadedInto;
  return typeof named === 'string' ? named : undefined;
}

/**
 * The owning group of the trips an import creates, kept in the review's own options so that it is
 * stored with the review and sent with everything asked of it.
 *
 * `applies` is false while the import would create no trip — scans going onto one that exists —
 * and then nothing is asked. The options come back unchanged, the same object, for everybody who
 * need not name a group. `uploadedInto` is the group the reviewer just uploaded the file into, so
 * that they are not asked the same thing twice in a minute.
 */
export function useOwningClubOfTrips<T extends { cavingGroupId?: string | null }>(
  options: T,
  onChange: (options: T) => void,
  { applies = true, uploadedInto }: { applies?: boolean; uploadedInto?: string } = {},
): { club: OwningClub; options: T } {
  const door = useCreateDoor('tripLogs');
  const mustBind = applies && !door.unbound && door.cavingGroups.length > 0;
  const groupId = mustBind
    ? (settledGroup(door.cavingGroups, options.cavingGroupId) ?? settledGroup(door.cavingGroups, uploadedInto))
    : undefined;
  const bound = useMemo(
    () =>
      mustBind && (options.cavingGroupId ?? undefined) !== groupId
        ? { ...options, cavingGroupId: groupId ?? null }
        : options,
    [mustBind, groupId, options],
  );
  return {
    options: bound,
    club: {
      canCreate: door.canCreate,
      mustBind,
      groups: door.cavingGroups,
      groupId,
      waiting: applies && ((door.pending ?? false) || (mustBind && groupId === undefined)),
      choose: (chosen) => onChange({ ...options, cavingGroupId: chosen }),
    },
  };
}
