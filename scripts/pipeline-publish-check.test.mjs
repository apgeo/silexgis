// SPDX-License-Identifier: AGPL-3.0-or-later

// The pure parts of the publishing check: the invented project it commits, and how it judges what
// a publication left in the cave.
//
// Run from the repository root with `node --test "scripts/**/*.test.mjs"`.

import { strict as assert } from 'node:assert';
import { describe, it } from 'node:test';
import { judgePublication, parseArgs, pipelineFile, projectFiles } from './pipeline-publish-check.mjs';

const expected = [['north', 'lox'], ['north', 'plan-pdf'], ['south', 'plan-pdf']];

function slots(modelId = 'model-1') {
  return [
    { targetId: 'north', outputId: 'lox', role: 'model', entityId: modelId },
    { targetId: 'north', outputId: 'plan-pdf', role: 'document', entityId: 'doc-n' },
    { targetId: 'south', outputId: 'plan-pdf', role: 'document', entityId: 'doc-s' },
  ];
}

const hashes = { 'north/lox': 'a', 'north/plan-pdf': 'b', 'south/plan-pdf': 'c' };
const before = {
  'north/lox': { entityId: 'model-1' },
  'north/plan-pdf': { entityId: 'doc-n', revision: 1 },
  'south/plan-pdf': { entityId: 'doc-s', revision: 1 },
};

describe('the invented project', () => {
  it('has two targets, only one of which makes the model', () => {
    const file = pipelineFile();
    assert.match(file, /- id: north\n {4}thconfig: north\/main\.thconfig\n {4}outputs: \[lox, plan-pdf\]/);
    assert.match(file, /- id: south\n {4}thconfig: south\/main\.thconfig\n {4}outputs: \[plan-pdf\]/);
  });

  it('changes both surveys from one version to the next and nothing else', () => {
    const first = projectFiles(1);
    const second = projectFiles(2);
    const changed = Object.keys(first).filter((name) => first[name] !== second[name]);
    assert.deepEqual(changed.sort(), ['north/cave.th', 'south/cave.th']);
  });
});

describe('judging a publication', () => {
  it('passes a model kept, a revision more for each plan and "latest" answering the release', () => {
    const problems = judgePublication({
      expected, slots: slots(), before, revisions: { 'north/plan-pdf': 2, 'south/plan-pdf': 2 },
      latest: { ...hashes }, releaseHashes: hashes,
    });
    assert.deepEqual(problems, []);
  });

  it('fails a model made anew, a plan not revised and "latest" answering something else', () => {
    const problems = judgePublication({
      expected, slots: slots('model-2'), before, revisions: { 'north/plan-pdf': 2, 'south/plan-pdf': 1 },
      latest: { ...hashes, 'north/lox': 'z' }, releaseHashes: hashes,
    });
    assert.equal(problems.length, 3);
    assert.match(problems.join('\n'), /changed id/);
    assert.match(problems.join('\n'), /south\/plan-pdf's document is at revision 1, not 2/);
    assert.match(problems.join('\n'), /"latest" of north\/lox/);
  });

  it('fails an output the publication gave no thing', () => {
    const problems = judgePublication({
      expected, slots: slots().slice(0, 2), before: null, revisions: {}, latest: { ...hashes }, releaseHashes: hashes,
    });
    assert.deepEqual(problems, ['south/plan-pdf has no thing of the cave']);
  });
});

describe('the arguments', () => {
  it('reads the image, the build and the keep switch, and refuses anything else', () => {
    assert.deepEqual(parseArgs(['--image', 'x:1', '--build', '--keep']), { image: 'x:1', build: true, keep: true });
    assert.throws(() => parseArgs(['--image']), /needs a tag/);
    assert.throws(() => parseArgs(['--fast']), /unknown argument/);
  });
});
