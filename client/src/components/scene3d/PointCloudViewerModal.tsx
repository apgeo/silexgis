// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Alert, Checkbox, Flex, Modal, Radio, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { coarsePointer } from '../../map/pointer.ts';
import { importWithRetry } from '../../codeLoading.ts';
import { defaultColoring } from '../../scene3d/pointCloudColoring.ts';
import { pointCloudDetailInForce } from '../../scene3d/pointCloudDetail.ts';
import type {
  Scene3DLocalScan,
  Scene3DMeasurement,
  Scene3DPointCloudColoring,
  Scene3DPointCloudStatus,
  Scene3DScanPoint,
  Scene3DScanSurvey,
} from '../../scene3d/scene3dEngine.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';

interface PointCloudViewerModalProps {
  open: boolean;
  /** The signed address of the tileset's root, as the server handed it out. */
  tilesetUrl: string;
  name: string;
  /** Whether the tiles carry a recorded colour, and a return strength: which colourings are offered. */
  hasRgb: boolean;
  hasIntensity: boolean;
  onClose(): void;
  /**
   * Point picking, for a viewer opened to place the scan: while `active`, a click on the cloud
   * takes the point under the pointer in the tiles' own metres and hands it to `onPick`; `marks`
   * are drawn on the cloud so the points already paired can be seen. The measure is put away
   * while picking is on, since both are a click on the cloud.
   */
  picking?: {
    active: boolean;
    marks: readonly Scene3DScanPoint[];
    onPick(point: Scene3DScanPoint): void;
  };
  /** Drawn beside the cloud: what the viewer was opened for, when that is more than looking. */
  aside?: ReactNode;
  /**
   * The scan's centreline — the scanner's path, simplified — in the tiles' own metres, drawn
   * through the cloud with a switch to hide it. Left out when the scan has none or the viewer may
   * not see it.
   */
  centreline?: readonly Scene3DScanPoint[];
  /**
   * The cave's survey, drawn through the cloud in the tiles' own metres, with whatever its owner
   * puts in the bar to choose it by. Left out when the viewer was opened for something else.
   */
  survey?: {
    /** Null while there is none to draw, and while it is hidden. */
    drawn: Scene3DScanSurvey | null;
    /** The stations whose names stand beside them. */
    labels: readonly string[];
    /** A station to take the camera to; every new object is a new journey. */
    goTo?: { station: string };
    /** A click fell on this station. */
    onPick(station: string): void;
    controls: ReactNode;
  };
}

const COLORING_LABEL_KEYS: Record<Scene3DPointCloudColoring, string> = {
  rgb: 'scene3d.pointCloud.colorByRgb',
  intensity: 'scene3d.pointCloud.colorByIntensity',
  height: 'scene3d.pointCloud.colorByHeight',
};

/**
 * A scan on its own, over the whole window: the local scene with no globe, the cloud in its own
 * metres, orbit by dragging, colour by what the file carries or by height.
 *
 * Built and destroyed with the modal rather than kept, because the scene holds a 3D drawing
 * context and a browser keeps only a handful of those alive — the map and the 3D view draw from
 * the same small budget. The engine module is loaded on demand for the same reason it is
 * everywhere else: it is the one heavy library of the application and a cave page that never
 * opens a scan must not pay for it.
 */
