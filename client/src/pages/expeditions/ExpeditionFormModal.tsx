// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { App, DatePicker, Flex, Form, Input, Modal, Select } from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { useTranslation } from 'react-i18next';
import { KEEP_OPEN_ON_OUTSIDE_CLICK, useDiscardGuard, useFormEdits } from '../../components/useDiscardGuard.ts';
import {
  useCavingGroups,
  useCreateExpedition,
  useUpdateExpedition,
  type ExpeditionInfo,
  type ExpeditionWrite,
} from '../../api/hooks.ts';
import { isConcurrencyConflict } from '../../api/client.ts';
import { versionReadWith } from '../../api/readingVersion.ts';
import { expeditionProblemKey } from './expeditionProblems.ts';
import { tripDateEndForWrite } from '../../components/trips/tripDates.ts';
import TripGeometryField from '../../components/trips/TripGeometryField.tsx';
import type { TripGeometry } from '../../components/trips/tripGeometry.ts';
import { clubOptions } from '../../components/cavingGroups/clubOptions.ts';

const { RangePicker } = DatePicker;

interface ExpeditionFormModalProps {
  open: boolean;
  /** The camp being edited, or null to make a new one. */
  camp: ExpeditionInfo | null;
  onClose: (savedId?: string) => void;
}

interface FormValues {
  name: string;
  // Always a range: a one-day camp picks the same day twice, and the equal end is dropped on
  // write — the stored end means "and it ran on to", so one day never reads as a range of itself.
  dates: [Dayjs, Dayjs | null];
  visibility: ExpeditionInfo['visibility'];
  cavingGroupId?: string;
  description?: string;
  publicNote?: string;
  geom?: TripGeometry | null;
}

/**
 * The camp editor: what it is called, when it runs, who may read it, which club organises it,
 * what it is about and roughly where it works.
 *
 * Deliberately narrower than the trip's form. A camp carries no roster of its own here — who was
 * there is recorded day by day on the camp's own roster, with the days each person stayed — and
 * no measured facts, because those belong to the trips the camp gathers and the camp only ever
 * adds them up. The lifecycle state is not on this form either: a state moves through the
 * control beside the camp's title, which is the one place the legal moves are offered.
 */
