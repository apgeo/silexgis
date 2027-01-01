// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import type {
  CaveRecordChange,
  PipelineProject,
  PipelineSlot,
  PublishAction,
  PublishPowerAsked,
} from '../../api/hooks.ts';
import { publishCodeText } from './pipelineProblems.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

/** The four powers a publication may ask, in the order the dialogs list them. */
export const PUBLISH_POWERS = ['current-model', 'cave-record', 'new-map-sheet', 'new-vector-layer'] as const;

/**
 * The closed sets the publishing screens print through a key built from the value, each as the
 * server answers it: an action's outcome, a slot's role, a figure's agreement with the compiler's
 * declared one, a compared output's state, a publication's mode and status, and the link's mode.
 */
export const PUBLISH_OUTCOMES = ['create', 'update', 'unchanged', 'withheld', 'download'] as const;
export const SLOT_ROLES = ['model', 'document', 'map-sheet', 'vector-layer', 'download'] as const;
export const RECORD_AGREEMENTS = ['notDeclared', 'notComputed', 'agrees', 'disagrees'] as const;
export const COMPARE_STATES = ['onlyHere', 'onlyThere', 'equal', 'different'] as const;
export const PUBLICATION_MODES = ['manual', 'automatic'] as const;
export const PUBLICATION_STATUSES = ['applying', 'applied', 'failed'] as const;
export const PUBLISH_MODES = ['manual', 'afterApproval', 'everyBuild'] as const;
/** Where the settings form says an output is published; `default` leaves it to the output. */
export const PUBLISH_TO_CHOICES = ['default', 'none', 'survey-model', 'document', 'vector-layer', 'data'] as const;
export const RECORD_FIGURES = ['length', 'depth'] as const;

/** Whom a power takes from, from the least to the most worth saying. */
const TAKEN_FROM_WEIGHT: Record<string, number> = { nobody: 0, this: 1, repository: 2, person: 3 };

/**
 * The powers a preview asks, each once: the server lists a power once per output that asks it, and
 * refuses a request that agrees to more powers than there are. Of the repeats, the one that says the
 * most is kept — taken from a person before taken from another repository before taken from nobody —
 * and a power asked for a protected cave anywhere is asked for a protected cave.
 */
export function distinctPowers(asked: readonly PublishPowerAsked[]): PublishPowerAsked[] {
  const byName = new Map<string, PublishPowerAsked>();
  for (const power of asked) {
    const held = byName.get(power.name);
    if (!held) {
      byName.set(power.name, { ...power });
      continue;
    }
    const weight = (p: PublishPowerAsked) => TAKEN_FROM_WEIGHT[p.takenFrom ?? 'nobody'] ?? 0;
    byName.set(power.name, {
      ...(weight(power) > weight(held) ? power : held),
      caveProtected: held.caveProtected || power.caveProtected,
    });
  }
  const order = (name: string) => {
    const index = (PUBLISH_POWERS as readonly string[]).indexOf(name);
    return index < 0 ? PUBLISH_POWERS.length : index;
  };
  return [...byName.values()].sort((a, b) => order(a.name) - order(b.name));
}

/** The power's sentence in the publish dialog, and the line under it saying whom it takes from. */
export function powerTexts(power: PublishPowerAsked, t: Translate): { label: string; notes: string[] } {
  const notes: string[] = [];
  switch (power.name) {
    case 'current-model':
      if (power.takenFrom === 'person') {
        notes.push(t('pipelines.publish.power.currentModelFromPerson'));
      } else if (power.takenFrom === 'repository') {
        notes.push(
          power.repositoryName
            ? t('pipelines.publish.power.currentModelFromRepository', { name: power.repositoryName })
            : t('pipelines.publish.power.currentModelFromOtherRepository'),
        );
      }
      return { label: t('pipelines.publish.power.currentModel'), notes };
    case 'cave-record':
      if (power.takenFrom === 'person') {
        notes.push(t('pipelines.publish.power.recordWrittenByPerson'));
      } else if (power.takenFrom === 'repository') {
        notes.push(
          power.repositoryName
            ? t('pipelines.publish.power.recordWrittenByRepository', { name: power.repositoryName })
            : t('pipelines.publish.power.recordWrittenByOtherRepository'),
        );
      }
      if (power.caveProtected) {
        notes.push(t('pipelines.publish.power.caveRecordProtected'));
      }
      return { label: t('pipelines.publish.power.caveRecord'), notes };
    case 'new-map-sheet':
      return { label: t('pipelines.publish.power.newMapSheet'), notes: [t('pipelines.publish.sheetCost')] };
    case 'new-vector-layer':
      return { label: t('pipelines.publish.power.newVectorLayer'), notes };
    default:
      return { label: power.name, notes };
  }
}

/** Who will see a document, a map sheet or a layer that may draw a cave whose location is protected. */
function onlyForPlacersText(role: string, t: Translate): string {
  switch (role) {
    case 'document':
      return t('pipelines.publish.onlyForPlacersDocument');
    case 'map-sheet':
      return t('pipelines.publish.onlyForPlacersSheet');
    default:
      return t('pipelines.publish.onlyForPlacers');
  }
}

/**
 * The lines under one output of a preview or a result: why it is withheld, that it was changed by
 * hand, and what tending its thing did. A withheld output always says why — nothing is hidden.
 */
