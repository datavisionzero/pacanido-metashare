// M6-05 and M6-06: the Compose configuration of a release pins the application image to its exact version.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { describe, test } from 'node:test';

import { pinComposeImage, readPinnedImage, readPinnedVersion } from '../pin-compose.mjs';

const compose = readFileSync(new URL('../../../deploy/compose.yaml', import.meta.url), 'utf8');

describe('M6-05 pinned Compose configuration', () => {
  test('deploy/compose.yaml pins the GHCR image to an exact release version', () => {
    const reference = readPinnedImage(compose);
    assert.match(reference, /^ghcr\.io\/[a-z0-9._-]+\/[a-z0-9._-]+:\d+\.\d+\.\d+(-rc\.[1-9]\d*)?$/);
    assert.notEqual(readPinnedVersion(compose), 'latest');
    assert.notEqual(readPinnedVersion(compose), 'rc');
  });

  test('pinning replaces only the default image of the marked line', () => {
    const pinned = pinComposeImage(compose, 'ghcr.io/owner/metashare:0.2.0-rc.3');
    assert.equal(readPinnedImage(pinned), 'ghcr.io/owner/metashare:0.2.0-rc.3');
    assert.equal(readPinnedVersion(pinned), '0.2.0-rc.3');
    const before = compose.split('\n');
    const after = pinned.split('\n');
    assert.equal(after.length, before.length);
    const changed = after.flatMap((line, i) => (line === before[i] ? [] : [line]));
    assert.deepEqual(changed, [
      '    image: ${METASHARE_IMAGE:-ghcr.io/owner/metashare:0.2.0-rc.3} # metashare-image-pin',
    ]);
    // The operator's override stays possible and PostgreSQL keeps its pinned major version.
    assert.match(pinned, /image: postgres:18-alpine/);
  });

  test('pinning is idempotent', () => {
    const once = pinComposeImage(compose, 'ghcr.io/owner/metashare:1.0.0');
    assert.equal(pinComposeImage(once, 'ghcr.io/owner/metashare:1.0.0'), once);
  });

  test('a moving tag, a missing tag, or an uppercase name cannot be pinned by accident of format', () => {
    assert.throws(() => pinComposeImage(compose, 'ghcr.io/owner/metashare'), /exact tag/);
    assert.throws(() => pinComposeImage(compose, 'GHCR.io/Owner/metashare:1.0.0'), /exact tag/);
    assert.throws(() => pinComposeImage(compose, 'ghcr.io/owner/metashare:1.0.0 # x'), /exact tag/);
  });

  test('a file without exactly one marked line is refused', () => {
    assert.throws(() => pinComposeImage('services: {}\n', 'ghcr.io/o/n:1.0.0'), /exactly one line/);
    const twice = `${compose}\n# metashare-image-pin\n`;
    assert.throws(() => readPinnedImage(twice), /exactly one line/);
  });
});
