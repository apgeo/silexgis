// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useRef, useState } from 'react';
import { Alert, App, Card, Collapse, Flex, Form, Input, InputNumber, Radio, Select, Spin, Switch, Typography } from 'antd';
import type { RadioChangeEvent } from 'antd';
import Button from '../../components/Button.tsx';
import { useDiscardGuard, useFormEdits, useLeaveGuard } from '../../components/useDiscardGuard.ts';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router-dom';
import {
  useCave,
  useCaveTypes,
  useCreateCave,
  useFeatureTypes,
  useRockTypes,
  useUpdateCave,
  type CaveWrite,
} from '../../api/hooks.ts';
import { isConcurrencyConflict } from '../../api/client.ts';
import { versionReadWith } from '../../api/readingVersion.ts';
import { parsePropertiesSchema } from '../../components/typedProperties/propertiesSchema.ts';
import TypedField from '../../components/typedProperties/TypedField.tsx';
import { featureProblemMessage } from '../../components/features/featureProblems.ts';
import ReadFailedResult from '../../components/ReadFailedResult.tsx';
import { readFailureEndsPage } from '../../components/readFailure.ts';
import FieldsNeedAttention from '../../components/FieldsNeedAttention.tsx';
import { useFieldsNeedingAttention } from '../../components/useFieldsNeedingAttention.ts';
import { scrollMainToTop } from '../../components/mainScroll.ts';
import CavingGroupPicker from '../../components/cavingGroups/CavingGroupPicker.tsx';

type CaveFormValues = CaveWrite;

/** The sections a new form opens with; the rest start folded. */
const OPEN_SECTIONS = ['identification', 'localization', 'access', 'clubFields'];

/**
 * Create/edit form, sectioned to mirror the cave sheet. The caving group is picked only when the
 * visibility is "Caving group"; a cave that keeps that visibility without naming a group is
 * saved as it is, with a warning that only its editors can see it until a group is named.
 */
