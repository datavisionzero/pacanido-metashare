import { useState, type ReactNode } from 'react';
import { CircleCheck } from 'lucide-react';
import {
  isApiError,
  useAcknowledgeDocument,
  type CommunityDocument,
  type PendingAcknowledgment,
} from '../../api';
import { Badge, Button, EmptyState, Notice, useToast } from '../../components';
import { DocumentReader } from './DocumentReader';
import { PENDING_EFFECT } from './documentLabels';
import './Documents.css';

interface AcknowledgmentFlowProps {
  pending: readonly PendingAcknowledgment[];
  /** Shown once nothing is left to acknowledge. */
  done?: ReactNode;
}

/**
 * The documents a member still has to acknowledge, each with its text and an acknowledgment button. Access updates
 * after each acknowledgment from the reloaded bootstrap, without a new sign-in.
 */
export function AcknowledgmentFlow({ pending, done }: AcknowledgmentFlowProps) {
  if (pending.length === 0) {
    return (
      done ?? (
        <EmptyState icon={<CircleCheck />} title="Nothing to acknowledge" compact>
          <p>You have acknowledged every current community document.</p>
        </EmptyState>
      )
    );
  }
  return (
    <div className="ack-list">
      {pending.map((item) => (
        <PendingDocument key={item.kind} item={item} />
      ))}
    </div>
  );
}

function PendingDocument({ item }: { item: PendingAcknowledgment }) {
  const acknowledge = useAcknowledgeDocument();
  const toast = useToast();
  const [error, setError] = useState<string | null>(null);

  const submit = (document: CommunityDocument) => {
    setError(null);
    acknowledge.mutate(
      { kind: document.kind, revision: document.revision },
      {
        onSuccess: (result) => {
          toast.show({
            message:
              result.restriction === 'none'
                ? `Thank you. You acknowledged the ${document.title}, and your access is back.`
                : `Thank you. You acknowledged the ${document.title}.`,
          });
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.code === 'revision_outdated') {
            setError(
              'A newer revision was published while you were reading. Read it and try again.',
            );
            return;
          }
          setError(isApiError(failure) ? failure.message : 'The acknowledgment failed. Try again.');
        },
      },
    );
  };

  const headingId = `ack-${item.kind}`;
  return (
    <section className="ack-item" aria-labelledby={headingId}>
      <div className="ack-item-header">
        <h2 id={headingId}>{item.title}</h2>
        <Badge tone={item.restriction === 'full' ? 'danger' : 'warning'}>
          {item.restriction === 'full' ? 'Access paused' : 'Changes paused'}
        </Badge>
      </div>
      <p className="text-secondary">{PENDING_EFFECT[item.restriction]}</p>
      <div className="ack-reading">
        <DocumentReader
          kind={item.kind}
          footer={(document) => (
            <div className="ack-actions">
              {error && <Notice tone="danger">{error}</Notice>}
              <Button
                variant="primary"
                loading={acknowledge.isPending}
                onClick={() => submit(document)}
              >
                I have read the {document.title}
              </Button>
            </div>
          )}
        />
      </div>
    </section>
  );
}
