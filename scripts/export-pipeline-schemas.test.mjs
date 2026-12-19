// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The schema export's own logic, without .NET: which schemas, where they go, how the checker is
// asked, and when a committed copy counts as stale. That the copies equal the server's constants is
// asserted by the server's tests, which have the constants.
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, it } from 'node:test';
import { defaultOut, differing, parseArgs, printCommand, schemaNames } from './export-pipeline-schemas.mjs';

describe('the pipeline schema export', () => {
  it('publishes the two schemas into the contract folder the documentation site takes', () => {
    assert.deepEqual(schemaNames, ['therion-1.json', 'pipeline-template-1.json']);
    assert.match(defaultOut.replaceAll('\\', '/'), /\/contract\/pipeline-file\/v1$/);
    for (const name of schemaNames) {
      const path = join(defaultOut, name);
      assert.ok(existsSync(path), `${path} is committed`);
      const schema = JSON.parse(readFileSync(path, 'utf8'));
      assert.equal(schema.$schema, 'https://json-schema.org/draft/2020-12/schema', name);
    }
  });

  it('asks the checker for each schema by name, never another way', () => {
    const [command, args] = printCommand('therion-1.json', null);
    assert.equal(command, 'dotnet');
    assert.deepEqual(args.slice(-2), ['--print-schema', 'therion-1.json']);
    assert.ok(args.some((a) => a.replaceAll('\\', '/').endsWith('server/src/SilexGis.PipelineLint/SilexGis.PipelineLint.csproj')));
    assert.deepEqual(printCommand('x.json', 'lint.dll'), ['dotnet', ['lint.dll', '--print-schema', 'x.json']]);
  });

  it('counts a copy as stale when one byte differs or it is missing', () => {
    assert.deepEqual(differing({ a: '{}', b: '{}' }, { a: '{}', b: '{} ' }), ['b']);
    assert.deepEqual(differing({ a: '{}' }, { a: null }), ['a']);
    assert.deepEqual(differing({ a: '{}' }, { a: '{}' }), []);
  });

  it('reads its options and refuses an unknown one', () => {
    assert.equal(parseArgs(['--check']).check, true);
    assert.equal(parseArgs(['--checker', 'x.dll']).checker, 'x.dll');
    assert.throws(() => parseArgs(['--checker']));
    assert.throws(() => parseArgs(['--write']));
  });
});
