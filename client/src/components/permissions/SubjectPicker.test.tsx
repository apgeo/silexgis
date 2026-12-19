// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

vi.mock('../../api/hooks.ts', () => ({
  useCavingGroups: () => ({ data: [{ id: 'g1', name: 'Invented club' }] }),
  useUserSearch: () => ({ data: [] }),
}));

const { default: SubjectPicker } = await import('./SubjectPicker.tsx');

afterEach(cleanup);

const draw = (accountsOnly?: boolean) =>
  render(
    <SubjectPicker
      kind="cavingGroup"
      subjectId={undefined}
      onKindChange={() => {}}
      onSubjectChange={() => {}}
      accountsOnly={accountsOnly}
    />,
  );

describe('SubjectPicker', () => {
  it('offers a choice between an account and a caving group by default', () => {
    draw();
    expect(screen.getByLabelText(i18n.t('permissions.subjectKindLabel'))).toBeTruthy();
    expect(screen.getByLabelText(i18n.t('permissions.cavingGroupLabel'))).toBeTruthy();
  });

  it('offers accounts only, with no choice of kind, when asked to', () => {
    draw(true);
    expect(screen.queryByLabelText(i18n.t('permissions.subjectKindLabel'))).toBeNull();
    expect(screen.queryByLabelText(i18n.t('permissions.cavingGroupLabel'))).toBeNull();
    expect(screen.getByLabelText(i18n.t('permissions.userLabel'))).toBeTruthy();
  });
});
