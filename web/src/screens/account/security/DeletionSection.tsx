import { useState } from 'react';
import { useNavigate } from 'react-router';
import { Trash2 } from 'lucide-react';
import {
  useDeletionPreview,
  useEndLocalSession,
  useRequestDeletion,
  type DeletionPreview,
} from '../../../api';
import {
  Button,
  ButtonLink,
  Checkbox,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../../components';
import { formatCount, formatDateTime } from '../../../lib/format';
import { deletionTiming } from './securityMessages';
import { signInNoticeState } from '../../signin/signInNotice';
import { ReauthDialog } from './ReauthDialog';

/** Account → Delete account: what is removed, what remains, and the confirmation with the password. */
export function DeletionSection() {
  const preview = useDeletionPreview();

  return (
    <section className="section" aria-labelledby="account-deletion-heading">
      <h2 id="account-deletion-heading">Delete account</h2>
      {preview.isPending ? (
        <LoadingState label="Loading what deletion removes" rows={2} />
      ) : preview.isError ? (
        <ServiceFailureState
          compact
          error={preview.error}
          onRetry={() => void preview.refetch()}
          retrying={preview.isFetching}
        />
      ) : (
        <DeletionDetails preview={preview.data} />
      )}
    </section>
  );
}

function DeletionDetails({ preview }: { preview: DeletionPreview }) {
  const request = useRequestDeletion();
  const endLocalSession = useEndLocalSession();
  const navigate = useNavigate();
  const [confirming, setConfirming] = useState(false);
  const [understood, setUnderstood] = useState(false);
  const blocked = preview.blocked === 'last_administrator';

  return (
    <>
      <p className="text-secondary">{deletionTiming(preview)}</p>
      <div className="deletion-columns">
        <div>
          <h3>Removed</h3>
          <ul className="security-list">
            {preview.removed.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
        </div>
        <div>
          <h3>Remains</h3>
          <ul className="security-list">
            {preview.remains.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
          {preview.publishedRevisions > 0 && (
            <p className="text-meta">
              You authored {formatCount(preview.publishedRevisions, 'catalog revision')}. They stay
              in the catalog under Deleted User.
            </p>
          )}
        </div>
      </div>
      {blocked ? (
        <Notice
          tone="warning"
          title="Appoint another Administrator first"
          actions={
            <ButtonLink to="/admin/members" size="small">
              Open Members
            </ButtonLink>
          }
        >
          You are the only active Administrator. The share must keep one, so make another member an
          Administrator before you delete your account.
        </Notice>
      ) : (
        <div>
          <Button
            variant="danger"
            icon={<Trash2 />}
            onClick={() => {
              setUnderstood(false);
              setConfirming(true);
            }}
          >
            Delete account
          </Button>
        </div>
      )}
      <ReauthDialog
        open={confirming}
        title="Delete your account?"
        confirmLabel={preview.immediate ? 'Delete account now' : 'Delete account'}
        tone="danger"
        confirmDisabled={!understood}
        onCancel={() => setConfirming(false)}
        extra={
          <Checkbox
            label={
              preview.immediate
                ? 'I understand that my account is deleted at once and for good.'
                : 'I understand that my account is deleted for good when the grace period ends.'
            }
            checked={understood}
            onChange={(event) => setUnderstood(event.target.checked)}
          />
        }
        onConfirm={async (password) => {
          const result = await request.mutateAsync(password);
          const notice =
            result.status === 'deleted'
              ? {
                  tone: 'info' as const,
                  title: 'Your account was deleted',
                  text: 'Thank you for contributing to this community.',
                }
              : {
                  tone: 'info' as const,
                  title: 'Your account is scheduled for deletion',
                  text: `It becomes final on ${formatDateTime(result.finalAt)}. Until then, sign in to cancel the deletion.`,
                };
          // Navigate first: ending the local session unmounts this page.
          void navigate('/', { replace: true, state: signInNoticeState(notice) });
          endLocalSession();
        }}
      >
        <p>{deletionTiming(preview)}</p>
        <p>
          You are signed out everywhere, your API keys stop working, and your open submissions
          close.
        </p>
      </ReauthDialog>
    </>
  );
}
