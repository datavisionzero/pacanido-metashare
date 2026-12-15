import { useAccess, useDocumentTitle } from '../../app/useSession';
import { AcknowledgmentFlow } from '../documents/AcknowledgmentFlow';
import { LimitedLayout } from './LimitedLayout';

/**
 * Full restriction: until the member acknowledges the listed documents, they can only read and acknowledge them, or
 * sign out. The rest of the app opens as soon as no full restriction remains.
 */
export function AcknowledgmentStepPage() {
  useDocumentTitle('Updated community documents');
  const access = useAccess();
  const pending = access.pendingAcknowledgments;
  return (
    <LimitedLayout>
      <div className="limited-intro">
        <h1>Updated community documents</h1>
        <p className="text-secondary">
          {pending.length === 1
            ? 'The community updated a document. Read it and acknowledge it to continue.'
            : 'The community updated some documents. Read and acknowledge each one to continue.'}
        </p>
      </div>
      <AcknowledgmentFlow pending={pending} />
    </LimitedLayout>
  );
}
