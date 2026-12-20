#!/usr/bin/env node
// Release tag selection (Vision, "Releases and updates"; decision record 0029).
//
// A release starts with a Git tag `vX.Y.Z` (stable) or `vX.Y.Z-rc.N` (numbered release candidate). The image always
// gets its exact version tag (the Git tag without the leading `v`). The moving tag of its group (`latest` for stable
// releases, `rc` for release candidates) is added only when the version is the newest of its group among all release
// tags in the repository, so publishing an older version later never moves a moving tag backward.
//
// Usage (the release workflow calls it this way):
//   node scripts/ci/release-tags.mjs --tag v0.1.0-rc.2 [--image ghcr.io/owner/name] [--existing FILE]
// --existing reads one tag per line from FILE ("-" for standard input); without it, the script runs `git tag --list`.
// Prints key=value lines for $GITHUB_OUTPUT: version, group, prerelease, moving, tags, and refs (with --image).
// Exits 2 for a tag that is not a release tag.

import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, realpathSync } from 'node:fs';

// No leading zeros (SemVer), and release candidates count from 1.
const NUMBER = '(0|[1-9][0-9]*)';
const RELEASE_TAG = new RegExp(`^v${NUMBER}\\.${NUMBER}\\.${NUMBER}(?:-rc\\.([1-9][0-9]*))?$`);

export const MOVING_TAGS = Object.freeze({ stable: 'latest', rc: 'rc' });

/**
 * Parses a Git release tag. Returns null for anything that is not `vX.Y.Z` or `vX.Y.Z-rc.N`.
 * @param {string} tag
 */
export function parseReleaseTag(tag) {
  if (typeof tag !== 'string') return null;
  const match = RELEASE_TAG.exec(tag);
  if (!match) return null;
  const [, major, minor, patch, rc] = match;
  return {
    tag,
    version: tag.slice(1),
    group: rc === undefined ? 'stable' : 'rc',
    parts: [BigInt(major), BigInt(minor), BigInt(patch), rc === undefined ? null : BigInt(rc)],
  };
}

/** Compares two parsed versions of the same group by their full semantic version. */
export function compareVersions(a, b) {
  for (let i = 0; i < 4; i++) {
    const x = a.parts[i];
    const y = b.parts[i];
    if (x === y) continue;
    // Only reachable across groups: a release candidate precedes the stable release of the same version.
    if (x === null) return 1;
    if (y === null) return -1;
    return x < y ? -1 : 1;
  }
  return 0;
}

/**
 * Decides which image tags a release pushes.
 * @param {string} tag the Git tag being published, for example `v0.1.0-rc.2`
 * @param {Iterable<string>} existingTags all Git tags of the repository; other tag formats are ignored
 * @returns {{version: string, group: 'stable'|'rc', prerelease: boolean, moving: string|null, tags: string[]}}
 */
export function selectImageTags(tag, existingTags) {
  const release = parseReleaseTag(tag);
  if (!release) {
    throw new Error(
      `"${String(tag).slice(0, 80)}" is not a release tag. Use vX.Y.Z or vX.Y.Z-rc.N without leading zeros.`,
    );
  }
  let newest = true;
  for (const other of existingTags) {
    const parsed = parseReleaseTag(String(other).trim());
    if (parsed && parsed.group === release.group && compareVersions(parsed, release) > 0) {
      newest = false;
      break;
    }
  }
  const moving = newest ? MOVING_TAGS[release.group] : null;
  return {
    version: release.version,
    group: release.group,
    prerelease: release.group === 'rc',
    moving,
    tags: moving ? [release.version, moving] : [release.version],
  };
}

function parseArguments(argv) {
  const options = {};
  for (let i = 0; i < argv.length; i++) {
    const name = argv[i];
    if (!['--tag', '--image', '--existing'].includes(name) || i + 1 >= argv.length) {
      throw new Error(`Unknown or incomplete option: ${name}`);
    }
    options[name.slice(2)] = argv[++i];
  }
  if (!options.tag) throw new Error('--tag is required.');
  return options;
}

function main(argv) {
  let options;
  try {
    options = parseArguments(argv);
  } catch (error) {
    process.stderr.write(`${error.message}\n`);
    return 2;
  }
  let existing;
  if (options.existing) {
    existing = readFileSync(options.existing === '-' ? 0 : options.existing, 'utf8').split('\n');
  } else {
    existing = execFileSync('git', ['tag', '--list', 'v*'], { encoding: 'utf8' }).split('\n');
  }
  let plan;
  try {
    plan = selectImageTags(options.tag, existing);
  } catch (error) {
    process.stderr.write(`${error.message}\n`);
    return 2;
  }
  const lines = [
    `version=${plan.version}`,
    `group=${plan.group}`,
    `prerelease=${plan.prerelease}`,
    `moving=${plan.moving ?? ''}`,
    `tags=${plan.tags.join(' ')}`,
  ];
  if (options.image) {
    if (!/^[a-z0-9.-]+(?::[0-9]+)?(?:\/[a-z0-9._-]+)+$/.test(options.image)) {
      process.stderr.write('--image must be a lowercase image name without a tag.\n');
      return 2;
    }
    lines.push(`refs=${plan.tags.map((t) => `${options.image}:${t}`).join(' ')}`);
  }
  process.stdout.write(`${lines.join('\n')}\n`);
  return 0;
}

// Early Node 24 releases need the fallback. Only argv can still contain directory symlinks.
if (
  import.meta.main ??
  (existsSync(process.argv[1]) && realpathSync(process.argv[1]) === import.meta.filename)
) {
  process.exitCode = main(process.argv.slice(2));
}
