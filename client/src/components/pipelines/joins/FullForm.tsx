// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { DeleteOutlined } from '@ant-design/icons';
import { Alert, Checkbox, Flex, Radio, Select, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useJoinPlaces, type JoinMapName, type JoinRequest, type PipelineJoin } from '../../../api/hooks.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import Button from '../../Button.tsx';
import { fieldFindings } from './findingLevels.ts';
import TieList, { SystemField, TextField, type TieListProps } from './TieList.tsx';
import { MAX_COMMENT_LENGTH, MAX_MAPS, PROBLEM_MAX, formProblems } from './joinForm.ts';
import { EMPTY_JOIN_REQUEST } from './joinRequest.ts';
import { findingText } from './joinTexts.ts';
import type { JoinDraft } from './useJoinDraft.ts';

/** The value of "SilexGIS chooses" in a list of choices. */
const AUTO = 'auto';

const REASONS = ['already-ties', 'file-of-ties', 'survey-itself', 'above'];

type FullFormProps = Omit<TieListProps, 'request' | 'onChange' | 'errorAt'> & { draft: JoinDraft };

/**
 * Everything a join can be asked, each with one line on what it does. It edits the same request as
 * the short form; whatever is left alone stays SilexGIS's to choose, and the last check says what
 * it chose.
 */
export default function FullForm({ join, draft, ...ties }: FullFormProps) {
  const { t, i18n } = useTranslation();
  const request = draft.request ?? EMPTY_JOIN_REQUEST;
  const reading = join.reading;
  const chosen = join.check?.choices ?? null;
  const problems = formProblems(request);
  const set = (change: Partial<JoinRequest>, typing = false) => draft.edit({ ...request, ...change }, typing);

  /** What the form says of a field, else what the last check found at it or inside it. */
  const errorAt = (field: string): string | undefined => {
    const problem = problems[field];
    if (problem !== undefined) {
      return t(`pipelineJoin.full.wrong.${problem}`, { max: PROBLEM_MAX[problem] });
    }
    return draft.unsent
      ? undefined
      : fieldFindings(
          join,
          (found) => (field === 'ties' ? found === 'ties' : found === field || (found.startsWith(`${field}.`) && problems[found] === undefined)),
          (finding) => findingText(finding, t),
        );
  };

  const uploadDeclination = reading?.uploadDeclination ?? null;
  const known = uploadDeclination === null ? null : String(Math.round(uploadDeclination * 10_000) / 10_000);

  return (
    <Flex vertical gap={20} data-testid="join-full-form">
      <Section title={t('pipelineJoin.full.tiesTitle')}>
        <TieList join={join} request={request} onChange={draft.edit} errorAt={errorAt} {...ties} />
      </Section>

      <Places join={join} request={request} error={errorAt('place')} onChange={(place) => set({ place })} />

      <Section title={t('pipelineJoin.full.nest')} hint={t('pipelineJoin.full.nestHint')} error={errorAt('nest')}>
        <Radio.Group value={request.nest} onChange={(event) => set({ nest: event.target.value as boolean })} aria-label={t('pipelineJoin.full.nest')}>
          <Radio value={false}>{t('pipelineJoin.full.beside')}</Radio>
          <Radio value>{t('pipelineJoin.full.inside')}</Radio>
        </Radio.Group>
      </Section>

      <TextField
        label={t('pipelineJoin.full.folder')}
        hint={[t('pipelineJoin.full.folderHint'), request.folder == null && chosen?.folder ? t('pipelineJoin.full.folderNow', { folder: chosen.folder }) : '']
          .filter(Boolean)
          .join(' ')}
        value={request.folder === '' ? '/' : (request.folder ?? '')}
        onChange={(text) => set({ folder: text === '' ? null : text === '/' ? '' : text }, true)}
        error={errorAt('folder')}
        testId="join-folder"
      />

      <Section title={t('pipelineJoin.full.ownFixes')} hint={t('pipelineJoin.full.ownFixesHint')} error={errorAt('ownFixes')}>
        <Typography.Text>
          {(reading?.newFixes ?? 0) === 0 ? t('pipelineJoin.full.ownFixesNone') : t('pipelineJoin.full.ownFixesCount', { count: reading!.newFixes })}
          {reading?.caveProtected && (reading.newFixes ?? 0) > 0 && ` ${t('pipelineJoin.full.ownFixesProtected')}`}
        </Typography.Text>
        <Radio.Group
          value={request.ownFixes ?? AUTO}
          disabled={(reading?.newFixes ?? 0) === 0 && request.ownFixes == null}
          aria-label={t('pipelineJoin.full.ownFixes')}
          onChange={(event) => {
            const value = event.target.value as string;
            // A system goes with points that are kept, and is asked for with nothing else.
            set({ ownFixes: value === AUTO ? null : value, ...(value === 'keep' ? {} : { coordinateSystem: null }) });
          }}
          data-testid="join-own-fixes"
        >
          <Flex vertical gap={4}>
            <Radio value={AUTO}>{t('pipelineJoin.full.fixes.auto')}</Radio>
            <Radio value="comment">{t('pipelineJoin.full.fixes.comment')}</Radio>
            <Radio value="remove">{t('pipelineJoin.full.fixes.remove')}</Radio>
            <Radio value="keep">{t('pipelineJoin.full.fixes.keep')}</Radio>
          </Flex>
        </Radio.Group>
      </Section>
      {request.ownFixes === 'keep' && (
        <SystemField
          label={t('pipelineJoin.full.ownSystem')}
          hint={t('pipelineJoin.full.ownSystemHint')}
          value={request.coordinateSystem ?? ''}
          systems={[...new Set([...(reading?.projectSystems ?? []), ...(reading?.newSystems ?? [])])]}
          onChange={(text) => set({ coordinateSystem: text === '' ? null : text }, true)}
          error={errorAt('coordinateSystem')}
          testId="join-own-system"
        />
      )}

      <Flex vertical gap={4}>
        <TextField
          label={t('pipelineJoin.full.declination')}
          hint={t('pipelineJoin.full.declinationHint')}
          value={request.declination ?? ''}
          onChange={(text) => set({ declination: text === '' ? null : text }, true)}
          error={errorAt('declination')}
          numeric
          testId="join-declination"
        />
        {known !== null && (
          <Flex gap={8} align="center" wrap>
            <Typography.Text type="secondary">
              {t('pipelineJoin.full.declinationKnown', { value: formatFigure(uploadDeclination, i18n.language, 4) })}
            </Typography.Text>
            {request.declination !== known && (
              <Button size="small" onClick={() => set({ declination: known })} data-testid="join-declination-use">
                {t('pipelineJoin.full.declinationUse', { value: formatFigure(uploadDeclination, i18n.language, 4) })}
              </Button>
            )}
          </Flex>
        )}
      </Flex>

      <Maps join={join} request={request} errorAt={errorAt} onChange={(maps) => set({ maps })} />

      <Section error={errorAt('sketches')}>
        <Checkbox checked={request.sketches} disabled={(reading?.sketches ?? 0) === 0} onChange={(event) => set({ sketches: event.target.checked })}>
          {t('pipelineJoin.full.sketches')}
        </Checkbox>
        <Typography.Text type="secondary">{t('pipelineJoin.full.sketchesCount', { number: reading?.sketches ?? 0 })}</Typography.Text>
      </Section>

      <TextField
        label={t('pipelineJoin.full.comment')}
        hint={t('pipelineJoin.full.commentHint')}
        value={request.comment ?? ''}
        onChange={(text) => set({ comment: text === '' ? null : text }, true)}
        error={errorAt('comment')}
        maxLength={MAX_COMMENT_LENGTH}
        testId="join-comment"
      />

      {Object.keys(problems).length > 0 && (
        <Alert type="info" showIcon title={t('pipelineJoin.full.incomplete')} data-testid="join-incomplete" />
      )}
    </Flex>
  );
}

