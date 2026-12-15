#!/usr/bin/env node
// The nightly failure issue lifecycle (Vision, "Releases and updates"; decision record 0029).
//
// CI keeps at most one open issue for nightly failures. The first failed scheduled run opens it, each further failed
// scheduled run adds one comment, and the next fully successful scheduled run posts a closing comment and closes it.
// Canceled or incomplete runs leave it as it is, and a later failure opens a new issue. A manually started run never
// opens, comments on, or closes the issue, and neither does a re-run of a scheduled run (attempt 2 or later), because a
// person starts it.
//
// The decision is a pure function of the run and the open tracking issues. The nightly workflow collects the inputs
// with the GitHub CLI, calls this script, and performs the returned action with the workflow's token:
//
//   node scripts/ci/nightly-issue.mjs --event schedule --attempt 1 --aggregate failure --jobs jobs.json \
//     --issues issues.json --commit SHA --run-url URL --body-file report.md
//
// --jobs holds the run's jobs as the REST API lists them (a JSON array, an object with `jobs`, or one job per line);
// only the jobs named "Extended suite <name>" count. --issues holds the open tracking issues (`gh issue list --json
// number`). Prints key=value lines for $GITHUB_OUTPUT: action (open, comment, close, none), issues, title, reason.
//
// The report names the tested commit, the run, the failed suites with their job links and failed step names, and a
// one-line summary. It is built only from those validated fields, never from logs or the environment, so it contains
// no secrets, no environment dump, and no lookup hashes.

import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

export const TRACKING_LABEL = 'nightly-failure';
export const SUITE_JOB_PREFIX = 'Extended suite ';
export const ISSUE_TITLE = 'Nightly extended tests are failing';
const REPORT_MARKER = '<!-- metashare-nightly-report -->';
const FAILED = new Set(['failure', 'timed_out']);

/**
 * Classifies a nightly run.
 * @param {{aggregate: string, jobs: Array<{name?: string, conclusion?: string|null, html_url?: string,
 *   steps?: Array<{name?: string, conclusion?: string|null}>}>}} run
 *   aggregate is `needs.extended.result` (success, failure, cancelled, skipped)
 * @returns {{outcome: 'success'|'failure'|'incomplete', suites: Array<{suite: string, conclusion: string,
 *   url: string|null, failedStep: string|null}>}}
 */
export function classifyRun({ aggregate, jobs }) {
  const suites = (jobs ?? [])
    .filter((job) => typeof job?.name === 'string' && job.name.startsWith(SUITE_JOB_PREFIX))
    .map((job) => ({
      suite: suiteName(job.name.slice(SUITE_JOB_PREFIX.length)),
      conclusion: conclusion(job.conclusion),
      url: safeUrl(job.html_url),
      failedStep: stepName((job.steps ?? []).find((step) => FAILED.has(step?.conclusion))?.name),
    }))
    .sort((a, b) => a.suite.localeCompare(b.suite));

  if (aggregate === 'failure' || suites.some((s) => FAILED.has(s.conclusion))) {
    return { outcome: 'failure', suites };
  }
  if (
    aggregate === 'success' &&
    suites.length > 0 &&
    suites.every((s) => s.conclusion === 'success')
  ) {
    return { outcome: 'success', suites };
  }
  return { outcome: 'incomplete', suites };
}

/**
 * Decides what happens to the tracking issue.
 * @param {{event: string, attempt?: number|string, outcome: 'success'|'failure'|'incomplete',
 *   openIssues: number[]}} input  attempt is the run attempt; 1 when omitted
 * @returns {{action: 'open'|'comment'|'close'|'none', issues: number[], reason: string}}
 */
export function decide({ event, attempt = 1, outcome, openIssues }) {
  const open = [
    ...new Set((openIssues ?? []).filter((n) => Number.isSafeInteger(n) && n > 0)),
  ].sort((a, b) => a - b);
  if (event !== 'schedule') {
    const name = /^[a-z_]{1,40}$/.test(event ?? '') ? event : 'unknown';
    return { action: 'none', issues: [], reason: `A ${name} run never changes the nightly issue.` };
  }
  if (String(attempt) !== '1') {
    return {
      action: 'none',
      issues: [],
      reason: 'A re-run of a scheduled run is started by hand and never changes the nightly issue.',
    };
  }
  switch (outcome) {
    case 'failure':
      return open.length === 0
        ? {
            action: 'open',
            issues: [],
            reason: 'First failed scheduled run: open the tracking issue.',
          }
        : {
            action: 'comment',
            issues: [open[0]],
            reason: 'Repeated failure: comment on the open tracking issue.',
          };
    case 'success':
      return open.length === 0
        ? { action: 'none', issues: [], reason: 'Fully successful run and no open tracking issue.' }
        : {
            action: 'close',
            issues: open,
            reason: 'Fully successful scheduled run: comment and close.',
          };
    default:
      return {
        action: 'none',
        issues: [],
        reason: 'Canceled or incomplete run: the tracking issue stays as it is.',
      };
  }
}

