// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { lastPartOf, nearbyPaths, pathOfName, rowPathOf, viewerPathOf } from './joinNames.ts';

describe('a station between a viewer and the list', () => {
  it("loses the survey the server compiles an upload in, once, and only on the upload's side", () => {
    expect(rowPathOf('new', 'upload.branch.0')).toBe('branch.0');
    expect(rowPathOf('new', 'upload.upload.0')).toBe('upload.0');
    expect(rowPathOf('new', 'branch.0')).toBe('branch.0');
    expect(rowPathOf('project', 'upload.branch.0')).toBe('upload.branch.0');
  });

  it('is found again in the model by the name Therion writes', () => {
    expect(pathOfName('12@north.system')).toBe('system.north.12');
    expect(pathOfName('7')).toBe('7');
    expect(viewerPathOf('new', '0@branch', ['upload.branch.0', 'upload.branch.1'])).toBe('upload.branch.0');
    expect(viewerPathOf('new', '0@branch', ['branch.0'])).toBe('branch.0');
    expect(viewerPathOf('project', '12@north.system', ['system.north.12'])).toBe('system.north.12');
    expect(viewerPathOf('project', '99@north.system', ['system.north.12'])).toBeNull();
    expect(viewerPathOf('project', '0@branch', ['upload.branch.0'])).toBeNull();
  });

  it('has the next numbers of its own survey beside it', () => {
    const loaded = ['a.1', 'a.2', 'a.3', 'a.4', 'a.5', 'a.6', 'a.10', 'a.x3', 'b.3', 'a.in.3', 'a.foot'];
    expect(nearbyPaths('a.3', loaded)).toEqual(['a.2', 'a.4', 'a.1', 'a.5', 'a.6']);
    expect(nearbyPaths('a.foot', loaded)).toEqual([]);
    expect(lastPartOf('a.in.3')).toBe('3');
  });
});
