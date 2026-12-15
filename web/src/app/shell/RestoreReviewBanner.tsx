import { useState } from 'react';
import {
  isApiError,
  useReopenAfterRestore,
  useRestoreKeptApiKeys,
  useRestoreReview,
} from '../../api';
import { Button, ConfirmDialog, Notice, useToast } from '../../components';
import { formatDateTime } from '../../lib/format';
import { useSignedInMember } from '../useSession';

/** What happened to restored API keys, as far as the administration log tells. */
function keysSentence(kept: boolean | null | undefined): string {
  if (kept === true)
    return 'The operator kept the restored API keys for a server move; Administrators’ keys work now and members’ keys work again after reopening.';
  if (kept === false)
    return 'All restored API keys were revoked permanently; members create new keys.';
  return 'Restored API keys were revoked permanently unless the operator chose to keep them for a server move.';
}

/**
 * The persistent banner for Administrators while the share is in review after a restore: what the state means and
 * the Reopen share action. Other members cannot sign in during the review, so they never see the shell.
 */
export function RestoreReviewBanner() {
  const member = useSignedInMember();
  const isAdministrator = member.role === 'administrator';
  const review = useRestoreReview(isAdministrator);
  const underReview = review.data?.underReview === true;
  const kept = useRestoreKeptApiKeys(isAdministrator && underReview);
  const reopen = useReopenAfterRestore();
  const toast = useToast();
  const [confirming, setConfirming] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (!isAdministrator || !underReview) return null;
  const restored = review.data?.lastRestoredAt ?? review.data?.since;
  const backup = review.data?.backupCreatedAt;

  const confirm = () => {
    setError(null);
    reopen.mutate(undefined, {
      onSuccess: () => {
        setConfirming(false);
        toast.show({ message: 'The share is open again for all members.' });
      },
      onError: (failure) => {
        if (isApiError(failure) && failure.code === 'not_under_review') {
          // Another Administrator reopened it first.
          setConfirming(false);
          void review.refetch();
          return;
        }
        setError(isApiError(failure) ? failure.message : 'The share could not be reopened.');
      },
    });
  };

  return (
    <>
      <Notice
        tone="warning"
        className="restore-review-banner"
        title="The share is in review after a restore"
        actions={
          <Button variant="primary" size="small" onClick={() => setConfirming(true)}>
            Reopen share
          </Button>
        }
      >
        <p>
          {restored ? `Restored ${formatDateTime(restored)}` : 'Restored'}
          {backup ? ` from a backup taken ${formatDateTime(backup)}` : ''}. Only Administrators can
          sign in until the share is reopened. Every restored session has ended.{' '}
          {keysSentence(kept.data)} Automatic approval of members’ submissions is paused until the
          share is reopened.
        </p>
        <p>
          Check members and API keys that the backup brought back, for example accounts deleted or
          keys revoked since it was taken, then reopen the share.
        </p>
      </Notice>
      <ConfirmDialog
        open={confirming}
        title="Reopen the share for all members?"
        confirmLabel="Reopen share"
        tone="primary"
        pending={reopen.isPending}
        error={error}
        onConfirm={confirm}
        onCancel={() => {
          setConfirming(false);
          setError(null);
        }}
      >
        <p>
          Members can sign in again, their remaining API keys work, and submissions due for
          automatic approval are processed. This cannot be undone from the web app.
        </p>
      </ConfirmDialog>
    </>
  );
}
