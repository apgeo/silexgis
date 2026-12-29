// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useMemo, useState } from 'react';
import { Alert, Card, Drawer, Flex, Segmented, Spin, Typography, theme } from 'antd';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { pipelineArtefactUrl } from '../../../api/download.ts';
import {
  joinReadingKey,
  joinStationsAtPath,
  queryKeys,
  useSurveyUpload,
  viewerModelOf,
  type JoinRequest,
  type JoinSide,
  type PipelineJoin,
  type ViewerModel,
} from '../../../api/hooks.ts';
import type { PickedModelPart } from '../../../caveview/modelParts.ts';
import { useSurveyViewerChoice, type SurveyViewerChoice } from '../../../caveview/useSurveyViewerChoice.ts';
import { webglAvailable } from '../../../caveview/webglAvailable.ts';
import { useCoarsePointer } from '../../../hooks/useCoarsePointer.ts';
import { useIsMobile } from '../../../hooks/useIsMobile.ts';
import { formatSize } from '../../attachments/fileFormat.ts';
import Button from '../../Button.tsx';
import SurveyViewer from '../../caveview/SurveyViewer.tsx';
import SurveyViewerSwitch from '../../caveview/SurveyViewerSwitch.tsx';
import BuildFirstButton from './BuildFirstButton.tsx';
import { lastPartOf, nearbyPaths, rowPathOf, viewerPathOf } from './joinNames.ts';
import { tiedStations } from './joinRequest.ts';
import { useAccountFile } from './useAccountFile.ts';
import { MODELS_ID, type JoinModel, type JoinModelsView } from './useJoinModels.ts';

const VIEWER_HEIGHT = 460;
/** The smallest thing a finger is sure to hit. */
const FINGER_PX = 44;

/**
 * The surveys of a join in 3D, to point at the station that would otherwise be looked for in the
 * list. Pressing a station changes nothing: it is named under the model with a button to use it, so
 * turning the model can never change a tie.
 *
 * One model is on screen at a time, because each viewer holds a drawing context and a page may hold
 * only a few. The view of the one turned away from is not kept: it is drawn afresh.
 *
 * On a phone the model covers the window, and nothing of it is read before it is asked for.
 */
export default function JoinModels({
  join,
  request,
  view,
  onUse,
  onSearch,
}: {
  join: PipelineJoin;
  request: JoinRequest | null;
  view: JoinModelsView;
  onUse: (side: JoinSide, name: string) => void;
  onSearch: (side: JoinSide, text: string) => void;
}) {
  const { t } = useTranslation();
  const phone = useIsMobile();
  const choice = useSurveyViewerChoice('joinPick');
  const [drawable] = useState(webglAvailable);
  const { data: upload } = useSurveyUpload(join.uploadId);
  const added = upload ? viewerModelOf(upload.artefacts) : null;
  const addedSize = upload?.artefacts.find((artefact) => artefact.contentUrl !== null && artefact.contentUrl === added?.modelUrl)?.sizeBytes;
  const joined = join.trial?.status === 'succeeded' && join.trial.modelArtefactId !== null;
  const shown = view.shown === 'joined' && !joined ? 'project' : view.shown;

  const tabs = (
    <Flex gap={8} wrap align="center" justify="space-between">
      <Segmented<JoinModel>
        aria-label={t('pipelineJoin.models')}
        value={shown}
        onChange={view.turnTo}
        options={[
          { value: 'new', label: t('pipelineJoin.modelNew') },
          { value: 'project', label: t('pipelineJoin.modelProject') },
          ...(joined ? [{ value: 'joined' as const, label: t('pipelineJoin.modelJoined') }] : []),
        ]}
        data-testid="join-model-tabs"
      />
      <SurveyViewerSwitch choice={choice} />
    </Flex>
  );
  const pane = (
    <ModelPane
      key={shown}
      join={join}
      shown={shown}
      added={added}
      addedKnown={upload !== undefined}
      request={request}
      view={view}
      choice={choice}
      fills={phone}
      onUse={onUse}
      onSearch={(side, text) => {
        // The list is behind the model on a phone.
        view.close();
        onSearch(side, text);
      }}
    />
  );

  return (
    <Card size="small" title={t('pipelineJoin.models')} data-testid="join-models" id={MODELS_ID}>
      {!drawable ? (
        <Alert type="info" showIcon title={t('pipelineJoin.no3d')} data-testid="join-no-3d" />
      ) : phone ? (
        <>
          <Flex vertical gap={8}>
            {tabs}
            <Button onClick={() => view.show(shown)} style={{ minHeight: FINGER_PX }} data-testid="join-open-3d">
              {shown === 'new' && addedSize ? t('pipelineJoin.open3d', { size: formatSize(addedSize) }) : t('pipelineJoin.open3dNoSize')}
            </Button>
          </Flex>
          <Drawer
            open={view.opened}
            onClose={view.close}
            placement="bottom"
            size={'100dvh' as never}
            title={tabs}
            destroyOnHidden
            styles={{ body: { padding: 0, display: 'flex', flexDirection: 'column' } }}
            data-testid="join-model-window"
          >
            {pane}
          </Drawer>
        </>
      ) : (
        <Flex vertical gap={8}>
          {tabs}
          {pane}
        </Flex>
      )}
    </Card>
  );
}

