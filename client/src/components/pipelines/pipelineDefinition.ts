// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * A linked repository's settings as the dialog edits them: one document of the pipeline file's
 * own format — `version`, `kind`, and either a template it `extends` with its `inputs`, or its own
 * `targets` — and the few rules the dialog needs about it, kept free of React and tested alone.
 *
 * The server checks every document the dialog sends exactly as it checks a repository's file, so
 * nothing here decides what is valid: these functions only say which form a document is edited
 * in, take apart what the server answers, and write the document back out.
 */

export const PIPELINE_KIND = 'therion-project';
export const DEFAULT_TEMPLATE = 'silexgis/default@1';
/** The template a new link is offered first where the server compiles: as the first, keeping the project's own exports. */
export const NEW_LINK_TEMPLATE = 'silexgis/default@2';

/** An export written in the object form: what Therion is asked for, and the stable id it is kept under. */
export interface ExportSpec {
  type: string;
  format: string;
  projection?: string;
}

/**
 * Where publishing puts an output: nowhere (download only), the cave's models, its documents, its
 * layers — or, for the survey's SQL export, a download that is also read as the survey's data.
 */
export type PublishTo = 'none' | 'survey-model' | 'document' | 'vector-layer' | 'data';

/** What is read of a survey published as data, by kind; each kind left out is read for review. */
export type DataBind = Partial<Record<'persons' | 'sessions' | 'entrances' | 'leads', 'off' | 'review'>>;

/** An output's `publish` member as the file writes it. */
export interface PublishSpec {
  to: PublishTo;
  title?: string;
  current?: boolean;
  overlay?: { kind: 'map-sheet'; placement?: 'bbox' | 'manual' };
  bind?: DataBind;
}

export type PipelineOutputEntry =
  | string
  | { id: string; export: ExportSpec; publish?: PublishSpec }
  | { id: string; 'from-thconfig': string; publish?: PublishSpec };

/** Whether publishing writes a figure of the survey into the cave's record. */
export type RecordChoice = 'keep' | 'update';

export interface PipelineTarget {
  id: string;
  thconfig: string;
  scale?: number;
  ownExports?: boolean;
  caveRecord?: { length?: RecordChoice; depth?: RecordChoice };
  outputs?: PipelineOutputEntry[];
  [member: string]: unknown;
}

export interface PipelineDocument {
  version: 1;
  kind: string;
  extends?: string;
  inputs?: Record<string, unknown>;
  targets?: PipelineTarget[];
  [member: string]: unknown;
}

/** The three ways the dialog edits the settings. */
export type DefinitionLevel = 'simple' | 'all' | 'text';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** The document a new link starts with: the shipped template, building the configuration named. */
export function defaultDocument(thconfig = 'thconfig'): PipelineDocument {
  return { version: 1, kind: PIPELINE_KIND, extends: DEFAULT_TEMPLATE, inputs: { thconfig } };
}

/** The stored settings as a document; anything that is not an object gives the default. */
export function documentOf(stored: unknown): PipelineDocument {
  return isRecord(stored) ? (structuredClone(stored) as PipelineDocument) : defaultDocument();
}

/**
 * The Therion configuration the settings build, for showing beside the branch: the template's
 * input, else the first target's; null when they name none as text.
 */
export function configurationOf(stored: unknown): string | null {
  if (!isRecord(stored)) return null;
  if (isRecord(stored.inputs) && typeof stored.inputs.thconfig === 'string') return stored.inputs.thconfig;
  const first = Array.isArray(stored.targets) ? stored.targets[0] : undefined;
  return isRecord(first) && typeof first.thconfig === 'string' ? first.thconfig : null;
}

/**
 * The form a document opens in: a template's form when it takes its sections from a template,
 * the full settings otherwise — a document that gives targets of its own takes nothing from the
 * template it names, so a template's form would edit nothing that is built.
 */
export function levelFor(document: PipelineDocument): Exclude<DefinitionLevel, 'text'> {
  return typeof document.extends === 'string' && document.targets === undefined ? 'simple' : 'all';
}

