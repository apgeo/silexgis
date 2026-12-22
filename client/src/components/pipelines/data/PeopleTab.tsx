// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Form, Input, Modal, Segmented, Select, Space, Table, Typography } from 'antd';
import Button from '../../Button.tsx';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client.ts';
import { useCavers } from '../../../api/hooks/people.ts';
import {
  useActOnPipelineDataPerson,
  usePipelineDataPeople,
  type EvidenceFilter,
  type PersonAct,
  type SurveyPerson,
} from '../../../api/hooks/pipelineData.ts';
import { pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';
import { EVIDENCE_FILTERS, isWeakRung } from './pipelineDataValues.ts';

/** The survey's own spelling of a name. */
function surveyName(person: Pick<SurveyPerson, 'given' | 'surname'>): string {
  return [person.given, person.surname].filter((part) => part != null && part.trim() !== '').join(' ');
}

/**
 * The names a repository's survey gives, for a person to bind to the roster: bind the proposed
 * person, choose another, add the name to the roster, or say it names nobody of it. The roster's
 * side — whom a name matched — is answered only to a caller who may read people, and is then
 * simply absent here.
 */
export default function PeopleTab({ projectId, canBind }: { projectId: string; canBind: boolean }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [filter, setFilter] = useState<EvidenceFilter | 'all'>('open');
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<string[]>([]);
  const [choosing, setChoosing] = useState<SurveyPerson | null>(null);
  const [adding, setAdding] = useState<SurveyPerson | null>(null);
  const { data, isLoading } = usePipelineDataPeople(projectId, filter === 'all' ? undefined : filter, page);
  const act = useActOnPipelineDataPerson(projectId);

  /** Sends one act; a refusal is said in place and answered as false. */
  const run = (person: SurveyPerson, body: PersonAct) =>
    act.mutateAsync({ personId: person.id, act: body }).then(
      () => true,
      (error: unknown) => {
        void message.error(pipelineDataRequestErrorText(error, t));
        return false;
      },
    );

  const rows = data?.items ?? [];

  async function bindAsProposed() {
    const ticked = rows.filter((row) => selected.includes(row.id));
    const whole = ticked.filter((row) => row.state === 'open' && row.proposed && row.matchRung != null && !isWeakRung(row.matchRung));
    let bound = 0;
    for (const row of whole) {
      try {
        await act.mutateAsync({ personId: row.id, act: { action: 'bind', caverId: row.proposed!.id } });
        bound++;
      } catch {
        // Reported below as left for a person; another binder may have decided it meanwhile.
      }
    }
    setSelected([]);
    void message.info(t('pipelineData.people.boundAsProposed', { bound, left: ticked.length - bound }));
  }

  return (
    <div data-testid="pipeline-data-people">
      <Space wrap>
        <Segmented
          value={filter}
          onChange={(value) => {
            setFilter(value as EvidenceFilter | 'all');
            setPage(1);
          }}
          options={EVIDENCE_FILTERS.map((value) => ({
            value,
            label: t(`pipelineData.filter.${value}`),
          }))}
        />
        {canBind && (
          <Button size="small" disabled={selected.length === 0 || act.isPending} onClick={() => void bindAsProposed()}>
            {t('pipelineData.people.bindAsProposed')}
          </Button>
        )}
      </Space>
      <Table<SurveyPerson>
        size="small"
        rowKey="id"
        loading={isLoading}
        dataSource={rows}
        rowSelection={canBind ? { selectedRowKeys: selected, onChange: (keys) => setSelected(keys as string[]) } : undefined}
        pagination={{ current: page, pageSize: data?.pageSize ?? 50, total: data?.totalItems ?? 0, onChange: setPage }}
        columns={[
          {
            key: 'name',
            title: t('pipelineData.people.name'),
            render: (_, row) => (
              <Space orientation="vertical" size={0}>
                <span>{surveyName(row)}</span>
                {!row.present && <Typography.Text type="secondary">{t('pipelineData.gone')}</Typography.Text>}
              </Space>
            ),
          },
          {
            key: 'sessions',
            title: t('pipelineData.people.sessions'),
            render: (_, row) =>
              row.firstYear == null
                ? t('pipelineData.people.sessionCount', { count: row.sessions })
                : t('pipelineData.people.sessionYears', {
                    count: row.sessions,
                    years: row.firstYear === row.lastYear ? `${row.firstYear}` : `${row.firstYear}–${row.lastYear}`,
                  }),
          },
          {
            key: 'person',
            title: t('pipelineData.people.person'),
            render: (_, row) => <PersonCell row={row} />,
          },
          {
            key: 'acts',
            title: '',
            render: (_, row) =>
              !canBind ? null : row.state === 'open' ? (
                <Space wrap>
                  {row.proposed && (
                    <Button size="small" onClick={() => void run(row, { action: 'bind', caverId: row.proposed!.id })}>
                      {t('pipelineData.people.bind')}
                    </Button>
                  )}
                  <Button size="small" onClick={() => setChoosing(row)}>
                    {t('pipelineData.people.choose')}
                  </Button>
                  <Button size="small" onClick={() => setAdding(row)}>
                    {t('pipelineData.people.add')}
                  </Button>
                  <Button size="small" onClick={() => void run(row, { action: 'ignore' })}>
                    {t('pipelineData.people.ignore')}
                  </Button>
                </Space>
              ) : (
                <Button size="small" onClick={() => void run(row, { action: 'reopen' })}>
                  {t('pipelineData.reopen')}
                </Button>
              ),
          },
        ]}
      />
      {choosing && (
        <ChooseDialog
          person={choosing}
          onClose={() => setChoosing(null)}
          onChoose={(caverId) => run(choosing, { action: 'bind', caverId }).then((done) => done && setChoosing(null))}
        />
      )}
      {adding && (
        <AddDialog
          person={adding}
          onClose={() => setAdding(null)}
          create={(fullName) => act.mutateAsync({ personId: adding.id, act: { action: 'create', fullName } })}
          bind={(caverId) => run(adding, { action: 'bind', caverId })}
          refused={(error) => void message.error(pipelineDataRequestErrorText(error, t))}
        />
      )}
    </div>
  );
}

/** Who the name is bound to, or whom it matched — nothing of the roster for a caller who may not read people. */
function PersonCell({ row }: { row: SurveyPerson }) {
  const { t } = useTranslation();
  if (row.state === 'bound') {
    return row.bound ? <span>{row.bound.label}</span> : row.boundGone ? <Typography.Text type="warning">{t('pipelineData.people.boundGone')}</Typography.Text> : null;
  }
  if (row.state === 'ignored') {
    return <Typography.Text type="secondary">{t('pipelineData.people.ignored')}</Typography.Text>;
  }
  if (row.match === 'ambiguous') {
    return <Typography.Text type="secondary">{t('pipelineData.people.several')}</Typography.Text>;
  }
  if (row.proposed) {
    const rung = row.matchRung;
    return (
      <Space orientation="vertical" size={0}>
        <span>{row.proposed.label}</span>
        {isWeakRung(rung) && <Typography.Text type="secondary">{t(`pipelineData.people.rung.${rung}`)}</Typography.Text>}
      </Space>
    );
  }
  return null;
}

function ChooseDialog({ person, onClose, onChoose }: { person: SurveyPerson; onClose: () => void; onChoose: (caverId: string) => Promise<unknown> }) {
  const { t } = useTranslation();
  const [search, setSearch] = useState(person.surname ?? '');
  const [chosen, setChosen] = useState<string | null>(null);
  const cavers = useCavers(search || undefined);
  return (
    <Modal
      open
      title={t('pipelineData.people.chooseTitle', { name: surveyName(person) })}
      okText={t('pipelineData.people.bind')}
      okButtonProps={{ disabled: chosen === null }}
      onOk={() => (chosen ? void onChoose(chosen) : undefined)}
      onCancel={onClose}
    >
      <Select
        showSearch
        style={{ width: '100%' }}
        filterOption={false}
        searchValue={search}
        onSearch={setSearch}
        value={chosen ?? undefined}
        onChange={setChosen}
        placeholder={t('pipelineData.people.choosePlaceholder')}
        options={(cavers.data ?? []).map((caver) => ({ value: caver.id, label: caver.name }))}
        data-testid="pipeline-data-choose-person"
      />
    </Modal>
  );
}

/**
 * Adds the name to the roster, then binds it. When the roster has somebody of that name already,
 * nobody is made and nobody is bound: the dialog offers to bind the name to them instead, named
 * only when the caller may read them.
 */
function AddDialog({
  person,
  onClose,
  create,
  bind,
  refused,
}: {
  person: SurveyPerson;
  onClose: () => void;
  create: (fullName: string) => Promise<unknown>;
  bind: (caverId: string) => Promise<boolean>;
  refused: (error: unknown) => void;
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(surveyName(person));
  const [existing, setExisting] = useState<{ id: string; label: string } | null | undefined>(undefined);

  async function add() {
    try {
      await create(name.trim());
      onClose();
    } catch (error) {
      if (error instanceof ApiError && error.code === 'pipeline_data.person_exists') {
        const found = error.problem?.person as { id?: string; label?: string } | undefined;
        setExisting(found?.id ? { id: found.id, label: found.label ?? '' } : null);
      } else {
        refused(error);
      }
    }
  }

  return (
    <Modal
      open
      title={t('pipelineData.people.addTitle')}
      okText={t('pipelineData.people.addOk')}
      onOk={() => void add()}
      onCancel={onClose}
      footer={(original) => (
        <>
          {existing && (
            <Button onClick={() => void bind(existing.id).then((done) => done && onClose())}>
              {t('pipelineData.people.bindInstead', { name: existing.label })}
            </Button>
          )}
          {original}
        </>
      )}
    >
      <Form layout="vertical">
        <Form.Item label={t('pipelineData.people.fullName')} help={t('pipelineData.people.fullNameHelp')}>
          <Input value={name} onChange={(event) => setName(event.target.value)} maxLength={200} data-testid="pipeline-data-add-name" />
        </Form.Item>
      </Form>
      {existing !== undefined && (
        <Typography.Text type="warning" data-testid="pipeline-data-person-exists">
          {existing ? t('pipelineData.people.existsNamed', { name: existing.label }) : t('pipelineData.people.exists')}
        </Typography.Text>
      )}
    </Modal>
  );
}
