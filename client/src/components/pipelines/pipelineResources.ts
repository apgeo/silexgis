// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import type { PipelineArtefact, PipelineStepResources } from '../../api/hooks.ts';
import { formatSize } from '../attachments/fileFormat.ts';
import i18n from '../../i18n';

type Translate = ReturnType<typeof useTranslation>['t'];

/**
 * A file over this size is said to be large before it is downloaded: it is fetched into the
 * browser's memory with the account's token and only then handed to the browser to save, and a
 * build's output can be a gigabyte.
 */
export const LARGE_FILE_BYTES = 256 * 1024 * 1024;

/** Every reason a step can have been stopped from outside, each with its words. */
export const KILLED_BY_REASONS = ['timeout', 'cancelled', 'cpu', 'file-size', 'oom', 'disk', 'processes'] as const;

/** Every kind of file a build keeps, each with its words. */
export const ARTEFACT_KINDS = [
  'therion.output',
  'therion.config',
  'therion.log',
  'therion.inputs',
  'git.snapshot',
  'pipeline.file',
  'quality.report',
  'step.file',
] as const;

/** The places on the server itself where a step runs, by the names its attempts keep; any other is a build machine's own name. */
export const SERVER_PLACES = { 'in-process': 'application', 'therion-local': 'compiler', 'therion-service': 'service', 'remote-worker': 'worker' } as const;

/** Where steps ran, in words: a place on the server, or a build machine by its name. */
export function machineText(name: string, t: Translate): string {
  return Object.hasOwn(SERVER_PLACES, name) ? t(`admin.pipelines.charts.place.${SERVER_PLACES[name as keyof typeof SERVER_PLACES]}`) : name;
}

/** The queue's lanes the administrators' page names. */
export const JOB_LANES = ['general', 'heavy', 'scans', 'render-node', 'pipeline', 'publish', 'join', 'git-server', 'karstnet'] as const;

/** How the installation compiles: not at all, on this machine, or through the compiler service. */
export const COMPILER_MODES = ['none', 'local', 'service'] as const;

/** What the compile service last answered when it was asked about itself. */
export const SERVICE_STATES = ['not_asked', 'answered', 'cannot_compile', 'unreachable', 'secret_refused'] as const;

/** How the compiler is kept from the rest of the machine, strongest first. */
export const CONFINEMENTS = ['landlock', 'bwrap', 'none'] as const;

/** What Landlock may fence besides files, each with its words. */
export const CONFINEMENT_SCOPES = ['signal', 'abstract-unix-socket', 'tcp'] as const;

/** The step types a build is made of, by id without their version. */
export const STEP_TYPES = ['git.fetch', 'join.apply', 'therion.inputs', 'therion.compile', 'release.record', 'quality.check', 'files.bundle', 'survey.loops', 'run.shell', 'ingest.upload', 'ingest.archive'] as const;

/** Processor time, from milliseconds: under a minute in seconds with one decimal, else minutes and seconds. */
export function formatCpuTime(ms: number, language: string = i18n.language || 'en'): string {
  const seconds = ms / 1000;
  if (seconds < 60) {
    return `${new Intl.NumberFormat(language, { maximumFractionDigits: 1 }).format(seconds)} s`;
  }
  const whole = Math.round(seconds);
  return `${Math.floor(whole / 60)} min ${whole % 60} s`;
}

/**
 * The figures line of a step: its processor time and its largest program's memory, each only when
 * it was measured. Empty when neither was.
 */
export function resourceFigures(resources: PipelineStepResources | null | undefined, t: Translate): string[] {
  if (!resources) {
    return [];
  }
  const figures: string[] = [];
  if (resources.cpuMs != null) {
    figures.push(t('pipelines.cpuTime', { value: formatCpuTime(resources.cpuMs) }));
  }
  if (resources.maxRssBytes != null) {
    figures.push(t('pipelines.peakMemory', { value: formatSize(resources.maxRssBytes) }));
  }
  return figures;
}

/** Why a step was stopped from outside, in words; null when it was not, or for a reason this client has no words for. */
export function killedByText(killedBy: string | null | undefined, t: Translate): string | null {
  if (!killedBy || !(KILLED_BY_REASONS as readonly string[]).includes(killedBy)) {
    return null;
  }
  return t(`pipelines.killedBy.${killedBy}`);
}

/** A file kind in words; the kind as the server named it where this client has none. */
export function artefactKindText(kind: string, t: Translate): string {
  return (ARTEFACT_KINDS as readonly string[]).includes(kind) ? t(`pipelines.fileKind.${kind}`) : kind;
}

/** A build's files grouped by the step that made them, in the order the server listed them. */
export function artefactsByStep(files: readonly PipelineArtefact[]): { stepId: string; files: PipelineArtefact[] }[] {
  const groups: { stepId: string; files: PipelineArtefact[] }[] = [];
  for (const file of files) {
    const last = groups[groups.length - 1];
    if (last && last.stepId === file.stepId) {
      last.files.push(file);
    } else {
      groups.push({ stepId: file.stepId, files: [file] });
    }
  }
  return groups;
}

/**
 * The words of the stage a running step is at: by its code where this client has words for it,
 * else the server's own words for it, which are always SilexGIS's English.
 */
export function stageText(code: string | null | undefined, message: string | null | undefined, t: Translate): string | null {
  if (code) {
    const key = `pipelines.stage.${code}`;
    if (i18n.exists(key)) {
      return t(key);
    }
  }
  return message ?? null;
}
