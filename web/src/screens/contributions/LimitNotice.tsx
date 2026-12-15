import { Link } from 'react-router';
import type { ApiError } from '../../api';
import { Notice } from '../../components';
import { LIMIT_LABELS, limitOf, REMEDY, usageText } from './limits';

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