export default function PointCloudViewerModal({
  open,
  tilesetUrl,
  name,
  hasRgb,
  hasIntensity,
  onClose,
  picking,
  aside,
  centreline,
  survey,
}: PointCloudViewerModalProps) {
  const { t, i18n } = useTranslation();
  const pointDetail = useUiPrefsStore((s) => s.pointDetail);
  // The surface is state rather than a ref: the modal mounts its content a tick after it opens,
  // so an effect keyed on `open` alone runs before there is an element to draw into. Keyed on
  // the element, the scene is built when the surface appears and destroyed when it goes.
  const [surface, setSurface] = useState<HTMLDivElement | null>(null);
  const scene = useRef<Scene3DLocalScan | null>(null);
  const [status, setStatus] = useState<Scene3DPointCloudStatus | undefined>(undefined);
  const [renderError, setRenderError] = useState<string | null>(null);
  const [coloring, setColoring] = useState<Scene3DPointCloudColoring>(() => defaultColoring(hasRgb, hasIntensity));
  const [measuring, setMeasuring] = useState(false);
  const [measurement, setMeasurement] = useState<Scene3DMeasurement | undefined>(undefined);
  const [showCentreline, setShowCentreline] = useState(true);
  // The pick handler is read through a ref so the scene, built once, always calls the latest one.
  const onPick = useRef(picking?.onPick);
  onPick.current = picking?.onPick;
  const onSurveyPick = useRef(survey?.onPick);
  onSurveyPick.current = survey?.onPick;

  useEffect(() => {
    if (!open || !surface) {
      return;
    }
    const element = surface;
    let cancelled = false;
    let built: Scene3DLocalScan | null = null;
    setStatus('loading');
    setRenderError(null);
    setMeasuring(false);
    setMeasurement(undefined);
    void (async () => {
      // A viewer whose code did not arrive is a scan that could not be shown, which the dialog already
      // says, rather than a spinner left turning for good.
      const code = await importWithRetry(() => import('../../scene3d/scene3dContext.ts')).catch(() => null);
      if (cancelled) {
        return;
      }
      if (!code) {
        setStatus('failed');
        return;
      }
      try {
        built = code.createLocalScan3D(element);
      } catch {
        setStatus('failed');
        return;
      }
      scene.current = built;
      built.subscribeRenderError((message) => setRenderError(message));
      built.subscribeMeasurement((next) => setMeasurement(next));
      built.subscribePick((point) => onPick.current?.(point));
      built.subscribeSurveyPick((station) => onSurveyPick.current?.(station));
      try {
        await built.load({
          url: tilesetUrl,
          detail: pointCloudDetailInForce(useUiPrefsStore.getState().pointDetail, coarsePointer()),
          style: { colorBy: defaultColoring(hasRgb, hasIntensity) },
        });
        if (!cancelled) {
          setStatus('loaded');
        }
      } catch {
        if (!cancelled) {
          setStatus('failed');
        }
      }
    })();
    return () => {
      cancelled = true;
      scene.current = null;
      built?.destroy();
    };
    // The address and the colouring are read once at build: a new signed address for the same
    // tiles is not a reason to rebuild a scene, and the colouring is applied through setStyle.
    // eslint-disable-next-line react-hooks/exhaustive-deps -- rebuilt only when opened or the surface changes
  }, [open, surface]);

  // The detail setting changes while a scan is open — Settings in another tab — and the scene
  // takes the new pair without a reload.
  useEffect(() => {
    scene.current?.setDetail(pointCloudDetailInForce(pointDetail, coarsePointer()));
  }, [pointDetail]);

  const pickingActive = picking?.active === true;
  const marks = picking?.marks;
  useEffect(() => {
    if (status !== 'loaded') {
      return;
    }
    scene.current?.setPicking(pickingActive);
    if (pickingActive) {
      setMeasuring(false);
    }
  }, [pickingActive, status]);
  useEffect(() => {
    if (status === 'loaded' && marks) {
      scene.current?.setMarks(marks);
    }
  }, [marks, status]);
  useEffect(() => {
    if (status === 'loaded' && centreline) {
      scene.current?.setCentreline(showCentreline ? centreline : []);
    }
  }, [centreline, showCentreline, status]);

  const surveyDrawn = survey?.drawn;
  const surveyLabels = survey?.labels;
  const surveyGoTo = survey?.goTo;
  useEffect(() => {
    if (status === 'loaded' && surveyDrawn !== undefined) {
      scene.current?.setSurvey(surveyDrawn);
    }
  }, [surveyDrawn, status]);
  useEffect(() => {
    if (status === 'loaded' && surveyLabels) {
      scene.current?.setSurveyLabels(surveyLabels);
    }
  }, [surveyLabels, status]);
  useEffect(() => {
    if (status === 'loaded' && surveyGoTo) {
      scene.current?.goToSurveyStation(surveyGoTo.station);
    }
  }, [surveyGoTo, status]);

  const choose = (next: Scene3DPointCloudColoring) => {
    setColoring(next);
    scene.current?.setStyle({ colorBy: next });
  };

  const toggleMeasure = () => {
    const next = !measuring;
    setMeasuring(next);
    scene.current?.setMeasuring(next);
  };

  // What the measure has to say: where it stands until two points are taken, then the metres
  // between them — to the centimetre, which is finer than a scan's registration and as fine as
  // anybody reads a passage width.
  const measureReadout = !measuring
    ? null
    : measurement?.points === 2 && measurement.distanceM !== undefined
      ? t('scene3d.pointCloud.measureDistance', {
          metres: new Intl.NumberFormat(i18n.language, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(
            measurement.distanceM,
          ),
        })
      : measurement?.points === 1
        ? t('scene3d.pointCloud.measureFirstPoint')
        : t('scene3d.pointCloud.measureHint');

  const offered: Scene3DPointCloudColoring[] = [
    ...(hasRgb ? (['rgb'] as const) : []),
    ...(hasIntensity ? (['intensity'] as const) : []),
    'height',
  ];

  return (
    <Modal
      open={open}
      onCancel={onClose}
      footer={null}
      width="min(1200px, 95vw)"
      destroyOnHidden
      title={t('scene3d.pointCloud.viewerTitle', { name })}
    >
      {/* The id is on the content, not the dialog: the dialog's root is a box-less wrapper that
          a test cannot see, and the content is what a person sees. */}
      <Flex vertical gap={8} data-testid="point-cloud-viewer">
        <Flex gap={12} align="center" wrap>
          <Typography.Text>{t('scene3d.pointCloud.colorBy')}</Typography.Text>
          <Radio.Group
            optionType="button"
            size="small"
            value={coloring}
            onChange={(event) => choose(event.target.value as Scene3DPointCloudColoring)}
            options={offered.map((value) => ({ value, label: t(COLORING_LABEL_KEYS[value]) }))}
            data-testid="point-cloud-color-by"
          />
          <Button size="small" onClick={() => scene.current?.viewAll()} data-testid="point-cloud-view-all">
            {t('scene3d.pointCloud.viewAll')}
          </Button>
          <Button
            size="small"
            type={measuring ? 'primary' : 'default'}
            aria-pressed={measuring}
            disabled={status !== 'loaded' || pickingActive}
            onClick={toggleMeasure}
            data-testid="point-cloud-measure"
          >
            {t(measuring ? 'scene3d.pointCloud.measureOff' : 'scene3d.pointCloud.measure')}
          </Button>
          {centreline !== undefined && centreline.length >= 2 && (
            <Checkbox
              checked={showCentreline}
              onChange={(event) => setShowCentreline(event.target.checked)}
              data-testid="point-cloud-centreline"
            >
              {t('scene3d.pointCloud.centreline')}
            </Checkbox>
          )}
          {survey?.controls}
          {measureReadout !== null && (
            <Typography.Text data-testid="point-cloud-measure-readout" aria-live="polite">
              {measureReadout}
            </Typography.Text>
          )}
          <Typography.Text type="secondary" className="hint-text">
            {t('scene3d.pointCloud.localFrameHint')}
          </Typography.Text>
        </Flex>
        {status === 'failed' && (
          <Alert type="error" showIcon title={t('scene3d.pointCloud.failed')} data-testid="point-cloud-failed" />
        )}
        {renderError !== null && (
          <Alert type="error" showIcon title={t('scene3d.pointCloud.renderFailed', { message: renderError })} />
        )}
        <Flex gap={12} wrap>
        <div
          style={{
            position: 'relative',
            height: '70vh',
            flex: '1 1 480px',
            minWidth: 0,
            background: '#101014',
            cursor: pickingActive ? 'crosshair' : undefined,
          }}
        >
          <div
            ref={setSurface}
            data-testid="point-cloud-surface"
            data-status={status ?? ''}
            style={{ position: 'absolute', inset: 0 }}
          />
          {status === 'loading' && (
            <Flex
              align="center"
              justify="center"
              gap={8}
              style={{ position: 'absolute', inset: 0, pointerEvents: 'none', color: '#fff' }}
            >
              <Spin />
              <Typography.Text style={{ color: '#fff' }}>{t('scene3d.pointCloud.loading')}</Typography.Text>
            </Flex>
          )}
        </div>
        {aside !== undefined && <div style={{ flex: '0 1 380px', minWidth: 0 }}>{aside}</div>}
        </Flex>
      </Flex>
    </Modal>
  );
}
