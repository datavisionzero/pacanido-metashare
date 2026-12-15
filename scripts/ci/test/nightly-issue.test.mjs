// M6-07: the nightly failure issue lifecycle, simulated without contacting GitHub.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, test } from 'node:test';

import { ISSUE_TITLE, classifyRun, decide, planNightlyIssue } from '../nightly-issue.mjs';

const script = fileURLToPath(new URL('../nightly-issue.mjs', import.meta.url));
const SUITES = ['integration', 'e2e', 'ops', 'conformance', 'client', 'reference-provider'];
const RUN = 'https://github.com/owner/metashare/actions/runs';

function job(suite, conclusion, failedStep = `Run the ${suite} suite`) {
  return {
    name: `Extended suite ${suite}`,
    conclusion,
    html_url: `https://github.com/owner/metashare/actions/runs/100/job/${SUITES.indexOf(suite) + 1}`,
    steps: [
      { name: 'Check out', conclusion: 'success' },
      { name: failedStep, conclusion: conclusion === 'success' ? 'success' : conclusion },
    ],
  };
}

/** A nightly run: every suite succeeds unless listed in `failed` or `cancelled`. */
function run(id, { event = 'schedule', failed = [], cancelled = [], commit } = {}) {
  const jobs = SUITES.map((s) =>
    job(s, failed.includes(s) ? 'failure' : cancelled.includes(s) ? 'cancelled' : 'success'),
  );
  const aggregate = failed.length > 0 ? 'failure' : cancelled.length > 0 ? 'cancelled' : 'success';
  return {
    event,
    aggregate,
    jobs,
    commit: commit ?? `${String(id).padStart(2, '0')}`.repeat(20),
    runUrl: `${RUN}/${id}`,
  };
}

/** An in-memory issue tracker that applies the returned actions the way the workflow does with the GitHub CLI. */
class FakeTracker {
  issues = [];
  calls = [];
  apply(plan) {
    switch (plan.action) {
      case 'open': {
        const number = this.issues.length + 1;
        this.issues.push({
          number,
          title: plan.title,
          state: 'open',
          body: plan.body,
          comments: [],
        });
        this.calls.push(`open #${number}`);
        break;
      }
      case 'comment':
        for (const n of plan.issues) {
          this.issue(n).comments.push(plan.body);
          this.calls.push(`comment #${n}`);
        }
        break;
      case 'close':
        for (const n of plan.issues) {
          this.issue(n).comments.push(plan.body);
          this.issue(n).state = 'closed';
          this.calls.push(`close #${n}`);
        }
        break;
      case 'none':
        this.calls.push('none');
        break;
      default:
        assert.fail(`unexpected action ${plan.action}`);
    }
  }
  issue(n) {
    return this.issues.find((i) => i.number === n);
  }
  open() {
    return this.issues.filter((i) => i.state === 'open').map((i) => i.number);
  }
  step(input) {
    const plan = planNightlyIssue({ ...input, openIssues: this.open() });
    this.apply(plan);
    assert.ok(this.open().length <= 1, 'at most one open nightly issue');
    return plan;
  }
}