export default function CaveFormPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const { id } = useParams<{ id: string }>();
  const isEdit = !!id;
  const [form] = Form.useForm<CaveFormValues>();
  // Watched with the store's own values: the group field is on the page only while "Caving
  // group" is chosen, and the stored cave's group has to survive the other choices.
  const chosenVisibility = Form.useWatch('visibility', { form, preserve: true });
  const chosenGroup = Form.useWatch('cavingGroupId', { form, preserve: true });
  const attention = useFieldsNeedingAttention(form);
  const [openSections, setOpenSections] = useState<string[]>(OPEN_SECTIONS);
  const sectionsRef = useRef<HTMLDivElement>(null);
  // The field a refused save is to show once the section holding it has opened. Scrolling to a
  // field inside a folded section reaches nothing, and the refusal then looks like no answer.
  const [fieldToReveal, setFieldToReveal] = useState<(string | number)[] | null>(null);
  useEffect(() => {
    if (fieldToReveal) {
      form.scrollToField(fieldToReveal, { block: 'center', focus: true });
      setFieldToReveal(null);
    }
  }, [fieldToReveal, form]);

  const onFinishFailed = (info: { errorFields: { name: (string | number)[]; errors: string[] }[] }) => {
    attention.onFinishFailed(info);
    const first = info.errorFields[0];
    if (!first) {
      return;
    }
    // antd names a field's control by its path joined with underscores (the form has no name).
    const section = sectionsRef.current
      ?.querySelector(`[id="${first.name.join('_')}"]`)
      ?.closest('[data-cave-section]')
      ?.getAttribute('data-cave-section');
    if (section) {
      setOpenSections((open) => (open.includes(section) ? open : [...open, section]));
    }
    setFieldToReveal(first.name);
  };

  const { data: cave, isError, error: readError, refetch } = useCave(id);
  const { data: caveTypes } = useCaveTypes();
  const { data: rockTypes } = useRockTypes();
  const { data: featureTypes } = useFeatureTypes();
  const createCave = useCreateCave();
  const updateCave = useUpdateCave(id ?? '');

  // The fields a club has added to the type every cave carries. The ones the type ships with are
  // written by imports and devices and are not offered here; they ride along in the stored document.
  const clubFields = useMemo(
    () =>
      parsePropertiesSchema(featureTypes?.find((type) => type.boundKind === 'cave')?.propertiesSchema).filter(
        (field) => !field.readOnly,
      ),
    [featureTypes],
  );
  const [extra, setExtra] = useState<Record<string, unknown>>({});
  // The club's own fields live beside the antd form, so the form's own record of what was touched
  // does not see them; a change to one is noted here for the question leaving the form asks.
  const extraTouched = useRef(false);
  const requestDiscard = useDiscardGuard();
  const edits = useFormEdits();
  const typed = () => edits.edited() || extraTouched.current;
  const forgetTyping = () => {
    edits.forget();
    extraTouched.current = false;
  };
  useLeaveGuard(typed);

  // The cave the form was filled from, and the version of it, taken once per cave. The page goes
  // on reading the cave under the form — on a return to the browser tab, after an entrance is
  // edited elsewhere — and each read is a new object. Filling the form again from every one threw
  // away whatever was being typed; and a save carrying the newest version with values from an
  // earlier read would present somebody else's change as already seen and write over it. So the
  // form keeps what it was filled from, and the save names the version that very reading was
  // answered at — not the newest one filed for the cave, which a save a moment ago can have moved
  // ahead of the cached copy. A change made meanwhile is refused, and the conflict warning says to
  // reload.
  const seeded = useRef<{ cave: NonNullable<typeof cave>; version: string | undefined } | null>(null);

  useEffect(() => {
    if (cave && isEdit && seeded.current?.cave.id !== cave.id) {
      seeded.current = { cave, version: versionReadWith(cave) };
      form.setFieldsValue(cave as unknown as CaveFormValues);
      setExtra((cave.properties as Record<string, unknown> | null) ?? {});
    }
  }, [cave, isEdit, form]);

  const setExtraValue = (key: string, value: unknown) => {
    extraTouched.current = true;
    setExtra((current) => {
      const next = { ...current };
      if (value === undefined || value === null || value === '') {
        delete next[key];
      } else {
        next[key] = value;
      }
      return next;
    });
  };

  const onFinish = async (values: CaveFormValues) => {
    // An edit writes every field, so one sent before the form holds the stored cave would blank
    // it; the page shows no form until then, and this is the same rule where the save is sent.
    if (isEdit && !seeded.current) {
      return;
    }
    const source = isEdit ? seeded.current?.cave : undefined;
    const body: CaveWrite = {
      ...values,
      isShowCave: values.isShowCave ?? false,
      locationProtected: values.locationProtected ?? false,
      explorationStatus: values.explorationStatus ?? 'unknown',
      visibility: values.visibility ?? 'private',
      // Read from the store rather than from the submitted values: the field is not on the page
      // unless "Caving group" is chosen, and the stored cave's group stays with it either way. Once
      // somebody has worked the picker its value is the answer, an emptied one included — the
      // picker clears to nothing, and falling back to the stored group then would quietly keep the
      // group the editor just took away.
      cavingGroupId: form.isFieldTouched('cavingGroupId')
        ? ((form.getFieldValue('cavingGroupId') as string | null | undefined) ?? null)
        : ((form.getFieldValue('cavingGroupId') as string | null | undefined) ?? source?.cavingGroupId ?? null),
      // The stored document with the club's own fields as edited here; every key this form does
      // not offer is sent back unchanged. The cave stays under its current primary parent (the
      // write DTO addresses containment by parent id).
      properties: { ...((source?.properties as Record<string, unknown> | null) ?? {}), ...extra },
      parentId: source?.parents.find((p) => p.isPrimary)?.id ?? null,
    };
    try {
      const saved = isEdit
        ? await updateCave.mutateAsync({ body, ifMatch: seeded.current?.version })
        : await createCave.mutateAsync(body);
      message.success(t('common.saved'));
      forgetTyping();
      scrollMainToTop();
      navigate(`/caves/${saved.id}`);
    } catch (error) {
      // A stale version is worded once, by the application's conflict warning; a refusal worded
      // here beside it would contradict it. The form stays with what was typed.
      if (!isConcurrencyConflict(error)) {
        message.error(featureProblemMessage(error, t));
      }
    }
  };

  const numberField = (name: keyof CaveFormValues, label: string) => (
    <Form.Item name={name} label={label} style={{ width: 180 }}>
      <InputNumber min={0} style={{ width: '100%' }} />
    </Form.Item>
  );

  // An edit form shown before the cave is read is a blank form that saves blanks, and without its
  // version the save is refused as if somebody else had changed the cave. A failed read is said
  // as such, with a way to ask again; a deleted or unreadable cave as gone.
  if (isEdit && readFailureEndsPage(isError, cave, readError)) {
    return (
      <ReadFailedResult
        error={readError}
        onRetry={() => void refetch()}
        notFoundTitle={t('caves.notFound')}
        notFoundDetail={t('caves.notFoundDetail')}
        actions={
          <Button type="primary" onClick={() => void navigate('/caves')}>
            {t('common.back')}
          </Button>
        }
      />
    );
  }

  if (isEdit && !cave) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin size="large" />
      </Flex>
    );
  }

  return (
    <div style={{ padding: 24, maxWidth: 1000 }}>
      <Typography.Title level={1} className="page-title-3">
        {isEdit ? t('caves.editCave') : t('caves.newCave')}
      </Typography.Title>
      <Card>
        <Form<CaveFormValues>
          form={form}
          layout="vertical"
          onFinish={(v) => void onFinish(v)}
          onFinishFailed={onFinishFailed}
          onFieldsChange={attention.onFieldsChange}
          onValuesChange={edits.onValuesChange}
          requiredMark
        >
          <div ref={sectionsRef}>
            <Collapse
              activeKey={openSections}
              onChange={(keys) => setOpenSections(Array.isArray(keys) ? keys : [keys])}
              items={[
                {
                  key: 'identification',
                  label: t('caves.sections.identification'),
                  children: (
                    <>
                      <Form.Item name="name" label={t('caves.name')} rules={[{ required: true }, { max: 255 }]}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="otherToponyms" label={t('caves.fields.otherToponyms')} rules={[{ max: 250 }]}>
                        <Input />
                      </Form.Item>
                      <Flex gap={16} wrap>
                        <Form.Item
                          name="identificationCode"
                          label={t('caves.identificationCode')}
                          rules={[{ max: 50 }]}
                          style={{ width: 220 }}
                        >
                          <Input />
                        </Form.Item>
                        <Form.Item
                          name="caveTypeId"
                          label={t('caves.type')}
                          rules={[{ required: true }]}
                          style={{ width: 240 }}
                        >
                          <Select options={caveTypes?.map((x) => ({ value: x.id, label: x.name }))} />
                        </Form.Item>
                        <Form.Item name="website" label={t('caves.fields.website')} style={{ width: 280, maxWidth: '100%' }}>
                          <Input />
                        </Form.Item>
                      </Flex>
                      <Form.Item name="description" label={t('caves.fields.description')}>
                        <Input.TextArea rows={4} />
                      </Form.Item>
                    </>
                  ),
                },
                {
                  key: 'localization',
                  label: t('caves.sections.localization'),
                  children: (
                    <Flex gap={16} wrap>
                      <Form.Item name="region" label={t('caves.region')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="hydrographicBasin" label={t('caves.fields.hydrographicBasin')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="valley" label={t('caves.fields.valley')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="tributaryRiver" label={t('caves.fields.tributaryRiver')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="closestAddress" label={t('caves.fields.closestAddress')} style={{ width: 340, maxWidth: '100%' }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="landRegistryNumber" label={t('caves.fields.landRegistryNumber')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="locationNotes" label={t('caves.fields.locationNotes')} style={{ width: '100%' }}>
                        <Input.TextArea rows={2} />
                      </Form.Item>
                    </Flex>
                  ),
                },
                {
                  key: 'geology',
                  label: t('caves.sections.geology'),
                  children: (
                    <Flex gap={16} wrap>
                      <Form.Item name="rockTypeId" label={t('caves.fields.rockType')} style={{ width: 240 }}>
                        <Select allowClear options={rockTypes?.map((x) => ({ value: x.id, label: x.name }))} />
                      </Form.Item>
                      <Form.Item name="rockAge" label={t('caves.fields.rockAge')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                    </Flex>
                  ),
                },
                {
                  key: 'morphometry',
                  label: t('caves.sections.morphometry'),
                  children: (
                    <Flex gap={16} wrap>
                      {numberField('surveyedLength', t('caves.fields.surveyedLength'))}
                      {numberField('estimatedLength', t('caves.fields.estimatedLength'))}
                      {numberField('realExtension', t('caves.fields.realExtension'))}
                      {numberField('projectedExtension', t('caves.fields.projectedExtension'))}
                      {numberField('depth', t('caves.depth'))}
                      {numberField('positiveDepth', t('caves.fields.positiveDepth'))}
                      {numberField('negativeDepth', t('caves.fields.negativeDepth'))}
                      {numberField('potentialDepth', t('caves.fields.potentialDepth'))}
                      {numberField('altitude', t('caves.fields.altitude'))}
                      {numberField('volume', t('caves.fields.volume'))}
                      {numberField('area', t('caves.fields.area'))}
                      {numberField('ramificationIndex', t('caves.fields.ramificationIndex'))}
                      {numberField('caveAge', t('caves.fields.caveAge'))}
                    </Flex>
                  ),
                },
                {
                  key: 'status',
                  label: t('caves.sections.status'),
                  children: (
                    <Flex gap={16} wrap align="end">
                      <Form.Item name="explorationStatus" label={t('caves.fields.explorationStatus')} style={{ width: 220 }}>
                        <Select
                          options={['unknown', 'ongoing', 'finished', 'abandoned'].map((v) => ({
                            value: v,
                            label: t(`caves.explorationValues.${v}`),
                          }))}
                        />
                      </Form.Item>
                      <Form.Item name="protectionClass" label={t('caves.fields.protectionClass')} style={{ width: 220 }}>
                        <Input />
                      </Form.Item>
                      <Form.Item name="isShowCave" label={t('caves.fields.isShowCave')} valuePropName="checked">
                        <Switch />
                      </Form.Item>
                      {numberField('showCaveLength', t('caves.fields.showCaveLength'))}
                    </Flex>
                  ),
                },
                {
                  key: 'discovery',
                  label: t('caves.sections.discovery'),
                  children: (
                    <Flex gap={16} wrap>
                      <Form.Item name="discoveryDate" label={t('caves.fields.discoveryDate')} style={{ width: 220 }}>
                        <Input placeholder="1952 / 1952-07 / 1952-07-14" />
                      </Form.Item>
                      <Form.Item name="discoverer" label={t('caves.fields.discoverer')} style={{ width: 340, maxWidth: '100%' }}>
                        <Input />
                      </Form.Item>
                      {/* Three answers and not a switch: a switch left alone would say no for every
                          cave nobody has thought about. */}
                      <Form.Item
                        name="allEntrancesRecorded"
                        label={t('caves.fields.allEntrancesRecorded')}
                        extra={t('caves.allEntrancesHint')}
                        // The buttons carry words: a radio input cannot take null for its value.
                        getValueProps={(value: boolean | null | undefined) => ({
                          value: value == null ? 'notSaid' : value ? 'yes' : 'no',
                        })}
                        getValueFromEvent={(event: RadioChangeEvent) =>
                          event.target.value === 'notSaid' ? null : event.target.value === 'yes'
                        }
                      >
                        <Radio.Group
                          optionType="button"
                          data-testid="cave-all-entrances"
                          options={[
                            { value: 'notSaid', label: t('caves.allEntrances.notSaid') },
                            { value: 'yes', label: t('caves.allEntrances.yes') },
                            { value: 'no', label: t('caves.allEntrances.no') },
                          ]}
                        />
                      </Form.Item>
                    </Flex>
                  ),
                },
                {
                  key: 'access',
                  label: t('caves.sections.access'),
                  children: (
                    <>
                    <Flex gap={24} wrap align="end">
                      <Form.Item name="visibility" label={t('caves.visibility')} initialValue="private" style={{ width: 240 }}>
                        <Select
                          options={['private', 'cavingGroup', 'authenticated', 'public'].map((v) => ({
                            value: v,
                            label: t(`caves.visibilityValues.${v}`),
                          }))}
                        />
                      </Form.Item>
                      <Form.Item
                        name="locationProtected"
                        label={t('caves.fields.locationProtected')}
                        tooltip={t('caves.fields.locationProtectedHint')}
                        valuePropName="checked"
                      >
                        <Switch />
                      </Form.Item>
                      {chosenVisibility === 'cavingGroup' && (
                        <Form.Item name="cavingGroupId" label={t('caves.fields.cavingGroup')} style={{ width: 340, maxWidth: '100%' }}>
                          <CavingGroupPicker files data-testid="cave-form-caving-group" />
                        </Form.Item>
                      )}
                    </Flex>
                    {/* Saved as it is — the server takes it — but until a group is named only the
                        people who may edit the cave read it, which is rarely what was meant. */}
                    {chosenVisibility === 'cavingGroup' && !chosenGroup && (
                      <Alert
                        type="warning"
                        showIcon
                        title={t('caves.unnamedGroup.formWarning')}
                        data-testid="cave-form-unnamed-group-warning"
                      />
                    )}
                    </>
                  ),
                },
                ...(clubFields.length > 0
                  ? [
                      {
                        key: 'clubFields',
                        label: t('caves.sections.clubFields'),
                        children: (
                          <Flex gap={16} wrap data-testid="cave-club-fields">
                            {clubFields.map((field) => (
                              <Form.Item key={field.key} label={field.label} required={field.required} style={{ width: 280, maxWidth: '100%' }}>
                                <TypedField
                                  field={field}
                                  value={extra[field.key]}
                                  onChange={(value) => setExtraValue(field.key, value)}
                                  data-testid={`cave-club-field-${field.key}`}
                                />
                              </Form.Item>
                            ))}
                          </Flex>
                        ),
                      },
                    ]
                  : []),
              ].map((section) => ({
                ...section,
                // Drawn while folded too. A save writes every field of the cave, and antd submits
                // only the fields that are on the page: a section nobody opened would be sent
                // empty and wipe what is stored.
                forceRender: true,
                // Marks which section a field lives in, for the refused save to open it.
                children: <div data-cave-section={section.key}>{section.children}</div>,
              }))}
            />
          </div>
          <Flex gap={8} justify="end" align="center" wrap style={{ marginTop: 16 }}>
            <FieldsNeedAttention count={attention.count} />
            <Button
              onClick={() =>
                requestDiscard(typed, () => {
                  forgetTyping();
                  navigate(-1);
                })
              }
            >
              {t('common.cancel')}
            </Button>
            <Button type="primary" htmlType="submit" loading={createCave.isPending || updateCave.isPending}>
              {t('common.save')}
            </Button>
          </Flex>
        </Form>
      </Card>
    </div>
  );
}
