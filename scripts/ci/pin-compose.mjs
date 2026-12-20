#!/usr/bin/env node
// Pins the application image of deploy/compose.yaml (Vision, "Releases and updates"; decision record 0029).
//
// The line that carries the marker `# metashare-image-pin` holds the default image of the `app` service as
// `${METASHARE_IMAGE:-<image>:<version>}`. The release pins it to the exact version it publishes; an operator can still
// select another image with METASHARE_IMAGE in .env.
//
// Usage:
//   node scripts/ci/pin-compose.mjs --read FILE                 print the pinned image reference
//   node scripts/ci/pin-compose.mjs --check VERSION FILE        exit 1 unless the pinned tag is exactly VERSION
//   node scripts/ci/pin-compose.mjs --pin IMAGE:VERSION FILE    rewrite FILE in place with that pin

import { existsSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';

const MARKER = '# metashare-image-pin';
const PIN = /\$\{METASHARE_IMAGE:-([^}\s]+)\}/;
const REFERENCE = /^[a-z0-9.-]+(?::[0-9]+)?(?:\/[a-z0-9._-]+)+:[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$/;

function pinLine(lines) {
  const indexes = lines.flatMap((line, i) => (line.includes(MARKER) ? [i] : []));
  if (indexes.length !== 1) {
    throw new Error(`Expected exactly one line with "${MARKER}", found ${indexes.length}.`);
  }
  const index = indexes[0];
  const match = PIN.exec(lines[index]);
  if (!match)
    throw new Error(`The line with "${MARKER}" has no \${METASHARE_IMAGE:-<image>} default.`);
  return { index, match };
}

/** Returns the pinned image reference, for example `ghcr.io/owner/name:0.1.0`. */
export function readPinnedImage(text) {
  return pinLine(text.split('\n')).match[1];
}

/** Returns the tag part of the pinned image reference. */
export function readPinnedVersion(text) {
  const reference = readPinnedImage(text);
  const slash = reference.lastIndexOf('/');
  const colon = reference.lastIndexOf(':');
  return colon > slash ? reference.slice(colon + 1) : '';
}

/** Returns the Compose file with the image default of the marked line replaced by `reference`. */
export function pinComposeImage(text, reference) {
  if (!REFERENCE.test(reference)) {
    throw new Error('The image reference must be a lowercase image name with an exact tag.');
  }
  const lines = text.split('\n');
  const { index } = pinLine(lines);
  lines[index] = lines[index].replace(PIN, `\${METASHARE_IMAGE:-${reference}}`);
  return lines.join('\n');
}

function main(argv) {
  const [mode, value, file] = argv;
  try {
    if (mode === '--read' && value && !file) {
      process.stdout.write(`${readPinnedImage(readFileSync(value, 'utf8'))}\n`);
      return 0;
    }
    if (mode === '--check' && value && file) {
      const pinned = readPinnedVersion(readFileSync(file, 'utf8'));
      if (pinned !== value) {
        process.stderr.write(`${file} pins version "${pinned}", expected "${value}".\n`);
        return 1;
      }
      return 0;
    }
    if (mode === '--pin' && value && file) {
      writeFileSync(file, pinComposeImage(readFileSync(file, 'utf8'), value));
      return 0;
    }
  } catch (error) {
    process.stderr.write(`${error.message}\n`);
    return 1;
  }
  process.stderr.write(
    'Usage: pin-compose.mjs --read FILE | --check VERSION FILE | --pin IMAGE:VERSION FILE\n',
  );
  return 2;
}

// Early Node 24 releases need the fallback. Only argv can still contain directory symlinks.
if (
  import.meta.main ??
  (existsSync(process.argv[1]) && realpathSync(process.argv[1]) === import.meta.filename)
) {
  process.exitCode = main(process.argv.slice(2));
}