export default function ExpeditionFormModal({ open, camp, onClose }: ExpeditionFormModalProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<FormValues>();
  const requestDiscard = useDiscardGuard();
  const edits = useFormEdits(open);
  const createCamp = useCreateExpedition();
  const updateCamp = useUpdateExpedition();
  const { data: cavingGroups } = useCavingGroups();

  // The map inside the form can only be built once the dialog's open transition has put the
  // content in the document — a map built against a container with no size renders nothing.
  const [shown, setShown] = useState(false);

  // The version of the camp the fields were filled from. They are filled once, when the dialog
  // opens, while the page behind it goes on reading the camp and filing each newer version for
  // the next save. Carrying that one would tell the server this form had seen a change it never
  // showed, and somebody else's dates or description would be written back with nobody told.
  // The version is the one kept with the copy the fields came from, not the newest filed for the
  // camp's address, which can already be ahead of that copy.
  const openedAtVersion = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (open) {
      openedAtVersion.current = camp ? versionReadWith(camp) : undefined;
      form.resetFields();
      if (camp) {
        form.setFieldsValue({
          name: camp.name,
          dates: [dayjs(camp.startDate), dayjs(camp.endDate ?? camp.startDate)],
          visibility: camp.visibility,
          cavingGroupId: camp.cavingGroupId ?? undefined,
          description: camp.description ?? undefined,
          publicNote: camp.publicNote ?? undefined,
          geom: camp.geom ?? null,
        });
      } else {
        form.setFieldsValue({
          // Today, both ends: the field is a range, so a bare day would leave it failing its own
          // required rule, and a camp entered without touching the dates is a one-day camp today.
          dates: [dayjs(), dayjs()],
          // A camp is what a club announces, so it starts readable by the club rather than by its
          // author alone; narrowing it is a deliberate choice on this form.
          visibility: 'cavingGroup',
          geom: null,
        });
      }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- reinitialise only when the modal opens
  }, [open]);

  const onOk = async () => {
    let values: FormValues;
    try {
      values = await form.validateFields();
    } catch {
      // The form has drawn the failing fields' own messages; a rejection left to escape here
      // would reach the browser as an unhandled error for an ordinary empty submit.
      return;
    }
    const [start, end] = values.dates;
    const startDate = start.format('YYYY-MM-DD');
    const body: ExpeditionWrite = {
      name: values.name.trim(),
      description: values.description?.trim() || null,
      // Sent on every save, an empty one included: the server writes what it is given, so a
      // form that left it out would take the note off every published trip of the camp.
      publicNote: values.publicNote?.trim() || null,
      startDate,
      endDate: tripDateEndForWrite(startDate, end ? end.format('YYYY-MM-DD') : null),
      geom: values.geom ?? null,
      cavingGroupId: values.cavingGroupId ?? null,
      visibility: values.visibility,
    };

    try {
      const saved = camp
        ? await updateCamp.mutateAsync({ id: camp.id, body, ifMatch: openedAtVersion.current })
        : await createCamp.mutateAsync(body);
      message.success(t('common.saved'));
      onClose(saved.id);
    } catch (error) {
      // A stale version is worded once for every save, by the application's conflict warning; a
      // generic "failed" beside it would contradict it. The dialog stays open with what was typed.
      if (!isConcurrencyConflict(error)) {
        message.error(t(expeditionProblemKey(error, 'common.saveFailed')));
      }
    }
  };

  return (
    <Modal
      title={camp ? t('expeditions.edit') : t('expeditions.new')}
      open={open}
      onCancel={() => requestDiscard(edits.edited, () => onClose())}
      onOk={() => void onOk()}
      confirmLoading={createCamp.isPending || updateCamp.isPending}
      width={720}
      mask={KEEP_OPEN_ON_OUTSIDE_CLICK}
      destroyOnHidden
      afterOpenChange={setShown}
    >
      <Form<FormValues> form={form} layout="vertical" onValuesChange={edits.onValuesChange}>
        <Form.Item name="name" label={t('expeditions.nameField')} rules={[{ required: true }]}>
          <Input maxLength={255} data-testid="expedition-form-name" />
        </Form.Item>
        <Flex gap={12}>
          {/* Wider than its neighbour: two dates and a separator do not fit an equal half. */}
          <Form.Item
            name="dates"
            label={t('expeditions.dates')}
            rules={[{ required: true }]}
            style={{ flex: 2 }}
          >
            <RangePicker style={{ width: '100%' }} allowClear={false} />
          </Form.Item>
          <Form.Item
            name="visibility"
            label={t('features.visibility')}
            rules={[{ required: true }]}
            style={{ flex: 1 }}
          >
            <Select
              data-testid="expedition-form-visibility"
              options={(['private', 'cavingGroup', 'authenticated', 'public'] as const).map((v) => ({
                value: v,
                label: t(`caves.visibilityValues.${v}`),
              }))}
            />
          </Form.Item>
        </Flex>
        <Form.Item name="cavingGroupId" label={t('expeditions.cavingGroup')}>
          <Select
            allowClear
            showSearch
            optionFilterProp="label"
            options={clubOptions(cavingGroups, t)}
          />
        </Form.Item>
        <Form.Item name="description" label={t('features.description')}>
          <Input.TextArea rows={4} maxLength={10000} />
        </Form.Item>
        {/* The one field here that people with no account read: it goes out with every published
            trip of the camp, which the hint says where it is typed. */}
        <Form.Item name="publicNote" label={t('expeditions.publicNote')} extra={t('expeditions.publicNoteHint')}>
          <Input.TextArea rows={2} maxLength={1000} showCount data-testid="expedition-form-public-note" />
        </Form.Item>
        {/* Roughly where the camp works — the shape somebody draws on the plan, not a position
            anybody navigates by and not derived from the caves its trips reach. An area is
            shown exactly as drawn to everybody who may read the camp, and the warning says so. */}
        <Form.Item
          name="geom"
          label={t('expeditions.workingArea')}
          tooltip={t('expeditions.workingAreaHint')}
        >
          <TripGeometryField
            active={shown}
            height={260}
            testId="expedition-working-area"
            warningTitle={t('expeditions.workingAreaWarning')}
            warningDetail={t('expeditions.workingAreaWarningDetail')}
            approximate={camp?.geomApproximate}
          />
        </Form.Item>
      </Form>
    </Modal>
  );
}