/** Whether a value counts as given: an empty text, an empty list and nothing at all leave the input out. */
export function isGiven(value: unknown): boolean {
  if (value === undefined || value === null) return false;
  if (typeof value === 'string') return value.trim().length > 0;
  if (Array.isArray(value)) return value.length > 0;
  return true;
}

/** The inputs with every value that was left empty taken out, so the template's default applies. */
export function givenInputs(values: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(values).filter(([, value]) => isGiven(value)));
}

/** The document for the simple form: the template chosen and the inputs given, nothing else. */
export function simpleDocument(template: string, inputs: Record<string, unknown>): PipelineDocument {
  const given = givenInputs(inputs);
  return {
    version: 1,
    kind: PIPELINE_KIND,
    extends: template,
    ...(Object.keys(given).length > 0 ? { inputs: given } : {}),
  };
}

/** The document for the full settings: its own targets and no template. */
export function targetsDocument(targets: readonly PipelineTarget[]): PipelineDocument {
  return { version: 1, kind: PIPELINE_KIND, targets: [...targets] };
}

/**
 * The exports SilexGIS makes, by their short name, with what each asks Therion for. The pipeline
 * file's format accepts an export either by this name (which is then also the output's id) or as
 * an object with an id of its own; the form writes the short name when the id is the name, and
 * the object otherwise.
 */
export const EXPORTS: Readonly<Record<string, ExportSpec>> = {
  lox: { type: 'model', format: 'loch' },
  '3d': { type: 'model', format: 'survex' },
  'plan-pdf': { type: 'map', format: 'pdf', projection: 'plan' },
  'extended-pdf': { type: 'map', format: 'pdf', projection: 'extended' },
  'plan-svg': { type: 'map', format: 'svg', projection: 'plan' },
  'extended-svg': { type: 'map', format: 'svg', projection: 'extended' },
  kml: { type: 'model', format: 'kml' },
  dxf: { type: 'model', format: 'dxf' },
  sql: { type: 'database', format: 'sql' },
  csv: { type: 'database', format: 'csv' },
  'survey-list-html': { type: 'survey-list', format: 'html' },
  'continuation-list-html': { type: 'continuation-list', format: 'html' },
  shp: { type: 'model', format: 'esri' },
};

export const EXPORT_NAMES = Object.keys(EXPORTS);

/**
 * One output as the form's row shows it: its id, and either the export's short name or the path of
 * a file the configuration's own exports write; where it is published — empty for the output's
 * default — and, for a plan in PDF published as a document, whether it is also laid on the map.
 * Members of `publish` the form does not edit (a title, the current mark, the placement) are
 * carried as they were.
 */
export interface OutputRow {
  id: string;
  export: string;
  fromThconfig?: string;
  publishTo?: PublishTo | '';
  mapSheet?: boolean;
  publishRest?: Omit<PublishSpec, 'to'>;
}

/** Whether a row takes a file of the project's own rather than an export of the catalogue. */
export function isTakenRow(row: OutputRow): boolean {
  return row.fromThconfig !== undefined;
}

/** Where an output may be published: what the server's check allows for it, so the select offers nothing it refuses. */
export function publishChoicesFor(row: OutputRow): PublishTo[] {
  const extension = (row.fromThconfig ?? '').toLowerCase().split('.').pop() ?? '';
  const model = isTakenRow(row) ? extension === 'lox' || extension === '3d' : row.export === 'lox' || row.export === '3d';
  const layer = isTakenRow(row) ? extension === 'kml' || extension === 'shp' : row.export === 'kml' || row.export === 'shp';
  const data = isTakenRow(row) ? extension === 'sql' : row.export === 'sql';
  return [
    'none',
    ...(model ? (['survey-model'] as const) : []),
    'document',
    ...(layer ? (['vector-layer'] as const) : []),
    ...(data ? (['data'] as const) : []),
  ];
}

/** Whether a row is a plan in PDF, the one output a map sheet can be laid from. */
export function isPlanPdf(row: OutputRow): boolean {
  return !isTakenRow(row) && row.export === 'plan-pdf';
}

