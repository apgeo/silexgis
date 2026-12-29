// SPDX-License-Identifier: AGPL-3.0-or-later
import type { JoinFinding, PipelineJoin } from '../../../api/hooks.ts';

/** Whether a finding holds the files up. Both levels but the note do; the second only while no place is chosen by hand. */
export const stops = (finding: JoinFinding) => finding.level !== 'note';

/** The code of the finding that the files place a cave: said again where they are taken. */
export const POSITION_CODE = 'join.position_in_files';

/** The sentences about one field of the request, joined; undefined when nothing stops there. */
export function fieldFindings(join: PipelineJoin, matches: (field: string) => boolean, say: (finding: JoinFinding) => string): string | undefined {
  const found = (join.checkCurrent ? (join.check?.findings ?? []) : []).filter((f) => stops(f) && f.field != null && matches(f.field));
  return found.length === 0 ? undefined : found.map(say).join(' ');
}
