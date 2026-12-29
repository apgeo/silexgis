// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef } from 'react';
import { theme } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  autocompletion,
  closeBrackets,
  closeBracketsKeymap,
  closeCompletion,
  completionKeymap,
  type CompletionContext,
} from '@codemirror/autocomplete';
import { defaultKeymap, history, historyKeymap } from '@codemirror/commands';
import { yaml } from '@codemirror/lang-yaml';
import { HighlightStyle, bracketMatching, indentOnInput, syntaxHighlighting } from '@codemirror/language';
import { lintGutter, nextDiagnostic, setDiagnostics, type Diagnostic } from '@codemirror/lint';
import { Compartment, EditorState } from '@codemirror/state';
import { EditorView, closeHoverTooltips, hasHoverTooltips, highlightActiveLine, keymap, lineNumbers } from '@codemirror/view';
import { tags } from '@lezer/highlight';
import { placeOf, suggestionsAt, type SchemaNode } from './schemaCompletion.ts';

/** Where something is wrong, from one, and what in the reader's words. */
export interface CodeMark {
  line: number;
  column: number | null;
  message: string;
}

export interface CodeEditorProps {
  id?: string;
  value: string;
  onChange: (text: string) => void;
  readOnly?: boolean;
  /** What a screen reader calls it. */
  label: string;
  schema?: SchemaNode;
  marks: readonly CodeMark[];
}

/** Closes the list of names or the sentence about a mistake, whichever is open; false when neither is. */
function closeWhatIsOpen(view: EditorView): boolean {
  if (closeCompletion(view)) return true;
  if (!hasHoverTooltips(view.state)) return false;
  view.dispatch({ effects: closeHoverTooltips });
  return true;
}

/** The mark as a range of the text as it is now; it can have grown shorter since the mark was made. */
function diagnosticOf(state: EditorState, mark: CodeMark): Diagnostic {
  const line = state.doc.line(Math.min(Math.max(mark.line, 1), state.doc.lines));
  const from = Math.min(line.from + Math.max((mark.column ?? 1) - 1, 0), line.to);
  const word = /^[^\s,:{}[\]]+/.exec(state.sliceDoc(from, line.to));
  return { from, to: word ? from + word[0].length : Math.max(line.to, from), severity: 'error', message: mark.message };
}

/**
 * A code editor for a pipeline file or a template's JSON: colours, completion from the published
 * schema, and the problems the server found marked where they are.
 *
 * The Tab key is left alone, so it moves on to the next field as everywhere else and nobody is
 * caught in the text; Enter keeps the indentation. Loaded only when it is shown.
 */