/** Builds the issue body or comment for an action. */
export function buildReport({ action, commit, runUrl, suites }) {
  const sha = /^[0-9a-f]{40}$/.test(commit ?? '') ? commit : 'unknown';
  const run = safeUrl(runUrl) ?? 'unavailable';
  if (action === 'close') {
    return [
      REPORT_MARKER,
      `The scheduled nightly run passed every extended suite (${suites.length}) for commit \`${sha}\`.`,
      '',
      `Run: ${run}`,
      '',
      'Closing this issue. A later failure opens a new one.',
      '',
    ].join('\n');
  }
  const failed = suites.filter((s) => FAILED.has(s.conclusion));
  const lines = [
    REPORT_MARKER,
    `The scheduled nightly run failed for commit \`${sha}\`.`,
    '',
    `Run: ${run}`,
    '',
  ];
  if (failed.length === 0) {
    lines.push(
      'The run failed before the suites reported a result. The run page shows the failed job.',
      '',
    );
  } else {
    lines.push('| Suite | Result | Failed step | Job |', '|---|---|---|---|');
    for (const s of failed) {
      lines.push(
        `| ${s.suite} | ${s.conclusion} | ${s.failedStep ?? 'unknown'} | ${s.url ? `[log](${s.url})` : '—'} |`,
      );
    }
    lines.push(
      '',
      `Summary: ${failed.length} of ${suites.length} suites failed (${failed.map((s) => s.suite).join(', ')}). ` +
        'The job logs and the uploaded test results of the run have the details.',
      '',
    );
  }
  if (action === 'open') {
    lines.push(
      'This issue stays open until a fully successful scheduled nightly run closes it. Each further failed run adds ' +
        'one comment. Manual runs never change it. Nightly failures do not block merges or releases.',
      '',
    );
  }
  return lines.join('\n');
}

/** The whole decision: classification, action, and report. */
export function planNightlyIssue({ event, attempt, aggregate, jobs, openIssues, commit, runUrl }) {
  const { outcome, suites } = classifyRun({ aggregate, jobs });
  const decision = decide({ event, attempt, outcome, openIssues });
  const body =
    decision.action === 'none'
      ? ''
      : buildReport({ action: decision.action, commit, runUrl, suites });
  const title = decision.action === 'open' ? ISSUE_TITLE : '';
  return { ...decision, outcome, title, body };
}

function suiteName(value) {
  return /^[a-z0-9-]{1,40}$/.test(value) ? value : 'unknown';
}

function conclusion(value) {
  return /^[a-z_]{1,20}$/.test(value ?? '') ? value : 'unknown';
}

function stepName(value) {
  if (typeof value !== 'string') return null;
  // Step names come from the workflow file. Keep them short and plain, and never pass on a long hexadecimal run (a
  // lookup hash or a key) or a long unbroken word (a token or a variable assignment), even if a step name had one.
  const plain = value
    .replace(/[^A-Za-z0-9 ()._,'/-]/g, ' ')
    .replace(/[0-9a-fA-F]{16,}/g, '[redacted]')
    .replace(/[A-Za-z0-9_./-]{20,}/g, '[redacted]')
    .replace(/(\[redacted\])+/g, '[redacted]')
    .replace(/\s+/g, ' ')
    .trim()
    .slice(0, 100);
  return plain.length > 0 ? plain : null;
}

function safeUrl(value) {
  if (typeof value !== 'string' || value.length > 300) return null;
  return /^https:\/\/[A-Za-z0-9.-]+(?::[0-9]+)?\/[A-Za-z0-9._~/-]*$/.test(value) ? value : null;
}

function readJobs(file) {
  const text = readFileSync(file, 'utf8').trim();
  if (text.length === 0) return [];
  if (text.startsWith('[')) return JSON.parse(text);
  if (text.startsWith('{') && !text.includes('\n')) {
    const value = JSON.parse(text);
    return Array.isArray(value.jobs) ? value.jobs : [value];
  }
  return text
    .split('\n')
    .filter((line) => line.trim().length > 0)
    .flatMap((line) => {
      const value = JSON.parse(line);
      return Array.isArray(value.jobs) ? value.jobs : [value];
    });
}

function main(argv) {
  const options = {};
  for (let i = 0; i < argv.length; i += 2) {
    const name = argv[i];
    const known = [
      '--event',
      '--attempt',
      '--aggregate',
      '--jobs',
      '--issues',
      '--commit',
      '--run-url',
      '--body-file',
    ];
    if (!known.includes(name) || i + 1 >= argv.length) {
      process.stderr.write(`Unknown or incomplete option: ${name}\n`);
      return 2;
    }
    options[name.slice(2)] = argv[i + 1];
  }
  for (const required of ['event', 'attempt', 'aggregate', 'jobs', 'issues', 'body-file']) {
    if (options[required] === undefined) {
      process.stderr.write(`--${required} is required.\n`);
      return 2;
    }
  }
  const issues = JSON.parse(readFileSync(options.issues, 'utf8') || '[]').map(
    (issue) => issue?.number,
  );
  const plan = planNightlyIssue({
    event: options.event,
    attempt: options.attempt,
    aggregate: options.aggregate,
    jobs: readJobs(options.jobs),
    openIssues: issues,
    commit: options.commit,
    runUrl: options['run-url'],
  });
  writeFileSync(options['body-file'], plan.body);
  process.stdout.write(
    [
      `action=${plan.action}`,
      `issues=${plan.issues.join(' ')}`,
      `title=${plan.title}`,
      `outcome=${plan.outcome}`,
      `reason=${plan.reason}`,
    ].join('\n') + '\n',
  );
  return 0;
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  process.exitCode = main(process.argv.slice(2));
}