describe('M6-07 nightly failure issue lifecycle', () => {
  test('first and repeated failures, cancellation, full success, and a later failure', () => {
    const tracker = new FakeTracker();

    // 1. The first failed scheduled run opens one issue.
    let plan = tracker.step(run(1, { failed: ['e2e'] }));
    assert.equal(plan.action, 'open');
    assert.equal(plan.title, ISSUE_TITLE);
    assert.deepEqual(tracker.open(), [1]);
    assert.match(tracker.issue(1).body, /e2e/);

    // 2. A repeated failure, even of different suites, adds one comment to the same issue.
    plan = tracker.step(run(2, { failed: ['ops', 'integration'] }));
    assert.deepEqual([plan.action, plan.issues], ['comment', [1]]);
    assert.equal(tracker.issue(1).comments.length, 1);

    // 3. A third failure adds exactly one more comment.
    tracker.step(run(3, { failed: ['ops'] }));
    assert.equal(tracker.issue(1).comments.length, 2);

    // 4. A canceled run leaves the issue open and adds nothing.
    plan = tracker.step(run(4, { cancelled: ['e2e', 'ops'] }));
    assert.equal(plan.action, 'none');
    assert.equal(plan.outcome, 'incomplete');
    assert.deepEqual(tracker.open(), [1]);
    assert.equal(tracker.issue(1).comments.length, 2);

    // 5. A fully successful manual run changes nothing.
    plan = tracker.step(run(5, { event: 'workflow_dispatch' }));
    assert.equal(plan.action, 'none');
    assert.deepEqual(tracker.open(), [1]);

    // 6. The next fully successful scheduled run comments and closes the issue.
    plan = tracker.step(run(6));
    assert.deepEqual([plan.action, plan.issues], ['close', [1]]);
    assert.equal(tracker.issue(1).state, 'closed');
    assert.match(tracker.issue(1).comments.at(-1), new RegExp(`${RUN}/6`));
    assert.match(tracker.issue(1).comments.at(-1), new RegExp(`\`${'06'.repeat(20)}\``));

    // 7. Another successful run does nothing.
    assert.equal(tracker.step(run(7)).action, 'none');

    // 8. A later failure opens a new issue.
    plan = tracker.step(run(8, { failed: ['client'] }));
    assert.equal(plan.action, 'open');
    assert.deepEqual(tracker.open(), [2]);

    assert.deepEqual(tracker.calls, [
      'open #1',
      'comment #1',
      'comment #1',
      'none',
      'none',
      'close #1',
      'none',
      'open #2',
    ]);
  });

  test('a manually started run never opens, comments on, or closes the issue', () => {
    for (const [outcome, openIssues] of [
      ['failure', []],
      ['failure', [7]],
      ['success', [7]],
      ['incomplete', [7]],
    ]) {
      assert.deepEqual(decide({ event: 'workflow_dispatch', outcome, openIssues }).action, 'none');
    }
    for (const event of ['push', 'pull_request', '', undefined]) {
      assert.equal(decide({ event, outcome: 'failure', openIssues: [] }).action, 'none');
    }
    const tracker = new FakeTracker();
    tracker.step(run(1, { event: 'workflow_dispatch', failed: ['e2e'] }));
    assert.deepEqual(tracker.issues, []);
  });

  test('a re-run of a scheduled run is started by hand and changes no issue', () => {
    const tracker = new FakeTracker();
    tracker.step(run(1, { failed: ['e2e'] }));
    assert.deepEqual(tracker.open(), [1]);
    // "Re-run failed jobs" keeps the schedule event but starts attempt 2: neither its failure nor its success counts.
    assert.equal(tracker.step({ ...run(1, { failed: ['e2e'] }), attempt: 2 }).action, 'none');
    assert.equal(tracker.step({ ...run(1), attempt: '2' }).action, 'none');
    assert.deepEqual(tracker.open(), [1]);
    assert.equal(tracker.issue(1).comments.length, 0);
    // The next scheduled run (attempt 1) closes it as usual.
    assert.equal(tracker.step({ ...run(2), attempt: 1 }).action, 'close');
  });

  test('a canceled or incomplete run never closes the issue, also when the other suites passed', () => {
    const cases = [
      {
        aggregate: 'cancelled',
        jobs: SUITES.map((s) => job(s, s === 'ops' ? 'cancelled' : 'success')),
      },
      { aggregate: 'cancelled', jobs: SUITES.map((s) => job(s, 'success')) },
      { aggregate: 'skipped', jobs: [] },
      { aggregate: 'success', jobs: [] },
      { aggregate: 'success', jobs: SUITES.map((s) => job(s, s === 'e2e' ? null : 'success')) },
    ];
    for (const input of cases) {
      assert.equal(classifyRun(input).outcome, 'incomplete', JSON.stringify(input.aggregate));
      assert.equal(
        planNightlyIssue({ event: 'schedule', ...input, openIssues: [3] }).action,
        'none',
      );
    }
  });

  test('a failed or timed-out suite counts as a failure, also in a run that was canceled later', () => {
    assert.equal(
      classifyRun({
        aggregate: 'cancelled',
        jobs: [job('e2e', 'failure'), job('ops', 'cancelled')],
      }).outcome,
      'failure',
    );
    assert.equal(
      classifyRun({ aggregate: 'failure', jobs: [job('ops', 'timed_out')] }).outcome,
      'failure',
    );
    // A failed run whose jobs could not be listed is still reported.
    const plan = planNightlyIssue({
      event: 'schedule',
      aggregate: 'failure',
      jobs: [],
      openIssues: [],
      commit: 'a'.repeat(40),
      runUrl: `${RUN}/9`,
    });
    assert.equal(plan.action, 'open');
    assert.match(plan.body, /failed before the suites reported a result/);
  });

  test('with several open tracking issues a failure comments on the oldest and a success closes all', () => {
    assert.deepEqual(decide({ event: 'schedule', outcome: 'failure', openIssues: [12, 5, 5] }), {
      action: 'comment',
      issues: [5],
      reason: 'Repeated failure: comment on the open tracking issue.',
    });
    assert.deepEqual(
      decide({ event: 'schedule', outcome: 'success', openIssues: [12, 5] }).issues,
      [5, 12],
    );
  });

  test('the report names the commit, the run, each failed suite with its job and failed step, and a summary', () => {
    const plan = planNightlyIssue({ ...run(42, { failed: ['ops', 'e2e'] }), openIssues: [] });
    const body = plan.body;
    assert.match(body, new RegExp(`commit \`${'42'.repeat(20)}\``));
    assert.match(body, new RegExp(`Run: ${RUN}/42`));
    assert.match(
      body,
      /\| e2e \| failure \| Run the e2e suite \| \[log\]\(https:\/\/github\.com\/owner\/metashare\/actions\/runs\/100\/job\/2\) \|/,
    );
    assert.match(body, /\| ops \| failure \| Run the ops suite \|/);
    assert.match(body, /Summary: 2 of 6 suites failed \(e2e, ops\)/);
    assert.doesNotMatch(body, /\| integration \|/);
  });

  test('reports omit secrets, environment dumps, and lookup hashes even when the inputs carry them', () => {
    const secret = 'ghp_ExampleTokenValue0123456789abcdefABCD';
    const hash = '8e245d9679d31e12';
    const jobs = SUITES.map((s) => job(s, s === 'reference-provider' ? 'failure' : 'success'));
    const poisoned = jobs.find((j) => j.name.endsWith('reference-provider'));
    poisoned.steps[1].name = `Lookup ${hash} failed with ${secret}\nMETASHARE_TEST_S3_SECRET_KEY=${secret}`;
    poisoned.env = { METASHARE_TEST_S3_SECRET_KEY: secret, GITHUB_TOKEN: secret };
    poisoned.log = `Authorization: Bearer ${secret} hash=${hash}`;
    poisoned.html_url = `https://github.com/owner/metashare/actions/runs/100/job/6?token=${secret}`;
    const failure = planNightlyIssue({
      event: 'schedule',
      aggregate: 'failure',
      jobs,
      openIssues: [],
      commit: `${secret}`,
      runUrl: `https://user:${secret}@github.com/owner/metashare/actions/runs/1`,
    });
    const success = planNightlyIssue({
      ...run(2),
      runUrl: `${RUN}/2?x=${secret}`,
      openIssues: [1],
    });
    for (const body of [failure.body, success.body]) {
      assert.ok(body.length > 0);
      assert.ok(!body.includes(secret), 'no token');
      assert.ok(!body.includes(hash), 'no lookup hash');
      assert.ok(
        !/[0-9a-f]{16}/i.test(body.replace(/`[0-9a-f]{40}`/g, '')),
        'no other long hexadecimal values',
      );
      assert.ok(!body.includes('METASHARE_TEST_S3'), 'no environment names');
      assert.ok(!body.includes('Authorization'), 'no log lines');
    }
    assert.match(failure.body, /commit `unknown`/);
    assert.match(failure.body, /Run: unavailable/);
    assert.match(
      failure.body,
      /\| reference-provider \| failure \| Lookup \[redacted\] failed with \[redacted\] \[redacted\] \[redacted\] \| — \|/,
    );
    for (const body of [failure.body, success.body]) {
      assert.ok(!body.includes('ghp_') && !body.includes('ExampleToken'), 'no part of the token');
    }
  });

  test('the command reads the API listing and writes the action for the workflow', () => {
    const dir = mkdtempSync(join(tmpdir(), 'nightly-issue-'));
    try {
      const jobsFile = join(dir, 'jobs.ndjson');
      // `gh api --paginate --jq '.jobs[]'` prints one job per line; the reporting job itself is ignored.
      const jobs = [
        ...SUITES.map((s) => job(s, s === 'ops' ? 'failure' : 'success')),
        { name: 'Nightly failure issue', conclusion: null },
      ];
      writeFileSync(jobsFile, jobs.map((j) => JSON.stringify(j)).join('\n'));
      const issuesFile = join(dir, 'issues.json');
      const body = join(dir, 'body.md');
      const invoke = (issues, event = 'schedule', aggregate = 'failure', attempt = '1') => {
        writeFileSync(issuesFile, JSON.stringify(issues));
        return execFileSync(
          process.execPath,
          [
            script,
            '--event',
            event,
            '--attempt',
            attempt,
            '--aggregate',
            aggregate,
            '--jobs',
            jobsFile,
            '--issues',
            issuesFile,
            '--commit',
            'b'.repeat(40),
            '--run-url',
            `${RUN}/77`,
            '--body-file',
            body,
          ],
          { encoding: 'utf8' },
        );
      };
      assert.match(
        invoke([]),
        /^action=open\nissues=\ntitle=Nightly extended tests are failing\noutcome=failure\n/,
      );
      assert.match(readFileSync(body, 'utf8'), /\| ops \| failure \|/);
      assert.match(invoke([{ number: 4 }]), /^action=comment\nissues=4\n/);
      assert.match(invoke([{ number: 4 }], 'workflow_dispatch'), /^action=none\n/);
      assert.match(invoke([{ number: 4 }], 'schedule', 'success', '2'), /^action=none\n/);
      assert.equal(readFileSync(body, 'utf8'), '');
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});
