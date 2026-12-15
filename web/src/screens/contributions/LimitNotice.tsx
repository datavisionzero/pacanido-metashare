import { Link } from 'react-router';
import type { ApiError, LimitKind, LimitUsage } from '../../api';
import { Notice } from '../../components';
import { formatFileSize } from '../../lib/format';

export const LIMIT_LABELS: Record<LimitKind, string> = {
  open_submissions: 'Open submissions',
  drafts: 'Private drafts',
  records_per_submission: 'Records in one submission',
  unpublished_images: 'Images in unpublished work',
};

const REMEDY: Record<LimitKind, string> = {
  open_submissions: 'Withdraw a pending submission or wait for a decision.',
  drafts: 'Submit or discard a draft.',
  records_per_submission: 'Split the proposal into several submissions.',
  unpublished_images: 'Discard a draft, withdraw a submission, or remove images.',
};

function amount(limit: LimitKind, value: number): string {
  return limit === 'unpublished_images' ? formatFileSize(value) : value.toLocaleString('en-US');
}

/** "3 of 20", or sizes for the image budget. */
export function usageText(usage: LimitUsage): string {
  return `${amount(usage.limit, usage.usage)} of ${amount(usage.limit, usage.maximum)}`;
}

function isLimitKind(value: unknown): value is LimitKind {
  return typeof value === 'string' && value in LIMIT_LABELS;
}

/** The limit, maximum, and usage of a `limit_reached` refusal, or null for any other error. */
export function limitOf(error: ApiError): LimitUsage | null {
  if (error.code !== 'limit_reached') return null;
  const { limit, maximum, usage } = error.details;
  if (!isLimitKind(limit) || typeof maximum !== 'number' || typeof usage !== 'number') return null;
  return { limit, maximum, usage };
}

/**
 * A refusal because a limit on unpublished work is reached: which limit, the current usage, and
 * how to free capacity. The member's existing work stays intact.
 */
export function LimitNotice({ error }: { error: ApiError }) {
  const usage = limitOf(error);
  return (
    <Notice
      tone="warning"
      title={usage ? `Limit reached: ${LIMIT_LABELS[usage.limit]}` : 'A limit was reached'}
      actions={<Link to="/contributions">Go to My contributions</Link>}
    >
      {usage && (
        <p>
          <strong>
            {LIMIT_LABELS[usage.limit]}: {usageText(usage)}
          </strong>
        </p>
      )}
      <p>{error.message}</p>
      {usage && <p>{REMEDY[usage.limit]} Nothing you already saved is lost.</p>}
    </Notice>
  );
}
