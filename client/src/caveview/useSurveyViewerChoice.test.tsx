// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, renderHook } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { useUiPrefsStore } from '../stores/uiPrefsStore.ts';
import { useSurveyViewerChoice } from './useSurveyViewerChoice.ts';

beforeEach(() => {
  useUiPrefsStore.setState({ surveyViewer: undefined });
});

describe('useSurveyViewerChoice', () => {
  it('opens in the embedded viewer for a reader who never chose, and offers both', () => {
    const { result } = renderHook(() => useSurveyViewerChoice('modelWindow'));
    expect(result.current.viewer).toBe('caveview');
    expect(result.current.offered).toEqual(['caveview', 'lochviewer']);
  });

  it('shows the viewer chosen and remembers it for the next place opened', () => {
    const { result } = renderHook(() => useSurveyViewerChoice('modelWindow'));
    act(() => result.current.choose('lochviewer'));
    expect(result.current.viewer).toBe('lochviewer');
    expect(useUiPrefsStore.getState().surveyViewer).toBe('lochviewer');

    const next = renderHook(() => useSurveyViewerChoice('popOutWindow'));
    expect(next.result.current.viewer).toBe('lochviewer');
  });

  it('leaves a place already on screen with the viewer it has when another place chooses', () => {
    const pane = renderHook(() => useSurveyViewerChoice('mapPane'));
    const modelWindow = renderHook(() => useSurveyViewerChoice('modelWindow'));
    act(() => modelWindow.result.current.choose('lochviewer'));
    pane.rerender();
    expect(pane.result.current.viewer).toBe('caveview');
  });

  it('goes back to the embedded viewer without forgetting what the reader chose', () => {
    useUiPrefsStore.setState({ surveyViewer: 'lochviewer' });
    const { result } = renderHook(() => useSurveyViewerChoice('modelWindow'));
    expect(result.current.viewer).toBe('lochviewer');
    act(() => result.current.fallBack());
    expect(result.current.viewer).toBe('caveview');
    expect(useUiPrefsStore.getState().surveyViewer).toBe('lochviewer');
  });

  it('starts again from the remembered choice when the place opens another model', () => {
    const { result, rerender } = renderHook(({ opened }) => useSurveyViewerChoice('modelWindow', opened), {
      initialProps: { opened: 'model-1' as string | null },
    });
    expect(result.current.viewer).toBe('caveview');
    // Chosen in another place meanwhile: the model on screen keeps its viewer…
    useUiPrefsStore.setState({ surveyViewer: 'lochviewer' });
    rerender({ opened: 'model-1' });
    expect(result.current.viewer).toBe('caveview');
    // …and the next model opened here starts where the choice now is.
    rerender({ opened: 'model-2' });
    expect(result.current.viewer).toBe('lochviewer');
  });

  it('takes a stored value that names neither viewer for no choice', () => {
    useUiPrefsStore.setState({ surveyViewer: 'another' as never });
    const { result } = renderHook(() => useSurveyViewerChoice('uploadResult'));
    expect(result.current.viewer).toBe('caveview');
  });
});