export default function CodeEditor({ id, value, onChange, readOnly = false, label, schema, marks }: CodeEditorProps) {
  const { t, i18n } = useTranslation();
  const { token } = theme.useToken();
  const box = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView | null>(null);
  const settings = useRef(new Compartment());
  // What the editor's own callbacks read, so that it is made once and not at every render.
  const latest = useRef({ onChange, schema });
  latest.current = { onChange, schema };

  useEffect(() => {
    const complete = (context: CompletionContext) => {
      const place = latest.current.schema && placeOf(context.state.sliceDoc(0, context.pos));
      if (!place || (!context.explicit && place.word === '' && place.at !== 'value')) return null;
      const options = suggestionsAt(place, latest.current.schema!).map((found) => ({
        label: found.label,
        type: found.kind === 'key' ? 'property' : 'enum',
        info: found.description,
        apply: place.quoted || found.kind === 'value' ? found.label : `${found.label}:${found.nested ? '' : ' '}`,
      }));
      return options.length > 0 ? { from: context.pos - place.word.length, options, validFor: /^[\w./-]*$/ } : null;
    };
    const editor = new EditorView({
      parent: box.current!,
      state: EditorState.create({
        doc: value,
        extensions: [
          lineNumbers(),
          history(),
          indentOnInput(),
          bracketMatching(),
          closeBrackets(),
          highlightActiveLine(),
          yaml(),
          autocompletion({ override: [complete] }),
          lintGutter(),
          EditorView.lineWrapping,
          EditorView.updateListener.of((update) => {
            if (update.docChanged) latest.current.onChange(update.state.doc.toString());
          }),
          keymap.of([
            // Escape that closed something here goes no further: the dialog around the text closes at the
            // same key, and would take what was typed with it.
            { key: 'Escape', run: closeWhatIsOpen, stopPropagation: true },
            ...closeBracketsKeymap,
            ...completionKeymap,
            ...historyKeymap,
            ...defaultKeymap,
            { key: 'F8', run: nextDiagnostic },
          ]),
          settings.current.of([]),
        ],
      }),
    });
    view.current = editor;
    return () => {
      view.current = null;
      editor.destroy();
    };
    // Made once: what changes afterwards is given to it by the effects below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    const colour = (color: string) => ({ color });
    view.current?.dispatch({
      effects: settings.current.reconfigure([
        EditorState.readOnly.of(readOnly),
        EditorState.phrases.of({ Completions: t('pipelines.editor.completions'), Diagnostics: t('pipelines.editor.problems') }),
        EditorView.contentAttributes.of({ 'aria-label': label, spellcheck: 'false', ...(id ? { id } : {}) }),
        EditorView.theme(
          {
            '&': {
              border: `1px solid ${token.colorBorder}`,
              borderRadius: `${token.borderRadius}px`,
              backgroundColor: token.colorBgContainer,
              color: token.colorText,
              fontSize: `${token.fontSize}px`,
            },
            '&.cm-focused': { outline: `2px solid ${token.colorPrimaryBorder}`, outlineOffset: '1px' },
            '.cm-scroller': { fontFamily: token.fontFamilyCode, minHeight: '12em', maxHeight: '36em' },
            '.cm-content': { caretColor: token.colorText },
            '.cm-cursor': { borderLeftColor: token.colorText },
            '.cm-gutters': { backgroundColor: token.colorFillQuaternary, color: token.colorTextSecondary, border: 'none' },
            '.cm-activeLine': { backgroundColor: token.colorFillQuaternary },
            '&.cm-focused .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection': {
              backgroundColor: token.controlItemBgActive,
            },
            '.cm-tooltip': {
              backgroundColor: token.colorBgElevated,
              color: token.colorText,
              border: `1px solid ${token.colorBorderSecondary}`,
              maxWidth: '32em',
            },
            '.cm-tooltip-autocomplete > ul > li[aria-selected]': { backgroundColor: token.colorPrimary, color: token.colorTextLightSolid },
          },
          { dark: token.colorBgContainer !== '#ffffff' },
        ),
        syntaxHighlighting(
          HighlightStyle.define([
            { tag: [tags.propertyName, tags.definition(tags.propertyName)], ...colour(token.colorLink) },
            { tag: [tags.string, tags.special(tags.string)], ...colour(token.colorSuccessText) },
            { tag: [tags.number, tags.bool, tags.null, tags.keyword], ...colour(token.colorWarningText) },
            { tag: tags.comment, ...colour(token.colorTextSecondary), fontStyle: 'italic' },
          ]),
        ),
      ]),
    });
  }, [id, readOnly, label, token, t, i18n.language]);

  useEffect(() => {
    const editor = view.current;
    if (editor && value !== editor.state.doc.toString()) {
      editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: value } });
    }
  }, [value]);

  // Given to the editor when they come, not looked for by it: they are the server's, and come after
  // the pause in the typing in which an editor's own check would have run.
  useEffect(() => {
    const editor = view.current;
    editor?.dispatch(setDiagnostics(editor.state, marks.map((mark) => diagnosticOf(editor.state, mark))));
  }, [marks]);

  return <div ref={box} data-testid="code-editor" />;
}