/** A build's model as the viewers take it: its name without the ending, and the format the ending names. */
function modelOfBuild(url: string, fileName: string): ViewerModel {
  return {
    modelUrl: url,
    name: fileName.replace(/\.[^./]+$/, '') || 'survey',
    format: /\.lox$/i.test(fileName) ? 'lox' : 'survex3d',
  };
}

function ModelPane({
  join,
  shown,
  added,
  addedKnown,
  request,
  view,
  choice,
  fills,
  onUse,
  onSearch,
}: {
  join: PipelineJoin;
  shown: JoinModel;
  added: ViewerModel | null;
  /** Whether the upload has been read, so that a missing model is known to be missing. */
  addedKnown: boolean;
  request: JoinRequest | null;
  view: JoinModelsView;
  choice: SurveyViewerChoice;
  fills: boolean;
  onUse: (side: JoinSide, name: string) => void;
  onSearch: (side: JoinSide, text: string) => void;
}) {
  const { t } = useTranslation();
  const { token } = theme.useToken();
  const build = shown === 'project' ? join.before : shown === 'joined' ? join.trial : null;
  const file = useAccountFile(build?.modelArtefactId ? pipelineArtefactUrl(build.runId, build.modelArtefactId) : null);
  const builtUrl = file.url;
  const builtName = build?.modelFileName ?? '';
  // The same object while the file is the same, so that nothing around it makes the viewer start again.
  const built = useMemo(() => (builtUrl === null ? null : modelOfBuild(builtUrl, builtName)), [builtUrl, builtName]);
  const model = shown === 'new' ? added : built;
  const waits = shown === 'new' ? !addedKnown : build?.modelArtefactId != null && !file.failed;

  const [stations, setStations] = useState<readonly string[]>([]);
  const [picked, setPicked] = useState<readonly string[]>([]);
  // The joined model holds the project as it was, so its tie is looked for at the project's station.
  const side: JoinSide = shown === 'new' ? 'new' : 'project';
  const tied = tiedStations(request, side);
  const tiedKey = tied.join('\n');
  const asked = view.focus?.model === shown ? view.focus : null;
  const wanted = asked?.name ?? tied[0];

  const focusRequest = useMemo(() => {
    const ref = wanted === undefined ? null : viewerPathOf(side, wanted, stations);
    return ref === null ? undefined : { kind: 'station' as const, ref };
    // Asked again for the same station: the new object of the asking is what makes a new flight.
    // oxlint-disable-next-line react-hooks/exhaustive-deps
  }, [asked, wanted, side, stations]);
  const marks = useMemo(
    () =>
      tiedKey === ''
        ? []
        : tiedKey.split('\n').flatMap((name) => {
            const station = viewerPathOf(side, name, stations);
            return station === null ? [] : [{ station, label: name, color: token.colorError }];
          }),
    [tiedKey, side, stations, token.colorError],
  );

  const pick = useCallback((part: PickedModelPart) => {
    const { station, fromStation, toStation } = part.anchor;
    setPicked([station, fromStation, toStation].filter((path): path is string => path !== undefined));
  }, []);

  if (model === null) {
    return waits ? (
      <Flex gap={8} align="center" style={{ padding: 16 }}>
        <Spin size="small" /> {t('pipelineJoin.loading3d')}
      </Flex>
    ) : (
      <Alert
        type="info"
        showIcon
        title={t(file.failed ? 'pipelineJoin.modelFailed' : 'pipelineJoin.noModel')}
        action={shown === 'project' && !file.failed ? <BuildFirstButton join={join} testId="join-build-first-model" /> : undefined}
        data-testid="join-no-model"
      />
    );
  }

  const missing = asked !== null && stations.length > 0 && viewerPathOf(side, asked.name, stations) === null;
  return (
    <div style={fills ? { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' } : undefined} data-testid={`join-model-${shown}`}>
      {shown === 'project' && join.before?.sameCommit === false && <Alert type="warning" showIcon title={t('pipelineJoin.olderModel')} data-testid="join-older-model" />}
      {missing && <Typography.Text type="warning">{t('pipelineJoin.notInModel', { name: asked.name })}</Typography.Text>}
      <div style={fills ? { flex: 1, minHeight: 0 } : undefined}>
        <SurveyViewer
          choice={choice}
          place="joinPick"
          model={model}
          height={fills ? '100%' : VIEWER_HEIGHT}
          toolbar={!fills}
          stationCard={false}
          onStationsLoaded={setStations}
          onPartPick={shown === 'joined' ? undefined : pick}
          focusRequest={focusRequest}
          stationMarks={marks}
        />
      </div>
      {shown !== 'joined' && (
        <PickBar join={join} side={shown} picked={picked} stations={stations} tied={tied} onPick={setPicked} onUse={onUse} onSearch={onSearch} />
      )}
    </div>
  );
}

/** Names the station that was pressed, and offers to use it. */
function PickBar({
  join,
  side,
  picked,
  stations,
  tied,
  onPick,
  onUse,
  onSearch,
}: {
  join: PipelineJoin;
  side: JoinSide;
  /** One path for a station, two for a leg. */
  picked: readonly string[];
  stations: readonly string[];
  tied: readonly string[];
  onPick: (paths: readonly string[]) => void;
  onUse: (side: JoinSide, name: string) => void;
  onSearch: (side: JoinSide, text: string) => void;
}) {
  const { t } = useTranslation();
  const finger = useCoarsePointer();
  const one = picked.length === 1 ? picked[0]! : null;
  const path = one === null ? '' : rowPathOf(side, one);
  const found = useQuery({
    queryKey: [...queryKeys.pipelineJoinStations(join.id, joinReadingKey(join)), side, 'at', path],
    queryFn: () => joinStationsAtPath(join.id, side, path),
    enabled: one !== null,
    staleTime: Infinity,
  });
  const row = found.data?.length === 1 ? found.data[0]! : null;
  const beside = one !== null && finger ? nearbyPaths(one, stations) : [];
  const tall = finger ? { minHeight: FINGER_PX } : undefined;
  const choices = (paths: readonly string[]) =>
    paths.map((each) => (
      <Button key={each} size={finger ? 'middle' : 'small'} style={{ ...tall, minWidth: finger ? FINGER_PX : undefined }} onClick={() => onPick([each])}>
        {lastPartOf(each)}
      </Button>
    ));

  return (
    <Flex vertical gap={8} style={{ padding: 8 }} role="group" aria-label={t('pipelineJoin.picked')} data-testid="join-pick-bar">
      {one === null && picked.length === 0 && <Typography.Text type="secondary">{t('pipelineJoin.pickHint')}</Typography.Text>}
      {picked.length === 2 && (
        <Flex gap={8} align="center" wrap data-testid="join-pick-leg">
          <Typography.Text>{t('pipelineJoin.legEnds')}</Typography.Text>
          {choices(picked)}
        </Flex>
      )}
      {one !== null && (
        <Flex gap={8} align="center" wrap role="status">
          {found.isPending ? (
            <Typography.Text>{t('pipelineJoin.picking', { name: path })}</Typography.Text>
          ) : found.isError ? (
            <Typography.Text type="danger">{t('pipelineJoin.stationsFailed')}</Typography.Text>
          ) : row !== null ? (
            <>
              <Typography.Text strong style={{ overflowWrap: 'anywhere' }} data-testid="join-picked">
                {row.name}
              </Typography.Text>
              {tied.includes(row.name) ? (
                <Typography.Text type="success">{t('pipelineJoin.inUse')}</Typography.Text>
              ) : (
                <Button
                  type="primary"
                  style={tall}
                  onClick={() => onUse(side, row.name)}
                  data-testid="join-use"
                >
                  {t('pipelineJoin.use')}
                </Button>
              )}
            </>
          ) : (
            <>
              <Typography.Text type="warning" data-testid="join-pick-unclear">
                {t(side === 'project' && join.before?.sameCommit === false && found.data.length === 0 ? 'pipelineJoin.onlyInModel' : 'pipelineJoin.ambiguous')}
              </Typography.Text>
              <Button style={tall} onClick={() => onSearch(side, lastPartOf(one))} data-testid="join-pick-search">
                {t('pipelineJoin.lookInList', { name: lastPartOf(one) })}
              </Button>
            </>
          )}
        </Flex>
      )}
      {beside.length > 0 && (
        <Flex gap={8} align="center" wrap data-testid="join-nearby">
          <Typography.Text type="secondary">{t('pipelineJoin.nearby')}</Typography.Text>
          {choices(beside)}
        </Flex>
      )}
    </Flex>
  );
}
