// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, Flex, Input, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useValidatePipeline } from '../../api/hooks.ts';
import Button from '../Button.tsx';
import { pipelineErrorText, pipelineRequestErrorText } from '../../pages/caves/pipelineProblems.ts';
import { problemPlace, type DefinitionProblem } from './pipelineDefinition.ts';

/**
 * The settings as the text of a pipeline file, in a fixed-width box: what a repository's
 * `silexgis.pipeline.yaml` would hold. **Check** asks the server, which reads the text exactly as
 * a build reads the file and stores nothing; its problems are listed by line and column.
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
  const shown = checked?.problems ?? problems ?? [];

  const check = async () => {
    setRefusal(null);
    try {
      const answer = await validate.mutateAsync({ text: value });
      setChecked({ valid: answer.valid, problems: answer.problems });
    } catch (error) {
      setChecked(null);
      setRefusal(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Flex vertical gap={8} data-testid="definition-text">
      <Input.TextArea
        aria-label={t('pipelines.definition.textLabel')}
        value={value}
        readOnly={readOnly}
        autoSize={{ minRows: 8, maxRows: 24 }}
        spellCheck={false}
        style={{ fontFamily: 'monospace' }}
        onChange={(event) => {
          setChecked(null);
          onChange(event.target.value);
        }}
      />
      <Typography.Text type="secondary">{t('pipelines.definition.commentsNotKept')}</Typography.Text>
      <Flex gap={8} align="center" wrap>
        <Button size="small" onClick={() => void check()} loading={validate.isPending} data-testid="definition-check">
          {t('pipelines.definition.check')}
        </Button>
        {checked?.valid && (
          <Typography.Text type="success" data-testid="definition-check-valid">
            {t('pipelines.definition.checkValid')}
          </Typography.Text>
        )}
      </Flex>
      {refusal && <Alert type="error" showIcon title={refusal} />}
      {shown.length > 0 && (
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
