// SPDX-License-Identifier: AGPL-3.0-or-later
import { renderHook } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePipelineTemplatesShown } from './pipelineTemplatesAccess.ts';

const state = vi.hoisted(() => ({
  enabled: true as boolean | undefined,
}));

vi.mock('../../api/hooks.ts', () => ({
  usePipelineStatus: () => ({ data: state.enabled === undefined ? undefined : { enabled: state.enabled } }),
}));

const shown = () => renderHook(() => usePipelineTemplatesShown()).result.current;

describe('usePipelineTemplatesShown', () => {
  beforeEach(() => {
    state.enabled = true;
  });

  it('is true wherever the installation builds repositories: everybody signed in may read the templates', () => {
    expect(shown()).toBe(true);
  });

  it('is false where the installation builds no repositories, or has not said yet', () => {
    state.enabled = false;
    expect(shown()).toBe(false);
    state.enabled = undefined;
    expect(shown()).toBe(false);
  });
});
