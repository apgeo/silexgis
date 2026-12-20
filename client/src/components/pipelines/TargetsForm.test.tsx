// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import TargetsForm, { type TargetDraft } from './TargetsForm.tsx';
import { targetFieldsOf } from './pipelineDefinition.ts';

/**
 * All the settings of a link with no template: several targets, each keeping or not its
 * configuration's own exports, writing or not the cave record's figures, and saying where each
 * output is published.
 */

afterEach(cleanup);
beforeEach(async () => {
  await i18n.changeLanguage('en');
});

function draw(targets: TargetDraft[], extra: Partial<Parameters<typeof TargetsForm>[0]> = {}) {
  const onChange = vi.fn();
  render(<TargetsForm targets={targets} onChange={onChange} {...extra} />);
  return onChange;
}

const main = () => targetFieldsOf({ id: 'main', thconfig: 'cave/thconfig' });

/** Opens an antd select by its accessible name and picks an option by its text. */
function pick(label: string, option: string, scope: HTMLElement = document.body) {
  const select = within(scope).getByRole('combobox', { name: label });
  fireEvent.mouseDown(select);
  const options = screen.getAllByText(option).filter((element) => element.closest('.ant-select-item-option'));
  fireEvent.click(options[options.length - 1]!);
}

describe('the targets form', () => {
  it('adds a target under a name the others do not use, and removes one where there are several', () => {
    let onChange = draw([main()]);
    expect(screen.queryByTestId('target-0-remove')).toBeNull();
    fireEvent.click(screen.getByTestId('target-add'));
    const [targets] = onChange.mock.lastCall as [TargetDraft[]];
    expect(targets.map((target) => target.id)).toEqual(['main', 'target2']);
    cleanup();
    onChange = draw(targets);
    fireEvent.click(screen.getByTestId('target-1-remove'));
    expect((onChange.mock.lastCall as [TargetDraft[]])[0].map((target) => target.id)).toEqual(['main']);
  });

  it('stops adding targets at the most the server builds', () => {
    draw([main(), { ...main(), id: 'two' }], { maxTargets: 2 });
    expect((screen.getByTestId('target-add') as HTMLButtonElement).disabled).toBe(true);
  });

  it("switches the configuration's own exports and the cave record's figures", () => {
    const onChange = draw([main()]);
    fireEvent.click(screen.getByRole('switch'));
    expect((onChange.mock.lastCall as [TargetDraft[]])[0][0]!.ownExports).toBe(true);
    fireEvent.click(within(screen.getByTestId('target-0-record-length')).getByText('Write from the survey'));
    expect((onChange.mock.lastCall as [TargetDraft[]])[0][0]!.caveRecord).toEqual({ length: 'update', depth: 'keep' });
  });

  it("takes a file of the project's own, and keeps the configuration's exports for it", () => {
    const onChange = draw([main()]);
    fireEvent.click(screen.getByTestId('target-0-output-take'));
    const [target] = (onChange.mock.lastCall as [TargetDraft[]])[0];
    expect(target!.outputs).toEqual([{ id: '', export: '', fromThconfig: '' }]);
    expect(target!.ownExports).toBe(true);
  });

  it("warns that a file of the project's own needs its own exports kept", () => {
    draw([{ ...main(), outputs: [{ id: 'outline', export: '', fromThconfig: 'cave/outline.kml' }] }]);
    expect(screen.getByText(i18n.t('pipelines.definition.ownExportsNeeded'))).toBeTruthy();
  });

  it('offers for each output only where it can be published, and a map sheet for a plan in PDF published as a document', () => {
    const onChange = draw([{ ...main(), outputs: [{ id: 'plan-pdf', export: 'plan-pdf', publishTo: 'document' }, { id: 'kml', export: 'kml' }] }]);
    expect(screen.getByTestId('target-0-output-0-map-sheet')).toBeTruthy();
    const kml = screen.getByTestId('target-0-output-1');
    fireEvent.mouseDown(within(kml).getByRole('combobox', { name: 'Published as' }));
    expect(screen.getAllByText('Vector layer').length).toBeGreaterThan(0);
    expect(screen.queryAllByText('3D model').filter((element) => element.closest('.ant-select-item-option'))).toHaveLength(0);
    pick('Published as', 'Vector layer', kml);
    expect((onChange.mock.lastCall as [TargetDraft[]])[0][0]!.outputs[1]).toMatchObject({ publishTo: 'vector-layer' });
  });

  it('puts a problem the server found at the target and member its pointer named', () => {
    draw([main(), { ...main(), id: 'two' }], { errors: { 1: { thconfig: 'No such file.' } } });
    expect(within(screen.getByTestId('target-1')).getByText('No such file.')).toBeTruthy();
    expect(within(screen.getByTestId('target-0')).queryByText('No such file.')).toBeNull();
  });

  it('draws nothing to change when read only', () => {
    draw([main()], { readOnly: true });
    expect(screen.queryByTestId('target-add')).toBeNull();
    expect(screen.queryByTestId('target-0-output-add')).toBeNull();
  });
});
