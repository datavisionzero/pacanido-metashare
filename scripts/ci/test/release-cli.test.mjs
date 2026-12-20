// MF2-13: the release checks must also run when the checkout is reached through a directory link.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { copyFileSync, mkdtempSync, rmSync, symlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';

function linkedCheckout(t) {
  const dir = mkdtempSync(join(tmpdir(), 'metashare-release-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const link = join(dir, 'checkout');
  symlinkSync(join(import.meta.dirname, '../../..'), link, 'junction');
  return { dir, scripts: join(link, 'scripts/ci') };
}

test('release tag selection runs through a linked checkout', (t) => {
  const { scripts } = linkedCheckout(t);
  const result = execFileSync(
    process.execPath,
    [join(scripts, 'release-tags.mjs'), '--tag', 'v0.1.0-rc.4', '--existing', '-'],
    { input: 'v0.1.0-rc.3\n', encoding: 'utf8' },
  );
  assert.match(result, /^tags=0\.1\.0-rc\.4 rc$/m);
});

test('Compose pinning through a linked checkout writes the image and rejects a different tag', (t) => {
  const { dir, scripts } = linkedCheckout(t);
  const command = join(scripts, 'pin-compose.mjs');
  const copy = join(dir, 'compose.yaml');
  copyFileSync(new URL('../../../deploy/compose.yaml', import.meta.url), copy);
  const image = 'ghcr.io/owner/metashare:0.2.0-rc.1';
  execFileSync(process.execPath, [command, '--pin', image, copy]);
  const read = execFileSync(process.execPath, [command, '--read', copy], { encoding: 'utf8' });
  assert.equal(read.trim(), image);
  const check = spawnSync(process.execPath, [command, '--check', '0.2.0', copy], {
    encoding: 'utf8',
  });
  assert.equal(check.status, 1);
  assert.match(check.stderr, /pins version "0\.2\.0-rc\.1"/);
});
