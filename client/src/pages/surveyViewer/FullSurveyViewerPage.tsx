// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState, type ReactNode } from 'react';
import { Alert, Flex, Skeleton } from 'antd';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import {
  isUnknownPublicLink,
  surveyModelReadableByViewer,
  useCave,
  usePublicSurveyUpload,
  useSurveyModel,
  useSurveyUpload,
  viewerModelOf,
  type ViewerModel,
} from '../../api/hooks.ts';
import HiddenPageTitle from '../../components/a11y/HiddenPageTitle.tsx';
import Button from '../../components/Button.tsx';
import SecondViewerWindow from '../../components/caveview/SecondViewerWindow.tsx';
import { useFirstAddress } from '../../components/surveyUploads/viewer/useFirstAddress.ts';
import { resumeFromOpener } from '../../caveview/fullSurveyViewer.ts';
import type { SurveyViewerResume } from '../../caveview/surveyViewerHost.ts';

/**
 * The second survey viewer's whole interface in a window of its own (`/survey-viewer/:kind/:id`),
 * opened from a place that shows the survey: a survey model (`model`) or the model an upload's run
 * produced (`upload`).
 *
 * <b>The address names what is shown and nothing else.</b> The window asks the server for the
 * survey by the same id the pop-out window and the upload's pages already carry, and the server
 * decides, as everywhere, whether this account may see it — a model of a cave whose location is
 * withheld answers 404 here as it does there. Where the reader was is handed over by the window
 * that opened this one, never through the address; a window reloaded, or opened by hand, opens at
 * the model's own view.
 *
 * Signed-in only, chrome-less like the pop-out panels: the viewer is the whole window.
 */
export default function FullSurveyViewerPage() {
  const { t } = useTranslation();
  const { kind, id } = useParams<{ kind: string; id: string }>();
  // Asked once per page: the window that opened this one answers once.
  const [resume] = useState(() => resumeFromOpener());

  if (kind === 'model' && id) {
    return <ModelWindow id={id} resume={resume} />;
  }
  if (kind === 'upload' && id) {
    return <UploadWindow id={id} resume={resume} />;
  }
  return <WindowFrame name={null} notice={<Alert type="warning" showIcon title={t('panel.unknown')} />} />;
}

interface WindowProps {
  id: string;
  resume: Promise<SurveyViewerResume | null>;
}

/** A survey model, titled by its cave and its own name. */
function ModelWindow({ id, resume }: WindowProps) {
  const { t } = useTranslation();
  const { data: model, isPending, error, refetch } = useSurveyModel(id);
  const { data: cave } = useCave(model?.caveId ?? undefined);
  if (isPending) {
    return <WindowFrame name={null} />;
  }
  if (error || !model) {
    return <WindowFrame name={null} notice={<ReadNotice error={error} onRetry={() => void refetch()} />} />;
  }
  const name = cave ? `${cave.name} — ${model.name}` : model.name;
  if (!surveyModelReadableByViewer(model)) {
    return <WindowFrame name={name} notice={<Alert type="warning" showIcon title={t('caveview.viewer.window.cannotShow')} />} />;
  }
  return <WindowFrame name={name} model={model} resume={resume} />;
}

/** The model an upload's run produced, titled by the cave and the upload's survey. */
function UploadWindow({ id, resume }: WindowProps) {
  const { t } = useTranslation();
  const { data: upload, isPending, error, refetch } = useSurveyUpload(id);
  // The first address seen is kept: the upload is read again while its run settles, and each read
  // signs the file's address again, which is no reason to read the file again.
  const model = useFirstAddress(upload ? viewerModelOf(upload.artefacts) : null);
  if (isPending) {
    return <WindowFrame name={null} />;
  }
  if (error || !upload) {
    return <WindowFrame name={null} notice={<ReadNotice error={error} onRetry={() => void refetch()} />} />;
  }
  const name = `${upload.cave.name} — ${upload.survey.title}`;
  if (model === null) {
    return <WindowFrame name={name} notice={<Alert type="info" showIcon title={t('caveview.viewer.window.noModel')} />} />;
  }
  return <WindowFrame name={name} model={model} resume={resume} />;
}

/**
 * The same window for a reader of an upload's public link (`/p/survey/:token/full`), opened from the
 * link's page. It is read by the link's token through the link's own answer, so a link that is wrong,
 * withdrawn or no longer allowed answers here as on the link's other pages; no account is asked for.
 */
export function PublicFullSurveyViewerPage() {
  const { token } = useParams<{ token: string }>();
  const [resume] = useState(() => resumeFromOpener());
  const { data: view, isPending, error, refetch } = usePublicSurveyUpload(token);
  const model = useFirstAddress(view ? viewerModelOf(view.artefacts) : null);
  const { t } = useTranslation();
  if (isPending && !error) {
    return <WindowFrame name={null} />;
  }
  if (error || !view) {
    const gone = isUnknownPublicLink(error) || (error instanceof ApiError && (error.status === 403 || error.status === 401));
    return (
      <WindowFrame
        name={null}
        notice={
          <Alert
            type={gone ? 'warning' : 'error'}
            showIcon
            data-testid="survey-viewer-window-unavailable"
            title={gone ? t('caveview.viewer.window.unavailable') : t('caveview.viewer.window.loadFailed')}
            action={gone ? undefined : <Button onClick={() => void refetch()}>{t('common.retry')}</Button>}
          />
        }
      />
    );
  }
  const name = `${view.caveName} — ${view.title}`;
  if (model === null) {
    return <WindowFrame name={name} notice={<Alert type="info" showIcon title={t('caveview.viewer.window.noModel')} />} />;
  }
  return <WindowFrame name={name} model={model} resume={resume} />;
}

/** A read that failed: gone or withheld, worded as such; anything else, with a way to ask again. */
function ReadNotice({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  const { t } = useTranslation();
  const missing = error instanceof ApiError && (error.status === 404 || error.status === 403);
  return (
    <Alert
      type={missing ? 'warning' : 'error'}
      showIcon
      data-testid="survey-viewer-window-unavailable"
      title={missing ? t('caveview.viewer.window.unavailable') : t('caveview.viewer.window.loadFailed')}
      action={missing ? undefined : <Button onClick={onRetry}>{t('common.retry')}</Button>}
    />
  );
}

/**
 * The window: its title names the survey, and the viewer fills it. The page's own title is the
 * browser window's, since a window of its own shows nothing else to tell it apart by.
 */
function WindowFrame({
  name,
  model,
  resume,
  notice,
}: {
  name: string | null;
  model?: ViewerModel;
  resume?: Promise<SurveyViewerResume | null>;
  notice?: ReactNode;
}) {
  const { t } = useTranslation();
  const title = name === null ? t('panel.viewer3dTitle') : t('caveview.viewer.window.title', { name });
  useEffect(() => {
    const before = document.title;
    document.title = title;
    return () => {
      document.title = before;
    };
  }, [title]);
  return (
    <Flex vertical style={{ height: '100vh' }} data-testid="survey-viewer-window-page">
      <HiddenPageTitle>{title}</HiddenPageTitle>
      {model !== undefined && resume !== undefined ? (
        <div style={{ flex: 1, minHeight: 0 }}>
          <SecondViewerWindow model={model} resume={resume} />
        </div>
      ) : notice !== undefined ? (
        <div style={{ padding: 16 }}>{notice}</div>
      ) : (
        <Skeleton active paragraph={{ rows: 6 }} style={{ padding: 16 }} />
      )}
    </Flex>
  );
}