export function actionNotes(action: PublishAction, t: Translate): string[] {
  const lines: string[] = [];
  if (action.outcome === 'withheld') {
    lines.push(action.code ? publishCodeText(action.code, t) : t('pipelines.publish.outcome.withheld'));
  }
  if (action.changedByHand) {
    lines.push(
      action.changedSinceRelease != null
        ? t('pipelines.publish.changedByHand', { number: action.changedSinceRelease })
        : t('pipelines.publish.changedByHandRow'),
    );
  }
  const notes = action.notes;
  if (notes) {
    if (notes.narrowed) lines.push(t('pipelines.publish.narrowed'));
    if (notes.detached) lines.push(t('pipelines.publish.detached'));
    if (notes.attachedElsewhere > 0) lines.push(t('pipelines.publish.attachedElsewhere', { count: notes.attachedElsewhere }));
    if (notes.tieRestored) lines.push(t('pipelines.publish.tieRestored'));
    if (notes.adoptedFromVersion) lines.push(t('pipelines.publish.adoptsUnnamed'));
  }
  if (action.notOnCaveDocuments) lines.push(t('pipelines.publish.notOnCaveDocuments'));
  if (action.onlyForPlacers) lines.push(onlyForPlacersText(action.role, t));
  if (action.readByFewer) lines.push(t('pipelines.publish.readByFewer'));
  if (action.readingFailed) lines.push(t('pipelines.publish.readingFailed'));
  if (action.stationLinksLost) lines.push(t('pipelines.publish.stationLinksLost', { count: action.stationLinksLost }));
  return lines;
}

/** The outputs of a preview or a result by target, in the order the server listed them. */
export function actionsByTarget(actions: readonly PublishAction[]): { targetId: string; actions: PublishAction[] }[] {
  const groups: { targetId: string; actions: PublishAction[] }[] = [];
  for (const action of actions) {
    const group = groups.find((g) => g.targetId === action.targetId);
    if (group) group.actions.push(action);
    else groups.push({ targetId: action.targetId, actions: [action] });
  }
  return groups;
}

/** Whether a model would be written: the station links are then checked after publishing. */
export const replacesModel = (actions: readonly PublishAction[]) =>
  actions.some((a) => a.role === 'model' && (a.outcome === 'create' || a.outcome === 'update'));

/** A figure of the cave record as the dialog shows it: metres, or "empty". */
export function recordValue(value: number | null | undefined, t: Translate, language: string): string {
  return value == null
    ? t('pipelines.publish.empty')
    : t('pipelines.publish.metres', { value: new Intl.NumberFormat(language, { maximumFractionDigits: 2 }).format(value) });
}

/** One change of the cave record: the field, old → new, the comparison's verdict and who wrote the value now there. */
export function recordChangeText(change: CaveRecordChange, t: Translate, language: string): { label: string; change: string; notes: string[] } {
  const notes: string[] = [];
  if (change.code) notes.push(publishCodeText(change.code, t));
  if (change.agreement) {
    const key = `pipelines.publish.agreement.${change.agreement}`;
    notes.push(t(key, { defaultValue: change.agreement }));
  }
  if (change.lastWrittenBy === 'person') notes.push(t('pipelines.publish.power.recordWrittenByPerson'));
  if (change.lastWrittenBy === 'repository') notes.push(t('pipelines.publish.power.recordWrittenByOtherRepository'));
  return {
    label: change.field === 'depth' ? t('pipelines.publish.record.depth') : t('pipelines.publish.record.length'),
    change: t('pipelines.publish.recordChange', { old: recordValue(change.old, t, language), new: recordValue(change.new, t, language) }),
    notes,
  };
}

/**
 * The card's status line or lines: one when every target shows the same release, one per target
 * when they do not — so the card never says "release 12" over a thing that holds release 9's file.
 */
export function liveLines(
  project: PipelineProject,
  t: Translate,
  language: string,
  publisherName: string | null | undefined,
): string[] {
  const live = project.live;
  if (!live) {
    return [t('pipelines.publish.nothingYet')];
  }
  const targets = project.targets ?? [];
  if (!live.uniform && targets.length > 0) {
    return targets.map((target) =>
      target.liveReleaseNumber != null
        ? t('pipelines.publish.livePerTarget', { target: target.targetId, number: target.liveReleaseNumber })
        : t('pipelines.publish.nothingForTarget', { target: target.targetId }),
    );
  }
  const date = live.publishedAt ? new Date(live.publishedAt).toLocaleDateString(language) : '—';
  return [
    publisherName
      ? t('pipelines.publish.live', { number: live.releaseNumber, date, name: publisherName })
      : t('pipelines.publish.liveNoName', { number: live.releaseNumber, date }),
  ];
}

/** What a slot's thing is, in words. */
export const roleText = (role: string, t: Translate) => t(`pipelines.publish.role.${role}`, { defaultValue: role });

/** Where the thing a slot or an action writes is opened, when it has a page of its own. */
export function entityPath(role: string, entityId: string | null | undefined, caveId: string | null | undefined): string | null {
  if (!entityId) return null;
  switch (role) {
    case 'document':
      return `/documents/${entityId}`;
    case 'model':
      return caveId ? `/caves/${caveId}` : null;
    case 'map-sheet':
      return '/geodata?tab=raster';
    case 'vector-layer':
      return '/geodata?tab=vector';
    default:
      return null;
  }
}

/** Of a protected cave, a slot's document is offered as a download through "latest", not as a link. */
export const slotOffersDownload = (slot: PipelineSlot, protectedCave: boolean) => slot.role === 'document' && protectedCave;
