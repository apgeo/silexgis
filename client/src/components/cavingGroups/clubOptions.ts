// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import type { CavingGroupInfo } from '../../api/hooks.ts';

interface ClubOption {
  value: string;
  label: string;
}

/** A plain option, or the options under one heading. */
export type ClubOptions = (ClubOption | { label: string; title: string; options: ClubOption[] })[];

/**
 * The clubs somebody may file a record under, the ones they belong to first.
 *
 * The server accepts a member's own clubs and refuses most others, so a plain list by name hid the
 * right answer among the wrong ones. The others stay on the list, under a heading that says what to
 * expect: an administrator, or somebody given rights at a club they are not a member of, files under
 * them too, and which clubs those are is decided by the server for each kind of record.
 */
export function clubOptions(
  groups: readonly Pick<CavingGroupInfo, 'id' | 'name' | 'isMember'>[] | undefined,
  t: TFunction,
): ClubOptions {
  const option = (group: { id: string; name: string }) => ({ value: group.id, label: group.name });
  const own = (groups ?? []).filter((group) => group.isMember).map(option);
  const others = (groups ?? []).filter((group) => !group.isMember).map(option);
  if (others.length === 0) {
    return own;
  }
  const under = (label: string, options: ClubOption[]) => ({ label, title: label, options });
  return [
    ...(own.length > 0 ? [under(t('cavingGroupPicker.own'), own)] : []),
    under(t('cavingGroupPicker.others'), others),
  ];
}