function Section({ title, hint, error, children }: { title?: string; hint?: string; error?: string; children: ReactNode }) {
  return (
    <Flex vertical gap={4}>
      {title && <Typography.Text strong>{title}</Typography.Text>}
      {hint && <Typography.Text type="secondary">{hint}</Typography.Text>}
      {children}
      {error && <Typography.Text type="danger">{error}</Typography.Text>}
    </Flex>
  );
}

/** Which survey of the project gets the line that reads the new one, with the reason each is offered. */
function Places({
  join,
  request,
  error,
  onChange,
}: {
  join: PipelineJoin;
  request: JoinRequest;
  error: string | undefined;
  onChange: (place: JoinRequest['place']) => void;
}) {
  const { t } = useTranslation();
  const { data } = useJoinPlaces(join, true);
  const keyOf = (place: { file: string; survey: string }) => `${place.survey}\n${place.file}`;
  const say = (place: { file: string; survey: string }) =>
    place.survey === '' ? t('pipelineJoin.full.placeTop', { file: place.file }) : t('pipelineJoin.full.placeIn', { survey: place.survey, file: place.file });
  const offered = data ?? [];
  const held = request.place ?? null;
  // One chosen before that the last check no longer offers is still what is asked for, so it is shown.
  const gone = held !== null && !offered.some((place) => keyOf(place) === keyOf(held)) ? [{ ...held, reason: '' }] : [];
  const now = join.check?.choices?.place ?? null;
  return (
    <Section title={t('pipelineJoin.full.place')} hint={t('pipelineJoin.full.placeHint')} error={error}>
      <Radio.Group
        value={held === null ? AUTO : keyOf(held)}
        aria-label={t('pipelineJoin.full.place')}
        onChange={(event) => {
          const place = [...offered, ...gone].find((one) => keyOf(one) === event.target.value);
          onChange(place === undefined ? null : { file: place.file, survey: place.survey });
        }}
        style={{ maxHeight: 320, overflow: 'auto' }}
        data-testid="join-places"
      >
        <Flex vertical gap={4}>
          <Radio value={AUTO}>
            {held === null && now !== null ? t('pipelineJoin.full.placeAutoNow', { place: say(now) }) : t('pipelineJoin.full.placeAuto')}
          </Radio>
          {[...offered, ...gone].map((place) => (
            <Radio key={keyOf(place)} value={keyOf(place)}>
              <span style={{ overflowWrap: 'anywhere' }}>{say(place)}</span>{' '}
              {REASONS.includes(place.reason) && <Typography.Text type="secondary">— {t(`pipelineJoin.full.reasons.${place.reason}`)}</Typography.Text>}
            </Radio>
          ))}
        </Flex>
      </Radio.Group>
      {offered.length === 0 && <Typography.Text type="secondary">{t('pipelineJoin.full.placesLater')}</Typography.Text>}
    </Section>
  );
}

