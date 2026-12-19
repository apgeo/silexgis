// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import TemplateInputsForm from './TemplateInputsForm.tsx';

/** An invented template's inputs: one of each kind the form draws, in an order no sort would give. */
const template = {
  reference: 'local/invented@1',
  builtIn: false,
  inputs: {
    type: 'object',
    required: ['path'],
    additionalProperties: false,
    properties: {
      path: { type: 'string', title: 'Path', description: 'Where it is.' },
      size: { type: 'integer', minimum: 1, maximum: 10, title: 'Size' },
      exact: { type: 'boolean', title: 'Exact' },
      colour: { type: 'string', enum: ['red', 'blue'], title: 'Colour' },
      formats: { type: 'array', items: { enum: ['one', 'two'] }, title: 'Formats' },
    },
  },
  example: { path: 'cave/example', size: 3 },
};

afterEach(cleanup);
beforeEach(async () => {
  await i18n.changeLanguage('en');
});

function draw(values: Record<string, unknown> = {}, extra: Partial<Parameters<typeof TemplateInputsForm>[0]> = {}) {
  const onChange = vi.fn();
  render(<TemplateInputsForm template={template} values={values} onChange={onChange} {...extra} />);
  return onChange;
}

describe('the form a template inputs give', () => {
  it('draws one field per input, in the schema order, labelled by its title with its help and example', () => {
    draw();
    expect(screen.getAllByTestId('template-input').map((row) => row.getAttribute('data-key'))).toEqual([
      'path',
      'size',
      'exact',
      'colour',
      'formats',
    ]);
    const path = screen.getByLabelText('Path');
    expect(path.getAttribute('placeholder')).toBe('cave/example');
    expect(screen.getByText('Where it is.')).toBeTruthy();
    expect(screen.getByLabelText('Size').getAttribute('placeholder')).toBe('3');
  });

  it('uses each control for its kind', () => {
    draw();
    expect(screen.getByLabelText('Path').tagName).toBe('INPUT');
    expect(screen.getByLabelText('Size').getAttribute('role')).toBe('spinbutton');
    expect(screen.getByRole('switch')).toBeTruthy();
    expect(screen.getByRole('combobox')).toBeTruthy();
    expect(screen.getAllByRole('checkbox').map((box) => box.closest('label')?.textContent)).toEqual(['one', 'two']);
  });

  it('writes a typed value and leaves an emptied one out', () => {
    const onChange = draw({ path: 'a', size: 4 });
    fireEvent.change(screen.getByLabelText('Path'), { target: { value: '' } });
    expect(onChange).toHaveBeenLastCalledWith({ size: 4 });
    fireEvent.change(screen.getByLabelText('Path'), { target: { value: 'b' } });
    expect(onChange).toHaveBeenLastCalledWith({ path: 'b', size: 4 });
    fireEvent.click(screen.getByRole('switch'));
    expect(onChange).toHaveBeenLastCalledWith({ path: 'a', size: 4, exact: true });
    fireEvent.click(screen.getAllByRole('checkbox')[1]!);
    expect(onChange).toHaveBeenLastCalledWith({ path: 'a', size: 4, formats: ['two'] });
  });

  it('leaves a choice of several out when none is chosen', () => {
    const onChange = draw({ formats: ['one'] });
    fireEvent.click(screen.getAllByRole('checkbox')[0]!);
    expect(onChange).toHaveBeenLastCalledWith({});
  });

  it('shows the server problem at its input', () => {
    draw({}, { errors: { size: 'Too large.' } });
    const size = screen.getAllByTestId('template-input').find((row) => row.getAttribute('data-key') === 'size')!;
    expect(within(size).getByText('Too large.')).toBeTruthy();
  });

  it('names a shipped template inputs in the reader language, and an installation own as written', async () => {
    const shipped = {
      reference: 'silexgis/default@1',
      builtIn: true,
      inputs: { type: 'object', properties: { thconfig: { type: 'string', title: 'Server words' }, other: { type: 'string', title: 'Kept' } } },
    };
    await i18n.changeLanguage('ro');
    render(<TemplateInputsForm template={shipped} values={{}} />);
    expect(screen.getByLabelText('Fișierul de configurație Therion')).toBeTruthy();
    expect(screen.getByLabelText('Kept')).toBeTruthy();
    cleanup();
    render(<TemplateInputsForm template={{ ...shipped, builtIn: false }} values={{}} />);
    expect(screen.getByLabelText('Server words')).toBeTruthy();
  });

  it('draws nothing to edit when read only', () => {
    draw({ path: 'a' }, { readOnly: true });
    expect((screen.getByLabelText('Path') as HTMLInputElement).disabled).toBe(true);
    expect((screen.getByRole('switch') as HTMLButtonElement).disabled).toBe(true);
  });
});
