import { useApiUsage, type ApiUsage } from '../../api';
import { LoadingState, Notice, ServiceFailureState } from '../../components';
import { formatDateTime } from '../../lib/format';
import { usageState } from './usageState';

const number = (value: number) => value.toLocaleString('en');

/** Today's usage, limit, remaining requests, and reset time of the member's personal API allowance. */
export function ApiUsagePanel() {
  const usage = useApiUsage();

  return (
    <section className="section" aria-labelledby="usage-heading">
      <h2 id="usage-heading">Today’s usage</h2>
      {usage.isPending ? (
        <LoadingState label="Loading today’s usage" rows={1} />
      ) : usage.isError ? (
        <ServiceFailureState
          compact
          error={usage.error}
          onRetry={() => void usage.refetch()}
          retrying={usage.isFetching}
        />
      ) : (
        <UsageDetails usage={usage.data} />
      )}
    </section>
  );
}

function UsageDetails({ usage }: { usage: ApiUsage }) {
  const state = usageState(usage);
  const reset = formatDateTime(usage.resetsAt);

  if (state === 'disabled') {
    return (
      <Notice tone="warning" title="API access is off for your role">
        An Administrator has set your role’s daily limit to 0. Requests with your keys are refused
        until the limit is raised. This web app works as usual.
      </Notice>
    );
  }

  const share = Math.min(100, Math.round((usage.used / usage.limit) * 100));
  return (
    <div className="stack api-usage" data-state={state}>
      <dl className="api-usage-figures">
        <div>
          <dt>Used today</dt>
          <dd>{number(usage.used)}</dd>
        </div>
        <div>
          <dt>Daily limit</dt>
          <dd>{number(usage.limit)}</dd>
        </div>
        <div>
          <dt>Remaining</dt>
          <dd>{number(usage.remaining)}</dd>
        </div>
        <div>
          <dt>Resets</dt>
          <dd className="api-usage-reset">{reset}</dd>
        </div>
      </dl>
      <div
        className="api-usage-meter"
        role="meter"
        aria-label="Share of today’s requests used"
        aria-valuemin={0}
        aria-valuemax={usage.limit}
        aria-valuenow={Math.min(usage.used, usage.limit)}
        aria-valuetext={`${number(usage.used)} of ${number(usage.limit)} requests`}
      >
        <span style={{ width: `${share}%` }} />
      </div>
      {state === 'exhausted' && (
        <Notice tone="danger" title="Today’s requests are used up">
          Applications get HTTP 429 until the reset at {reset} (midnight UTC). This web app works as
          usual.
        </Notice>
      )}
      {state === 'nearly_exhausted' && (
        <Notice tone="warning" title="Nearly used up">
          {number(usage.remaining)} requests are left until {reset} (midnight UTC).
        </Notice>
      )}
      <p className="text-meta">
        Each request from any of your keys counts once, on both APIs and whatever its result. A
        batch of up to 100 files counts once. This web app does not count.
      </p>
    </div>
  );
}
