import { PageTitle } from '../../app/shell/PageTitle';
import { CircleCheck } from 'lucide-react';
import { useAccess, useDocumentTitle } from '../../app/useSession';
import { ButtonLink, EmptyState } from '../../components';
import { AcknowledgmentFlow } from '../documents/AcknowledgmentFlow';

/** Read-only restriction: the documents to acknowledge, inside the app the member can still browse. */
export function PendingAcknowledgmentsPage() {
  useDocumentTitle('Documents to acknowledge');
  const access = useAccess();
  return (
    <div className="page page-narrow">
      <PageTitle>Documents to acknowledge</PageTitle>
      <div className="page-heading">
        <p>Read each updated document and acknowledge it. Your changes are paused until then.</p>
      </div>
      <AcknowledgmentFlow
        pending={access.pendingAcknowledgments}
        done={
          <EmptyState
            icon={<CircleCheck />}
            title="You are all set"
            compact
            actions={
              <ButtonLink to="/" variant="secondary">
                Go to Home
              </ButtonLink>
            }
          >
            <p>You acknowledged every updated document. You can make changes again.</p>
          </EmptyState>
        }
      />
    </div>
  );
}