function Maps({
  join,
  request,
  errorAt,
  onChange,
}: {
  join: PipelineJoin;
  request: JoinRequest;
  errorAt: (field: string) => string | undefined;
  onChange: (maps: JoinRequest['maps']) => void;
}) {
  const { t } = useTranslation();
  const maps = request.maps ?? [];
  const added = join.reading?.newMaps ?? [];
  const project = join.reading?.projectMaps ?? [];
  const replace = (index: number, change: Partial<(typeof maps)[number]>) => onChange(maps.map((map, at) => (at === index ? { ...map, ...change } : map)));
  const options = (names: JoinMapName[]) => names.map((map) => ({ value: map.name, label: map.name, map }));
  const choose = (index: number, member: 'map' | 'into', names: JoinMapName[], label: string) => (
    <Select<string, { value: string; label: string; map: JoinMapName }>
      showSearch
      optionFilterProp="label"
      aria-label={label}
      value={maps[index]![member] || undefined}
      placeholder={label}
      onChange={(name) => replace(index, { [member]: name })}
      options={options(names)}
      optionRender={({ data }) => (
        <Flex vertical>
          <span>{data.map.name}</span>
          <Typography.Text type="secondary">
            {[data.map.file, data.map.projection].filter(Boolean).join(' · ')} {data.map.holdsScraps && <Tag>{t('pipelineJoin.full.mapOfDrawings')}</Tag>}
          </Typography.Text>
        </Flex>
      )}
      style={{ flex: '1 1 220px', minWidth: 0 }}
      data-testid={`join-map-${index}-${member}`}
    />
  );
  return (
    <Section title={t('pipelineJoin.full.maps')} hint={t('pipelineJoin.full.mapsHint')} error={errorAt('maps')}>
      {maps.map((_, index) => (
        <Flex key={index} vertical gap={4}>
          <Flex gap={8} align="center" wrap>
            {choose(index, 'map', added, t('pipelineJoin.full.map'))}
            <span>{t('pipelineJoin.full.mapInto')}</span>
            {choose(index, 'into', project, t('pipelineJoin.full.mapInto'))}
            <Button
              size="small"
              danger
              icon={<DeleteOutlined />}
              aria-label={t('pipelineJoin.full.mapRemove', { n: index + 1 })}
              onClick={() => onChange(maps.filter((__, at) => at !== index))}
            />
          </Flex>
          {errorAt(`maps[${index}]`) && <Typography.Text type="danger">{errorAt(`maps[${index}]`)}</Typography.Text>}
        </Flex>
      ))}
      {added.length === 0 || project.length === 0 ? (
        <Typography.Text type="secondary">{t(added.length === 0 ? 'pipelineJoin.full.mapsNone' : 'pipelineJoin.full.mapsNoneProject')}</Typography.Text>
      ) : (
        <div>
          <Button
            size="small"
            disabled={maps.length >= MAX_MAPS}
            onClick={() => onChange([...maps, { map: added.length === 1 ? added[0]!.name : '', into: '' }])}
            data-testid="join-add-map"
          >
            {t('pipelineJoin.full.mapAdd')}
          </Button>
        </div>
      )}
    </Section>
  );
}
