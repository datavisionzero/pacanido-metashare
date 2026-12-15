import { CalendarClock } from 'lucide-react';
import { useAccess, useDocumentTitle } from '../../app/useSession';
import { useCancelDeletion, useDeletionPreview } from '../../api';
import { Button, Notice, useToast } from '../../components';
import { formatDateTime } from '../../lib/format';
import { securityErrorMessage } from '../account/security/securityMessages';
import { LimitedLayout } from './LimitedLayout';

/**
 * A pending deletion: the member asked to delete the account and the grace period is running. They can only cancel
 * the deletion or sign out.
 */
export function DeletionPendingPage() {
  useDocumentTitle('Account scheduled for deletion');
  const access = useAccess();
  // Older servers may not send the time in the bootstrap; the deletion status has it too.
  const preview = useDeletionPreview(!access.deletionFinalAt);
  const finalAt = access.deletionFinalAt ?? preview.data?.finalAt ?? null;
  const cancel = useCancelDeletion();
  const toast = useToast();

  return (
    <LimitedLayout>
      <div className="limited-intro">
        <h1>Your account is scheduled for deletion</h1>
        <p className="text-secondary">
          You asked to delete this account, so it stays inactive until the deletion becomes final or
          you cancel it.
        </p>
      </div>
      <section className="limited-card" aria-labelledby="deletion-pending-heading">
        <div className="row">
          <CalendarClock aria-hidden="true" className="text-secondary" />
          <h2 id="deletion-pending-heading">
            {finalAt ? `Final on ${formatDateTime(finalAt)}` : 'Deletion pending'}
          </h2>
        </div>
        <p>
          Cancel to keep your account. Your access returns unless an Administrator suspended the
          account. API keys revoked by the deletion stay revoked and closed submissions stay closed.
        </p>
        {cancel.isError && <Notice tone="danger">{securityErrorMessage(cancel.error)}</Notice>}
        <div>
          <Button
            variant="primary"
            loading={cancel.isPending}
            onClick={() =>
              cancel.mutate(undefined, {
                onSuccess: () =>
                  toast.show({ message: 'The deletion was cancelled.', tone: 'success' }),
              })
            }
          >
            Cancel deletion
          </Button>
        </div>
      </section>
    </LimitedLayout>
  );
}
