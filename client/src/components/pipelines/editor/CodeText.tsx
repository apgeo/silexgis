// SPDX-License-Identifier: AGPL-3.0-or-later
import { Suspense, lazy, useState } from 'react';
import { Checkbox, Flex, Input } from 'antd';
import { useTranslation } from 'react-i18next';
import ErrorBoundary from '../../ErrorBoundary.tsx';
import type { CodeEditorProps } from './CodeEditor.tsx';
import { plainTextChosen, rememberPlainText } from './plainText.ts';

const CodeEditor = lazy(() => import('./CodeEditor.tsx'));

/**
 * A pipeline file's text or a template's JSON, in the code editor — or in a plain text box, which
 * holds the same text: while the editor is on its way, when it could not be loaded, and for whoever
 * prefers it.
 */
export default function CodeText(props: CodeEditorProps) {
  const { t } = useTranslation();
  const [plain, setPlain] = useState(plainTextChosen);
  const box = (
    <Input.TextArea
      id={props.id}
      aria-label={props.label}
      value={props.value}
      readOnly={props.readOnly}
      autoSize={{ minRows: 8, maxRows: 24 }}
      spellCheck={false}
      style={{ fontFamily: 'monospace' }}
      onChange={(event) => props.onChange(event.target.value)}
    />
  );
  return (
    <Flex vertical gap={4}>
      {plain ? (
        box
      ) : (
        <ErrorBoundary fallback={() => box}>
          <Suspense fallback={box}>
            <CodeEditor {...props} />
          </Suspense>
        </ErrorBoundary>
      )}
      <Checkbox
        checked={plain}
        onChange={(event) => {
          rememberPlainText(event.target.checked);
          setPlain(event.target.checked);
        }}
        data-testid="code-plain-text"
      >
        {t('pipelines.editor.plain')}
      </Checkbox>
    </Flex>
  );
}
