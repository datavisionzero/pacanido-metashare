// M6-05: SemVer selection of the image tags for stable releases and numbered release candidates.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { describe, test } from 'node:test';

import { compareVersions, parseReleaseTag, selectImageTags } from '../release-tags.mjs';

const script = fileURLToPath(new URL('../release-tags.mjs', import.meta.url));

describe('M6-05 release tag selection', () => {
  test('a stable tag pushes its exact version and latest when it is the newest stable release', () => {
    const plan = selectImageTags('v0.1.0', ['v0.1.0-rc.1', 'v0.1.0-rc.2', 'v0.1.0']);
    assert.deepEqual(plan, {
      version: '0.1.0',
      group: 'stable',
      prerelease: false,
      moving: 'latest',
      tags: ['0.1.0', 'latest'],
    });
  });

  test('a numbered release candidate pushes its exact version and rc, and is a pre-release', () => {
    const plan = selectImageTags('v0.1.0-rc.2', ['v0.1.0-rc.1']);
    assert.deepEqual(plan, {
      version: '0.1.0-rc.2',
      group: 'rc',
      prerelease: true,
      moving: 'rc',
      tags: ['0.1.0-rc.2', 'rc'],
    });
  });

  test('the very first release of each group advances its moving tag', () => {
    assert.deepEqual(selectImageTags('v0.1.0-rc.1', []).tags, ['0.1.0-rc.1', 'rc']);
    assert.deepEqual(selectImageTags('v0.1.0', []).tags, ['0.1.0', 'latest']);
  });

  test('an older stable release published later keeps only its exact tag', () => {
    const plan = selectImageTags('v0.1.1', ['v0.1.0', 'v0.2.0', 'v0.1.1']);
    assert.deepEqual(plan.tags, ['0.1.1']);
    assert.equal(plan.moving, null);
  });

  test('an older release candidate published later keeps only its exact tag', () => {
    assert.deepEqual(selectImageTags('v0.1.0-rc.2', ['v0.1.0-rc.1', 'v0.1.0-rc.3']).tags, [
      '0.1.0-rc.2',
    ]);
    assert.deepEqual(selectImageTags('v0.1.1-rc.1', ['v0.2.0-rc.1']).tags, ['0.1.1-rc.1']);
  });

  test('the groups are independent: a release candidate never moves latest and a stable release never moves rc', () => {
    // 0.2.0-rc.1 is newer than 0.1.5 but belongs to the other group, so 0.1.5 still advances latest.
    assert.deepEqual(selectImageTags('v0.1.5', ['v0.1.4', 'v0.2.0-rc.1']).tags, [
      '0.1.5',
      'latest',
    ]);
    // The stable 0.2.0 is newer than 0.2.0-rc.2 but does not hold rc back.
    assert.deepEqual(selectImageTags('v0.2.0-rc.2', ['v0.2.0', 'v0.2.0-rc.1']).tags, [
      '0.2.0-rc.2',
      'rc',
    ]);
    assert.ok(!selectImageTags('v9.9.9-rc.1', []).tags.includes('latest'));
    assert.ok(!selectImageTags('v9.9.9', []).tags.includes('rc'));
  });

  test('full semantic versions are compared numerically, not as text', () => {
    assert.deepEqual(selectImageTags('v0.10.0', ['v0.9.0', 'v0.2.0']).tags, ['0.10.0', 'latest']);
    assert.deepEqual(selectImageTags('v0.9.0', ['v0.10.0']).tags, ['0.9.0']);
    assert.deepEqual(selectImageTags('v1.0.0-rc.10', ['v1.0.0-rc.9', 'v1.0.0-rc.2']).tags, [
      '1.0.0-rc.10',
      'rc',
    ]);
    assert.deepEqual(selectImageTags('v1.0.0-rc.9', ['v1.0.0-rc.10']).tags, ['1.0.0-rc.9']);
    assert.deepEqual(selectImageTags('v2.0.0-rc.1', ['v1.9.9-rc.12']).tags, ['2.0.0-rc.1', 'rc']);
    assert.deepEqual(selectImageTags('v1.2.3', ['v1.2.10']).tags, ['1.2.3']);
  });

  test('a sequence published out of order never moves a moving tag backward', () => {
    const published = [];
    const moving = { latest: null, rc: null };
    for (const tag of [
      'v0.1.0-rc.1',
      'v0.1.0-rc.3',
      'v0.1.0-rc.2',
      'v0.1.0',
      'v0.2.0',
      'v0.1.1',
      'v0.2.1-rc.1',
    ]) {
      published.push(tag);
      const plan = selectImageTags(tag, published);
      assert.ok(plan.tags.includes(plan.version), `${tag} keeps its exact tag`);
      if (plan.moving) moving[plan.moving] = plan.version;
    }
    assert.deepEqual(moving, { latest: '0.2.0', rc: '0.2.1-rc.1' });
  });

  test('republishing the newest version (a rerun) advances its moving tag again', () => {
    assert.deepEqual(selectImageTags('v0.2.0', ['v0.1.0', 'v0.2.0']).tags, ['0.2.0', 'latest']);
  });

  test('exact tags stay pinned: every plan contains the exact version and at most one moving tag', () => {
    for (const [tag, existing] of [
      ['v0.1.0', ['v0.3.0']],
      ['v0.1.0-rc.1', ['v0.1.0-rc.4']],
      ['v3.0.0', []],
    ]) {
      const plan = selectImageTags(tag, existing);
      assert.equal(plan.tags[0], tag.slice(1));
      assert.ok(plan.tags.length <= 2);
    }
  });

  test('malformed tags are rejected', () => {
    for (const tag of [
      '0.1.0',
      'v0.1',
      'v0.1.0.1',
      'v01.0.0',
      'v0.01.0',
      'v0.1.00',
      'v0.1.0-rc',
      'v0.1.0-rc.0',
      'v0.1.0-rc.01',
      'v0.1.0-rc1',
      'v0.1.0-RC.1',
      'v0.1.0-beta.1',
      'v0.1.0-rc.1.1',
      'v0.1.0+build.1',
      'v0.1.0-rc.1+build',
      'V0.1.0',
      'latest',
      'rc',
      ' v0.1.0',
      'v0.1.0\n',
      '',
    ]) {
      assert.equal(parseReleaseTag(tag), null, JSON.stringify(tag));
      assert.throws(() => selectImageTags(tag, []), /not a release tag/, JSON.stringify(tag));
    }
  });

  test('malformed or foreign existing tags are ignored when comparing', () => {
    const existing = ['v9.0.0-beta.1', 'v09.0.0', 'release-9', 'v9', 'nightly', '', 'v0.1.0-rc.1'];
    assert.deepEqual(selectImageTags('v0.1.0', existing).tags, ['0.1.0', 'latest']);
    assert.deepEqual(selectImageTags('v0.1.0-rc.2', existing).tags, ['0.1.0-rc.2', 'rc']);
  });

  test('versions beyond the safe integer range compare exactly', () => {
    const big = 'v0.0.9007199254740993';
    assert.deepEqual(selectImageTags(big, ['v0.0.9007199254740992']).tags, [
      '0.0.9007199254740993',
      'latest',
    ]);
    assert.equal(
      compareVersions(parseReleaseTag('v0.0.9007199254740992'), parseReleaseTag(big)),
      -1,
    );
  });

  test('the command prints the outputs for the workflow and reads existing tags from a file', () => {
    const output = execFileSync(
      process.execPath,
      [script, '--tag', 'v0.1.0-rc.2', '--image', 'ghcr.io/owner/metashare', '--existing', '-'],
      { input: 'v0.1.0-rc.1\nv0.1.0-rc.3\n', encoding: 'utf8' },
    );
    assert.equal(
      output,
      [
        'version=0.1.0-rc.2',
        'group=rc',
        'prerelease=true',
        'moving=',
        'tags=0.1.0-rc.2',
        'refs=ghcr.io/owner/metashare:0.1.0-rc.2',
        '',
      ].join('\n'),
    );
  });

  test('the command exits 2 for a malformed tag or image name and prints no outputs', () => {
    for (const args of [
      ['--tag', 'v0.1.0-beta.1', '--existing', '-'],
      ['--tag', 'v0.1.0', '--image', 'GHCR.io/Owner/Name', '--existing', '-'],
      ['--tag', 'v0.1.0', '--image', 'ghcr.io/owner/name:tag', '--existing', '-'],
      ['--tag'],
    ]) {
      const result = spawnSync(process.execPath, [script, ...args], {
        input: '',
        encoding: 'utf8',
      });
      assert.equal(result.status, 2, args.join(' '));
      assert.equal(result.stdout, '');
    }
  });
});