/** The short name of an export given as an object, or null for a combination SilexGIS does not make. */
export function exportNameOf(spec: ExportSpec | undefined): string | null {
  if (!spec) return null;
  const found = Object.entries(EXPORTS).find(
    ([, known]) => known.type === spec.type && known.format === spec.format && (known.projection ?? null) === (spec.projection ?? null),
  );
  return found ? found[0] : null;
}

function publishFields(publish: PublishSpec | undefined): Pick<OutputRow, 'publishTo' | 'mapSheet' | 'publishRest'> {
  if (!publish) return {};
  const { to, overlay, ...rest } = publish;
  const restWithPlacement = overlay?.placement ? { ...rest, overlay } : rest;
  return {
    publishTo: to,
    ...(overlay ? { mapSheet: true } : {}),
    ...(Object.keys(restWithPlacement).length > 0 ? { publishRest: restWithPlacement } : {}),
  };
}

/** An output entry of a document as a row of the form. */
export function outputRow(entry: PipelineOutputEntry): OutputRow {
  if (typeof entry === 'string') return { id: entry, export: entry };
  if ('from-thconfig' in entry) return { id: entry.id, export: '', fromThconfig: entry['from-thconfig'], ...publishFields(entry.publish) };
  return { id: entry.id, export: exportNameOf(entry.export) ?? '', ...publishFields(entry.publish) };
}

/** The `publish` a row gives, or nothing when it leaves the output to its default. */
function publishOf(row: OutputRow): PublishSpec | undefined {
  if (!row.publishTo) return undefined;
  const { overlay: keptOverlay, bind, ...rest } = row.publishRest ?? {};
  const overlay = row.publishTo === 'document' && row.mapSheet ? { kind: 'map-sheet' as const, ...(keptOverlay?.placement ? { placement: keptOverlay.placement } : {}) } : undefined;
  // What is read of the data goes with data alone: the server refuses it on any other destination.
  const kept = row.publishTo === 'data' && bind ? { bind } : {};
  return { to: row.publishTo, ...rest, ...kept, ...(overlay ? { overlay } : {}) };
}

/**
 * A row of the form as an output entry: the short name when the id is the name and nothing is said
 * about publishing, the object otherwise.
 */
export function outputEntry(row: OutputRow): PipelineOutputEntry {
  const id = row.id.trim();
  const publish = publishOf(row);
  if (isTakenRow(row)) return { id, 'from-thconfig': row.fromThconfig!.trim(), ...(publish ? { publish } : {}) };
  if ((id === '' || id === row.export) && !publish) return row.export;
  return { id: id === '' ? row.export : id, export: { ...EXPORTS[row.export]! }, ...(publish ? { publish } : {}) };
}

/** The input a problem's pointer names (`/inputs/scale` → `scale`), or null when it names none. */
export function inputOfPointer(pointer: string | null | undefined): string | null {
  const match = /^\/inputs\/([^/]+)/.exec(pointer ?? '');
  return match ? decodePointerToken(match[1]!) : null;
}

export type TargetMember = 'id' | 'thconfig' | 'scale' | 'outputs' | 'ownExports' | 'caveRecord';

/** The target and the member of it a problem's pointer names (`/targets/1/scale` → 1, `scale`), or null. */
export function targetFieldOfPointer(pointer: string | null | undefined): { index: number; member: TargetMember } | null {
  const match = /^\/targets\/(\d+)\/(id|thconfig|scale|outputs|ownExports|caveRecord)(?:\/|$)/.exec(pointer ?? '');
  return match ? { index: Number(match[1]), member: match[2] as TargetMember } : null;
}

function decodePointerToken(token: string): string {
  return token.replace(/~1/g, '/').replace(/~0/g, '~');
}

const PLAIN_KEY = /^[A-Za-z_][A-Za-z0-9_-]*$/;

