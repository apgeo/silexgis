// SPDX-License-Identifier: AGPL-3.0-or-later
import assert from 'node:assert/strict';
import { test } from 'node:test';

import { forTheApi } from './e2e-env.mjs';
import { converterEnvironment } from './e2e-write-up-pdf.mjs';

test('the application and the spec are told the same address, and the runner passes it on', () => {
  const told = converterEnvironment('3111');
  assert.equal(told.SILEXGIS_E2E_CONVERTER_PORT, '3111');

  // The runner lays its own settings over the caller's; the converter's are not among those it owns.
  const api = forTheApi(told, {});
  assert.equal(api.SILEXGIS__Conversion__Enabled, 'true');
  assert.equal(api.SILEXGIS__Conversion__Url, 'http://127.0.0.1:3111');
});

test('a port that is not one is refused before a stack is started for it', () => {
  assert.throws(() => converterEnvironment('three'), /not a port number/);
});
