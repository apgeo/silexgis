// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useRef, useState } from 'react';
import { Alert, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { usePipelineSchema, usePipelineStatus, useValidatePipeline } from '../../api/hooks.ts';
import Button from '../Button.tsx';
import CodeText from './editor/CodeText.tsx';
import type { SchemaNode } from './editor/schemaCompletion.ts';
import { pipelineErrorText, pipelineRequestErrorText } from './pipelineProblems.ts';
import { problemPlace, type DefinitionProblem } from './pipelineDefinition.ts';

/** How long the text is left alone before it is checked by itself. */
const CHECK_AFTER_MS = 1200;

/**
 * The settings as the text of a pipeline file, in a code editor: what a repository's
 * `silexgis.pipeline.yaml` would hold. **Check** asks the server, which reads the text exactly as
 * a build reads the file and stores nothing; its problems are listed by line and column, and marked
 * in the text. A pause in the typing checks it too.
 *
 * Comments typed here are not kept: the settings are stored as a document, and written out again
 * without them.
 */
export default function DefinitionTextEditor({
  value,
  onChange,
  readOnly = false,
  problems,
}: {
  value: string;
  onChange: (text: string) => void;
  readOnly?: boolean;
  /** Problems the server found when the settings were saved. */
  problems?: readonly DefinitionProblem[];
}) {
  const { t } = useTranslation();
  const validate = useValidatePipeline();
  const [checked, setChecked] = useState<{ valid: boolean; problems: DefinitionProblem[] } | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const { data: status } = usePipelineStatus();
  const { data: schema } = usePipelineSchema(status?.fileSchema);
  const shown = checked?.problems ?? problems;
  const marks = useMemo(
    () =>
      (shown ?? []).flatMap((problem) =>
        problem.line == null
          ? []
          : [{ line: problem.line, column: problem.column ?? null, message: pipelineErrorText(problem.code, problem.message, t) }],
      ),
    [shown, t],
  );

  // An answer about a text that has been changed since says nothing about the one there now.
  const now = useRef(value);
  now.current = value;
  const { mutateAsync } = validate;
  const check = async (asked: boolean) => {
    if (asked) setRefusal(null);
    try {
      const answer = await mutateAsync({ text: value });
      if (now.current === value) setChecked({ valid: answer.valid, problems: answer.problems });
    } catch (error) {
      if (!asked) return;
      setChecked(null);
      setRefusal(pipelineRequestErrorText(error, t));
    }
  };

  const typed = useRef(false);
  const checkNow = useRef(check);
  checkNow.current = check;
  useEffect(() => {
    if (!typed.current) return;
    const later = setTimeout(() => void checkNow.current(false), CHECK_AFTER_MS);
    return () => clearTimeout(later);
  }, [value]);

  return (
    <Flex vertical gap={8} data-testid="definition-text">
      <CodeText
        label={t('pipelines.definition.textLabel')}
        value={value}
        readOnly={readOnly}
        schema={schema as SchemaNode | undefined}
        marks={marks}
        onChange={(text) => {
          typed.current = true;
          setChecked(null);
          onChange(text);
        }}
      />
      <Typography.Text type="secondary">{t('pipelines.definition.commentsNotKept')}</Typography.Text>
      <Flex gap={8} align="center" wrap>
        <Button size="small" onClick={() => void check(true)} loading={validate.isPending} data-testid="definition-check">
          {t('pipelines.definition.check')}
        </Button>
        {checked?.valid && (
          <Typography.Text type="success" data-testid="definition-check-valid">
            {t('pipelines.definition.checkValid')}
          </Typography.Text>
        )}
      </Flex>
      {refusal && <Alert type="error" showIcon title={refusal} />}
      {shown && shown.length > 0 && (
        <Flex vertical gap={2} data-testid="definition-text-problems">
          {shown.map((problem, index) => {
            const place = problemPlace(problem);
            return (
              <Typography.Text key={`${problem.code}-${index}`} type="danger">
                {place && <Typography.Text code>{place}</Typography.Text>}
                {place ? ' — ' : ''}
                {pipelineErrorText(problem.code, problem.message, t)}
              </Typography.Text>
            );
          })}
        </Flex>
      )}
    </Flex>
  );
}