function scalar(value: unknown): string {
  // Every text in double quotes with JSON's escapes, which YAML's double-quoted style reads the
  // same way: nothing a person typed can be taken for a number, a yes/no or a comment.
  if (typeof value === 'string') return JSON.stringify(value);
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return 'null';
}

function key(name: string): string {
  return PLAIN_KEY.test(name) ? name : JSON.stringify(name);
}

function writeValue(value: unknown, indent: string, lines: string[], prefix: string): void {
  if (Array.isArray(value)) {
    if (value.length === 0) {
      lines.push(`${prefix} []`);
      return;
    }
    lines.push(prefix);
    for (const item of value) {
      if (isRecord(item) && Object.keys(item).length > 0) {
        const entries = Object.entries(item);
        const [firstKey, firstValue] = entries[0]!;
        writeMember(firstKey, firstValue, `${indent}  `, lines, `${indent}- `);
        for (const [name, member] of entries.slice(1)) writeMember(name, member, `${indent}  `, lines, `${indent}  `);
      } else if (Array.isArray(item) || isRecord(item)) {
        lines.push(`${indent}- ${JSON.stringify(item)}`);
      } else {
        lines.push(`${indent}- ${scalar(item)}`);
      }
    }
    return;
  }
  if (isRecord(value)) {
    const entries = Object.entries(value);
    if (entries.length === 0) {
      lines.push(`${prefix} {}`);
      return;
    }
    lines.push(prefix);
    for (const [name, member] of entries) writeMember(name, member, indent, lines, indent);
    return;
  }
  lines.push(`${prefix} ${scalar(value)}`);
}

function writeMember(name: string, value: unknown, indent: string, lines: string[], lead: string): void {
  writeValue(value, `${indent}  `, lines, `${lead}${key(name)}:`);
}

/**
 * The document as the text of a pipeline file, in block style: what the text level starts from.
 * The server reads the text exactly as it reads a repository's file, so what is written here only
 * has to be YAML that means the document.
 */
export function documentAsYaml(document: PipelineDocument): string {
  const lines: string[] = [];
  for (const [name, member] of Object.entries(document)) writeMember(name, member, '', lines, '');
  return `${lines.join('\n')}\n`;
}

/** Who a link is shown to, as the dialog offers it. */
export type AudienceChoice = 'private' | 'club' | 'everyone';

export type LinkVisibility = 'private' | 'cavingGroup' | 'authenticated' | 'public';

/** The choice a link's stored audience is shown as. */
export function audienceOf(visibility: LinkVisibility): AudienceChoice {
  if (visibility === 'private') return 'private';
  if (visibility === 'cavingGroup') return 'club';
  return 'everyone';
}

/**
 * What a choice sends: the audience, and the club the link is bound to. "Only people given
 * rights" binds no club; "a club" binds the one chosen; "every signed-in account" keeps the club
 * the link is bound to, so the club's members go on working with it.
 */
export function audienceRequest(
  choice: AudienceChoice,
  club: string | null,
): { visibility: Exclude<LinkVisibility, 'public'>; cavingGroupId: string | null } {
  switch (choice) {
    case 'private':
      return { visibility: 'private', cavingGroupId: null };
    case 'club':
      return { visibility: 'cavingGroup', cavingGroupId: club };
    default:
      return { visibility: 'authenticated', cavingGroupId: club };
  }
}

/** The audience a cave gives a link linked to it: a public cave's link is shown to every signed-in account. */
export function audienceFromCave(caveVisibility: LinkVisibility): Exclude<LinkVisibility, 'public'> {
  return caveVisibility === 'public' ? 'authenticated' : caveVisibility;
}

/**
 * A target as the full settings' form edits it. Members the form does not show (`everyCommit`, and
 * whatever a later version adds) are carried in `rest` as they were.
 */
export interface TargetFields {
  id: string;
  thconfig: string;
  scale: number | null;
  ownExports: boolean;
  caveRecord: { length: RecordChoice; depth: RecordChoice };
  outputs: OutputRow[];
  rest?: Record<string, unknown>;
}

const SHOWN_TARGET_MEMBERS = new Set(['id', 'thconfig', 'scale', 'ownExports', 'caveRecord', 'outputs']);

