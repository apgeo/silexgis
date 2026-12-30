// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import i18n from '../../i18n';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import {
  PIPELINE_REQUEST_ERROR_KEYS,
  codeTail,
  pipelineErrorText,
  pipelineRequestErrorText,
  pipelineWarningText,
  publishCodeKey,
  publishCodeText,
  stepNameKey,
} from './pipelineProblems.ts';
import { ApiError } from '../../api/client.ts';
import { pipelineDataCodeText, pipelineDataRequestErrorText } from './pipelineDataProblems.ts';

/**
 * Every code a build, a step or a refused request about a build can carry is declared once, on the
 * server. A code added there and not here reaches the cave page in the server's English, or as a
 * request that failed for no stated reason.
 */
const server = (relative: string) => readFileSync(path.resolve(process.cwd(), '../server/src', relative), 'utf8');

const lookup = (tree: unknown, key: string) =>
  key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], tree);

describe("the wording for a build's problems", () => {
  it('has an English and a Romanian sentence for every code publishing can refuse, withhold or pause with, and none for a code that is gone', () => {
    // What becomes of a publication's tag is said beside the publication, in the same words' place.
    const declared = ['Publishing/PublishCodes.cs', 'Publishing/PublicationTags.cs', 'Stages/PipelineStages.cs']
      .map((file) => server(`SilexGis.Domain/Pipelines/${file}`))
      .join('\n');
    const codes = [...declared.matchAll(/const string \w+ = "([a-z_]+\.[a-z_]+)"/g)].map((match) => match[1]!);
    expect(codes.length).toBeGreaterThan(30);
    for (const code of codes) {
      expect(typeof lookup(en, publishCodeKey(code)), `en ${code}`).toBe('string');
      expect(typeof lookup(ro, publishCodeKey(code)), `ro ${code}`).toBe('string');
    }
    for (const locale of [en, ro]) {
      const kept = Object.entries(locale.pipelines.publishCodes).flatMap(([area, tails]) => Object.keys(tails).map((tail) => `${area}.${tail}`));
      expect(kept.sort()).toEqual([...codes].sort());
    }
  });

  it("says a refused publication's reason in the reader's words, and the server's for a code it does not know", () => {
    expect(publishCodeText('pipeline_publish.in_progress', i18n.t)).toBe(i18n.t('pipelines.publishCodes.pipeline_publish.in_progress'));
    expect(publishCodeText('pipeline_publish.in_progress', i18n.t)).not.toContain('pipelines.');
    const refused = new ApiError(409, 'pipeline_publish.in_progress');
    expect(pipelineRequestErrorText(refused, i18n.t)).toBe(i18n.t('pipelines.publishCodes.pipeline_publish.in_progress'));
  });

  it('has an English and a Romanian sentence for every code a build or a step can end with', () => {
    const declared = server('SilexGis.Domain/Pipelines/PipelineFailureSentences.cs');
    const constants = new Map(
      [...declared.matchAll(/const string (\w+) = "([a-z_]+\.[a-z_]+)"/g)].map((match) => [match[1], match[2]]),
    );
    const codes = [
      ...[...declared.matchAll(/\["((?:pipeline|survey_pipeline)\.[a-z_]+)"\]/g)].map((match) => match[1]),
      ...[...declared.matchAll(/\[(\w+)\] = "/g)].map((match) => constants.get(match[1])!),
    ];
    expect(codes.length).toBeGreaterThan(50);
    for (const code of codes) {
      const key = `pipelines.errors.${codeTail(code)}`;
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });

  it("has an English and a Romanian sentence for every warning a build can carry, its plan's and its steps'", () => {
    const codes = [...server('SilexGis.Domain/Pipelines/PipelinePlanner.cs').matchAll(/Warning = "(pipeline\.[a-z_]+)"/g)].map((m) => m[1]);
    expect(codes.length).toBe(7);
    for (const code of codes) {
      const key = `pipelines.warnings.${codeTail(code)}`;
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });

  it('has wording for every refusal of a request about a build, in both languages', () => {
    const declared = server('SilexGis.Api/Features/Pipelines/PipelineRunEndpoints.cs');
    const codes = [...declared.matchAll(/"((?:pipeline_run|pipeline_step)\.[a-z_]+)"/g)].map((match) => match[1]);
    expect(codes.length).toBe(9);
    expect(codes.filter((code) => !(code in PIPELINE_REQUEST_ERROR_KEYS))).toEqual([]);
    for (const key of Object.values(PIPELINE_REQUEST_ERROR_KEYS)) {
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });

  it("has an English and a Romanian sentence for every code about a repository's survey data, and none for a code that is gone", () => {
    const declared = server('SilexGis.Domain/Pipelines/DataOutCodes.cs');
    const codes = [...declared.matchAll(/"pipeline_data\.([a-z_]+)"/g)].map((match) => match[1]!);
    expect(codes.length).toBeGreaterThan(20);
    for (const tail of codes) {
      expect(typeof lookup(en, `pipelineData.codes.${tail}`), `en ${tail}`).toBe('string');
      expect(typeof lookup(ro, `pipelineData.codes.${tail}`), `ro ${tail}`).toBe('string');
    }
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.pipelineData.codes).sort()).toEqual([...codes].sort());
    }
  });

  it("says a survey data's code in the reader's words, and the server's only for a code it does not know", () => {
    const romanian = i18n.getFixedT('ro');
    expect(pipelineDataCodeText('pipeline_data.export_too_slow', 'An English sentence.', romanian)).toBe(romanian('pipelineData.codes.export_too_slow'));
    expect(pipelineDataCodeText('pipeline_data.something_new', 'An English sentence.', romanian)).toBe('An English sentence.');
    expect(pipelineDataRequestErrorText(new ApiError(409, 'pipeline_data.not_asked'), romanian)).toBe(romanian('pipelineData.codes.not_asked'));
    expect(pipelineDataRequestErrorText(new ApiError(500), romanian)).toBe(romanian('common.saveFailed'));
  });

  it('has wording for every refusal of a trial at a smaller scale and of taking its scale, in both languages', () => {
    const declared = server('SilexGis.Api/Features/Pipelines/PipelineTrialEndpoints.cs');
    const codes = [...declared.matchAll(/"(pipeline_run\.[a-z_]+)"/g)].map((match) => match[1]);
    expect(codes.length).toBe(8);
    expect(codes.filter((code) => !(code in PIPELINE_REQUEST_ERROR_KEYS))).toEqual([]);
  });

  it("has wording for every refusal of a repository's outside addresses, and for the check's advice about them, in both languages", () => {
    const constants = new Map(
      [...server('SilexGis.Domain/Pipelines/DataOutCodes.cs').matchAll(/const string (\w+) = "(pipeline_webhook\.[a-z_]+)"/g)].map((match) => [
        match[1],
        match[2],
      ]),
    );
    const routes = server('SilexGis.Api/Features/Pipelines/PipelineLinkWebhookEndpoints.cs');
    const codes = [...new Set([...routes.matchAll(/DataOutCodes\.Webhook\.(\w+)/g)].map((match) => constants.get(match[1])))];
    expect(codes).toEqual(['pipeline_webhook.not_found']);
    expect(codes.filter((code) => !(code! in PIPELINE_REQUEST_ERROR_KEYS))).toEqual([]);
    const refused = new ApiError(404, 'pipeline_webhook.not_found');
    expect(pipelineRequestErrorText(refused, i18n.t)).toBe(i18n.t('pipelines.webhooks.notFound'));

    const advice = [...server('SilexGis.Api/Features/Pipelines/PipelineValidateEndpoints.cs').matchAll(/Code = "(pipeline\.[a-z_]+)"/g)].map(
      (match) => match[1]!,
    );
    expect(advice).toContain('pipeline.file_endpoint_unavailable');
    for (const code of advice) {
      const key = `pipelines.warnings.${codeTail(code)}`;
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });

  it("has wording for every refusal of a repository's scans", () => {
    const declared = server('SilexGis.Api/Features/Pipelines/PipelineScanEndpoints.cs');
    const codes = [...declared.matchAll(/"(pipeline_scan\.[a-z_]+)"/g)].map((match) => match[1]!);
    expect(codes.length).toBe(6);
    expect(codes.filter((code) => !(code in PIPELINE_REQUEST_ERROR_KEYS))).toEqual([]);
  });

  it('has wording for every refusal of a public share, in both languages, and names the state that keeps one closed', () => {
    const declared = server('SilexGis.Domain/Pipelines/DataOutCodes.cs');
    const codes = [...declared.matchAll(/"(pipeline_share\.[a-z_]+)"/g)].map((match) => match[1]!);
    expect(codes.length).toBe(17);
    expect(codes.filter((code) => !(code in PIPELINE_REQUEST_ERROR_KEYS))).toEqual([]);
    for (const code of codes) {
      expect(typeof lookup(en, PIPELINE_REQUEST_ERROR_KEYS[code]!), `en ${code}`).toBe('string');
      expect(typeof lookup(ro, PIPELINE_REQUEST_ERROR_KEYS[code]!), `ro ${code}`).toBe('string');
    }
    const refused = new ApiError(409, 'pipeline_share.not_openable', undefined, { code: 'pipeline_share.not_openable', state: 'closedProtected' });
    expect(pipelineRequestErrorText(refused, i18n.t)).toContain(i18n.t('pipelines.share.state.closedProtected'));
  });

  // The server always sends its own English sentence beside the code; a page that showed that first
  // would never reach the Romanian one.
  it("says why a build failed in the reader's language by its code, and in the server's words only for a code it has no sentence for", () => {
    const romanian = i18n.getFixedT('ro');
    const tails = Object.keys(ro.pipelines.errors);
    expect(tails.length).toBeGreaterThan(50);
    for (const tail of tails) {
      const text = pipelineErrorText(`pipeline.${tail}`, 'An English sentence from the server.', romanian);
      expect(text, tail).toBe(romanian(`pipelines.errors.${tail}`));
      expect(text, tail).not.toBe('An English sentence from the server.');
    }
    expect(pipelineErrorText('pipeline.something_new', 'An English sentence from the server.', romanian)).toBe(
      'An English sentence from the server.',
    );
  });

  // A problem's sentence can quote a key name from the repository's pipeline file; handed to the
  // translator it would be read as placeholders and nested keys.
  it("shows the server's sentence exactly as sent, placeholders and nested keys included, for a code it has no sentence for", () => {
    const sentence = 'The key {{x}} under $t(pipelines.reused) is not one a pipeline file has.';
    for (const language of ['en', 'ro']) {
      const translate = i18n.getFixedT(language);
      expect(pipelineErrorText('pipeline.file_something_new', sentence, translate)).toBe(sentence);
      expect(pipelineWarningText('pipeline.something_new', sentence, translate)).toBe(sentence);
    }
    expect(pipelineErrorText('pipeline.file_something_new', null, i18n.getFixedT('en'))).toBe('pipeline.file_something_new');
  });

  it("names a step made for a target as the kind of step it is", () => {
    expect(stepNameKey('compile.main')).toBe('compile');
    expect(stepNameKey('fetch')).toBe('fetch');
    expect(codeTail('survey_pipeline.compile_failed')).toBe('compile_failed');
  });
});

/**
 * The pipeline file's schema is published for editors, which read its patterns as ECMA-262; the
 * server reads the same patterns with .NET's engine, where `$` also matches before a final line
 * feed. Every pattern must mean the same in both, so none may end in `$`.
 */
describe("the pipeline's schemas as a browser or an editor reads them", () => {
  const source = server('SilexGis.Domain/Pipelines/PipelineSchemas.cs');
  const schemas = new Map(
    [...source.matchAll(/public const string (\w+) = """([\s\S]*?)""";/g)].map((match) => [match[1], JSON.parse(match[2]) as unknown]),
  );

  const patterns = (node: unknown): string[] => {
    if (Array.isArray(node)) return node.flatMap(patterns);
    if (node && typeof node === 'object') {
      return Object.entries(node).flatMap(([key, value]) => (key === 'pattern' && typeof value === 'string' ? [value] : patterns(value)));
    }
    return [];
  };

  it('reads every schema the server publishes', () => {
    expect([...schemas.keys()]).toEqual([
      'RunPlanV2',
      'StepRequestV1',
      'StepResultV1',
      'StepResourcesV1',
      'StepProgressV1',
      'TherionProjectV1',
      'TherionInputsV1',
    ]);
  });

  it('ends every pattern at the true end of the text, in a form ECMA-262 compiles with and without the u flag', () => {
    // A resource summary holds numbers and closed lists only; every other schema has patterns, and
    // finding none in one of those would mean this test read nothing.
    const withoutPatterns = new Set(['StepResourcesV1']);
    for (const [name, schema] of schemas) {
      const found = patterns(schema);
      if (withoutPatterns.has(name)) {
        expect(found, name).toEqual([]);
        continue;
      }
      expect(found.length, name).toBeGreaterThan(0);
      for (const pattern of found) {
        expect(pattern, `${name}: ${pattern}`).not.toContain('$');
        expect(pattern.endsWith('(?![\\s\\S])'), `${name}: ${pattern}`).toBe(true);
        expect(() => new RegExp(pattern, 'u'), `${name}: ${pattern}`).not.toThrow();
        expect(() => new RegExp(pattern), `${name}: ${pattern}`).not.toThrow();
      }
    }
  });

  it("holds a target's and an output's id to one grammar, and refuses one that ends in a line feed", () => {
    const file = schemas.get('TherionProjectV1') as { $defs: { id: { pattern: string } } };
    const plan = schemas.get('RunPlanV2') as { $defs: { step: { properties: { target: { pattern: string } } } } };
    const id = new RegExp(file.$defs.id.pattern, 'u');
    expect(plan.$defs.step.properties.target.pattern).toBe(file.$defs.id.pattern);
    for (const name of ['main', 'a', 'plan-2', 'survey-2024-north']) {
      expect(id.test(name), name).toBe(true);
    }
    for (const name of ['main\n', 'main\r\n', '1', '2024-main', '3d', 'main-', 'a--b', 'Main', '']) {
      expect(id.test(name), JSON.stringify(name)).toBe(false);
    }
  });


  it('has wording for every refusal of the administrators’ outside-address routes, and for every reason a delivery ends, in both languages', () => {
    const constants = new Map(
      [...server('SilexGis.Domain/Pipelines/DataOutCodes.cs').matchAll(/const string (\w+) = "(pipeline_webhook\.[a-z_]+)"/g)].map((match) => [
        match[1],
        match[2],
      ]),
    );
    const routes =
      server('SilexGis.Api/Features/Pipelines/PipelineWebhookAdminEndpoints.cs') +
      server('SilexGis.Api/Features/Pipelines/PipelineWebhookDeliveryEndpoints.cs');
    const answered = [...new Set([...routes.matchAll(/DataOutCodes\.Webhook\.(\w+)/g)].map((match) => constants.get(match[1])!))];
    expect(answered.sort()).toEqual([
      'pipeline_webhook.address_internal',
      'pipeline_webhook.address_invalid',
      'pipeline_webhook.check_too_soon',
      'pipeline_webhook.inactive',
      'pipeline_webhook.key_taken',
      'pipeline_webhook.not_found',
      'pipeline_webhook.scope_invalid',
      'pipeline_webhook.secret_unreadable',
    ]);
    for (const code of answered) {
      const key = PIPELINE_REQUEST_ERROR_KEYS[code];
      expect(key, code).toBeDefined();
      expect(typeof lookup(en, key!), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key!), `ro ${key}`).toBe('string');
    }

    // The reasons a delivery ends or an address pauses: every code the delivery writes, by its name.
    const delivery = server('SilexGis.Infrastructure/Pipelines/Events/PipelineEventDeliveryService.cs')
      + server('SilexGis.Domain/Pipelines/Events/WebhookRetry.cs');
    const reasons = [...new Set([...delivery.matchAll(/DataOutCodes\.Webhook\.(\w+)/g)].map((match) => match[1]!))]
      .filter((name) => name !== 'Http')
      .map((name) => constants.get(name)!);
    expect(reasons.length).toBeGreaterThan(8);
    for (const code of reasons) {
      const key = `admin.pipelines.webhooks.reasons.${codeTail(code)}`;
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });
});
