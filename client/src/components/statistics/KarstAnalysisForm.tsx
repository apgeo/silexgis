// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Form, InputNumber, Modal, Radio, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { ApiError } from '../../api/client.ts';
import { useStartKarstAnalysis, type KarstAnalyses, type KarstAnalysisRequest } from '../../api/hooks.ts';
import SurveyStationInput from '../caves/SurveyStationInput.tsx';

type Fields = NonNullable<KarstAnalysisRequest['parameters']>;

/** The analyses between two stations somebody chooses. */
const BETWEEN = ['equivalent-conductance', 'flow'];

const REFUSALS = [
  'karst_analysis.station_unknown',
  'karst_analysis.too_many_waiting',
  'karst_analysis.too_large',
  'karst_analysis.not_measured',
  'karstnet.not_enabled',
];

/** The values an analysis is first offered with; the members it does not take arrive as null, which no field may start from. */
const offered = (defaults: Fields) =>
  Object.fromEntries(Object.entries(defaults).filter(([, value]) => value !== null && value !== undefined)) as Fields;

/** Choosing an analysis of the passage network, what to run it with, and starting it. */
export default function KarstAnalysisForm({
  caveId,
  data,
  onClose,
}: {
  caveId: string;
  data: KarstAnalyses;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const start = useStartKarstAnalysis(caveId);
  const [form] = Form.useForm<Fields>();
  const [refusal, setRefusal] = useState<string | null>(null);
  // The length the server named when it asked for a second yes; what is sent next says it was read.
  const [longSeconds, setLongSeconds] = useState<number | null>(null);
  // The time stated is for the values first offered, so it is not shown beside others.
  const [changed, setChanged] = useState(false);

  // Stations are named only by a reader who may see the cave's surveys, so nobody else is offered it.
  const kinds = data.kinds.filter((entry) => !BETWEEN.includes(entry.kind) || data.mayPickStations);
  const [kind, setKind] = useState(kinds.find((entry) => !entry.tooLarge)?.kind ?? kinds[0]!.kind);
  const chosen = kinds.find((entry) => entry.kind === kind)!;
  const takes = (name: keyof Fields) => chosen.defaults[name] !== null && chosen.defaults[name] !== undefined;

  const time = (seconds: number) =>
    seconds < 90
      ? t('statistics.analyses.seconds', { value: Math.round(seconds) })
      : t('statistics.analyses.minutes', { value: Math.round(seconds / 60) });

  const forget = () => {
    setRefusal(null);
    setLongSeconds(null);
  };

  const run = async (parameters: Fields) => {
    setRefusal(null);
    try {
      await start.mutateAsync({ kind, parameters, confirmed: longSeconds !== null });
      onClose();
    } catch (error) {
      if (error instanceof ApiError && error.code === 'karst_analysis.confirm_long_run') {
        const seconds = error.problem?.estimatedSeconds;
        setLongSeconds(typeof seconds === 'number' ? seconds : data.confirmAboveSeconds);
        return;
      }
      const code = error instanceof ApiError && REFUSALS.includes(error.code ?? '') ? error.code!.replace('.', '_') : 'other';
      setRefusal(t(`statistics.analyses.refusal.${code}`));
      if (code === 'other') message.error(t('common.saveFailed'));
    }
  };

  return (
    <Modal
      open
      title={t('statistics.analyses.startTitle')}
      onCancel={onClose}
      okText={t('statistics.analyses.run')}
      cancelText={t('common.cancel')}
      onOk={() => form.submit()}
      okButtonProps={{ disabled: chosen.tooLarge, loading: start.isPending, 'data-testid': 'karst-analysis-start' }}
      destroyOnHidden
    >
      <Form
        form={form}
        layout="vertical"
        requiredMark={false}
        initialValues={offered(chosen.defaults)}
        onFinish={(values) => void run(values)}
        onValuesChange={() => {
          forget();
          setChanged(true);
        }}
      >
        <Form.Item label={t('statistics.analyses.kind')} htmlFor="karst-analysis-kind">
          <Select
            id="karst-analysis-kind"
            value={kind}
            onChange={(next) => {
              // The one form keeps its values from analysis to analysis, and what was typed for one is not
              // meant for another: each starts from its own.
              form.resetFields();
              form.setFieldsValue({
                fromStation: undefined,
                toStation: undefined,
                ...offered(kinds.find((entry) => entry.kind === next)!.defaults),
              });
              setKind(next);
              setChanged(false);
              forget();
            }}
            options={kinds.map((entry) => ({ value: entry.kind, label: t(`statistics.analyses.kinds.${entry.kind}`) }))}
          />
        </Form.Item>
        <Typography.Paragraph type="secondary">{t(`statistics.analyses.gloss.${kind}`)}</Typography.Paragraph>

        {BETWEEN.includes(kind) && (
          <>
            <Form.Item
              name="fromStation"
              label={t('statistics.analyses.fromStation')}
              rules={[{ required: true, message: t('statistics.analyses.stationHint') }]}
            >
              <SurveyStationInput surveyModelId={data.surveyModelId} data-testid="karst-analysis-from" />
            </Form.Item>
            <Form.Item
              name="toStation"
              label={t('statistics.analyses.toStation')}
              rules={[{ required: true, message: t('statistics.analyses.stationHint') }]}
            >
              <SurveyStationInput surveyModelId={data.surveyModelId} data-testid="karst-analysis-to" />
            </Form.Item>
          </>
        )}
        {takes('conductance') && (
          <Form.Item name="conductance" label={t('statistics.analyses.conductance')}>
            <Radio.Group
              vertical
              options={['length', 'equal'].map((value) => ({
                value,
                label: t(`statistics.analyses.conductanceOption.${value}`),
              }))}
            />
          </Form.Item>
        )}
        {takes('sectors') && (
          <Form.Item name="sectors" label={t('statistics.analyses.sectors')} rules={[{ required: true }]}>
            <InputNumber min={2} max={30} precision={0} />
          </Form.Item>
        )}
        {takes('joinWithinM') && (
          <Form.Item
            name="joinWithinM"
            label={t('statistics.analyses.joinWithinM')}
            extra={t('statistics.analyses.joinWithinHint')}
            rules={[{ required: true }]}
          >
            <InputNumber min={0.5} max={100} step={1} />
          </Form.Item>
        )}
        {takes('maxRadius') && (
          <Form.Item name="maxRadius" label={t('statistics.analyses.maxRadius')} rules={[{ required: true }]}>
            <InputNumber min={3} max={50} precision={0} />
          </Form.Item>
        )}
        {takes('walks') && (
          <Form.Item name="walks" label={t('statistics.analyses.walks')} rules={[{ required: true }]}>
            <InputNumber min={100} max={50_000} step={1000} precision={0} />
          </Form.Item>
        )}
        {takes('pairs') && (
          <Form.Item name="pairs" label={t('statistics.analyses.pairs')} rules={[{ required: true }]}>
            <InputNumber min={100} max={200_000} step={1000} precision={0} />
          </Form.Item>
        )}
        {takes('seed') && (
          <Form.Item
            name="seed"
            label={t('statistics.analyses.seed')}
            extra={t('statistics.analyses.seedHint')}
            rules={[{ required: true }]}
          >
            <InputNumber min={0} max={2_147_483_647} precision={0} />
          </Form.Item>
        )}
      </Form>

      {chosen.tooLarge ? (
        <Alert type="warning" showIcon title={t('statistics.analyses.tooLarge')} />
      ) : longSeconds !== null ? (
        <Alert
          type="warning"
          showIcon
          data-testid="karst-analysis-long"
          title={t('statistics.analyses.longRun', { time: time(longSeconds) })}
        />
      ) : changed ? null : (
        <Typography.Text type="secondary">
          {t('statistics.analyses.estimate', { time: time(chosen.estimatedSeconds) })}
        </Typography.Text>
      )}
      {refusal && (
        <Alert type="error" showIcon data-testid="karst-analysis-refusal" title={refusal} style={{ marginTop: 12 }} />
      )}
    </Modal>
  );
}