/** A document's target as the form's fields; a document without one starts from its configuration. */
export function targetFieldsOf(target: PipelineTarget | undefined, thconfig = 'thconfig'): TargetFields {
  const rest = Object.fromEntries(Object.entries(target ?? {}).filter(([member]) => !SHOWN_TARGET_MEMBERS.has(member)));
  return {
    id: target?.id ?? 'main',
    thconfig: target?.thconfig ?? thconfig,
    scale: typeof target?.scale === 'number' ? target.scale : null,
    ownExports: target?.ownExports === true,
    caveRecord: { length: target?.caveRecord?.length ?? 'keep', depth: target?.caveRecord?.depth ?? 'keep' },
    outputs: (target?.outputs ?? []).map(outputRow),
    ...(Object.keys(rest).length > 0 ? { rest } : {}),
  };
}

/** A document's targets as the form's fields: at least one, made from the configuration when it gives none. */
export function targetsFieldsOf(targets: readonly PipelineTarget[] | undefined, thconfig = 'thconfig'): TargetFields[] {
  return targets && targets.length > 0 ? targets.map((target) => targetFieldsOf(target, thconfig)) : [targetFieldsOf(undefined, thconfig)];
}

/** A new target for the form: an id the others do not use, and the first target's configuration. */
export function newTarget(existing: readonly TargetFields[]): TargetFields {
  const ids = new Set(existing.map((target) => target.id));
  let n = existing.length + 1;
  while (ids.has(`target${n}`)) n += 1;
  return targetFieldsOf({ id: `target${n}`, thconfig: existing[0]?.thconfig ?? 'thconfig' });
}

/**
 * The form's fields as the target a document gives. A row with neither an export nor a file is left
 * out; `ownExports` and `caveRecord` are written only when they differ from what leaving them out
 * means, so a target that uses neither reads, and hashes, as before.
 */
export function targetOfFields(fields: TargetFields): PipelineTarget {
  const outputs = fields.outputs.filter((row) => (isTakenRow(row) ? row.fromThconfig!.trim() !== '' : row.export !== '')).map(outputEntry);
  const record = {
    ...(fields.caveRecord.length === 'update' ? { length: 'update' as const } : {}),
    ...(fields.caveRecord.depth === 'update' ? { depth: 'update' as const } : {}),
  };
  return {
    id: fields.id.trim(),
    thconfig: fields.thconfig.trim(),
    ...(fields.scale !== null ? { scale: fields.scale } : {}),
    ...(fields.rest ?? {}),
    ...(fields.ownExports ? { ownExports: true } : {}),
    ...(Object.keys(record).length > 0 ? { caveRecord: record } : {}),
    ...(outputs.length > 0 ? { outputs } : {}),
  };
}

/** A problem the server found in a definition or a template: where it is, and what is wrong. */
export interface DefinitionProblem {
  code: string;
  message: string;
  line?: number | null;
  column?: number | null;
  pointer?: string | null;
}

/** The problems a 422 carries in its `problems` member, read defensively; none when it carries none. */
export function problemsIn(problem: Readonly<Record<string, unknown>> | undefined): DefinitionProblem[] {
  const list = problem?.problems;
  if (!Array.isArray(list)) return [];
  return list.flatMap((entry) => {
    if (typeof entry !== 'object' || entry === null) return [];
    const item = entry as Record<string, unknown>;
    if (typeof item.code !== 'string') return [];
    return [
      {
        code: item.code,
        message: typeof item.message === 'string' ? item.message : '',
        line: typeof item.line === 'number' ? item.line : null,
        column: typeof item.column === 'number' ? item.column : null,
        pointer: typeof item.pointer === 'string' ? item.pointer : null,
      },
    ];
  });
}

/** Where a problem of a text is, as `line:column`, or nothing when it names no place. */
export function problemPlace(problem: DefinitionProblem): string | null {
  if (problem.line == null) return null;
  return problem.column != null ? `${problem.line}:${problem.column}` : `${problem.line}`;
}
