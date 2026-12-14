import { useState, type ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router';
import { FilePen, History, Hourglass } from 'lucide-react';
import {
  useDiscardDraft,
  useDrafts,
  useSubmissions,
  type DraftRecordSummary,
  type DraftSummary,
  type Submission,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  ServiceFailureState,
  TabPanel,
  Tabs,
  useToast,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { draftPath, recordPath, submissionPath, typeLabel } from '../../lib/records';
import { SUBMISSION_STATUS } from './submissionStatus';
import './Contributions.css';

type TabId = 'drafts' | 'pending' | 'history';

const TAB_IDS: readonly TabId[] = ['drafts', 'pending', 'history'];

/** My contributions: private drafts, submissions awaiting review, and decided submissions. */
export function ContributionsPage() {
  useDocumentTitle('My contributions');
  const [params, setParams] = useSearchParams();
  const requested = params.get('tab');
  const tab: TabId = TAB_IDS.includes(requested as TabId) ? (requested as TabId) : 'drafts';
  const drafts = useDrafts();
  const submissions = useSubmissions();

  const pending = submissions.data?.items.filter((item) => item.status === 'pending') ?? [];
  const decided =
    submissions.data?.items
      .filter((item) => item.status !== 'pending')
      .sort((a, b) => (b.decidedAt ?? b.submittedAt).localeCompare(a.decidedAt ?? a.submittedAt)) ??
    [];

  return (
    <div className="page">
      <div className="page-heading">
        <h1>My contributions</h1>
        <ButtonLink to="/add" variant="secondary">
          Add a record
        </ButtonLink>
      </div>
      <Tabs
        label="My contributions"
        idPrefix="contributions"
        value={tab}
        onChange={(next) => setParams(next === 'drafts' ? {} : { tab: next }, { replace: true })}
        tabs={[
          { id: 'drafts', label: 'Drafts', count: drafts.data?.items.length },
          { id: 'pending', label: 'Pending', count: submissions.data ? pending.length : undefined },
          { id: 'history', label: 'History' },
        ]}
      />
      <TabPanel idPrefix="contributions" id={tab}>
        {tab === 'drafts' ? (
          <DraftsPanel drafts={drafts} />
        ) : (
          <SubmissionsPanel
            query={submissions}
            items={tab === 'pending' ? pending : decided}
            empty={
              tab === 'pending' ? (
                <EmptyState
                  compact
                  icon={<Hourglass />}
                  title="Nothing awaits review"
                  headingLevel={2}
                >
                  <p>Submissions you send for review appear here until a reviewer decides them.</p>
                </EmptyState>
              ) : (
                <EmptyState compact icon={<History />} title="No decisions yet" headingLevel={2}>
                  <p>Approved and rejected submissions appear here with the reviewer’s reason.</p>
                </EmptyState>
              )
            }
          />
        )}
      </TabPanel>
    </div>
  );
}

function AffectedRecords({
  records,
}: {
  records: readonly (DraftRecordSummary & { recordId?: string | null })[];
}) {
  return (
    <ul className="affected-records">
      {records.map((record) => {
        const id = record.recordId ?? (record.action === 'edit' ? record.ref : null);
        return (
          <li key={record.ref}>
            <Badge tone={record.action === 'create' ? 'accent' : 'neutral'}>
              {record.action === 'create' ? 'New' : 'Edit'}
            </Badge>
            <span className="text-meta">{typeLabel(record.type)}</span>
            {id ? (
              <Link to={recordPath(record.type, id)} className="record-link">
                {record.title}
              </Link>
            ) : (
              <strong>{record.title}</strong>
            )}
          </li>
        );
      })}
    </ul>
  );
}

function DraftsPanel({ drafts }: { drafts: ReturnType<typeof useDrafts> }) {
  const discard = useDiscardDraft();
  const toast = useToast();
  const [discarding, setDiscarding] = useState<DraftSummary | null>(null);

  if (drafts.isPending) return <LoadingState label="Loading drafts" rows={3} />;
  if (drafts.isError) {
    return (
      <ServiceFailureState
        compact
        error={drafts.error}
        onRetry={() => void drafts.refetch()}
        retrying={drafts.isFetching}
      />
    );
  }
  if (drafts.data.items.length === 0) {
    return (
      <EmptyState
        compact
        icon={<FilePen />}
        title="No drafts"
        headingLevel={2}
        actions={
          <ButtonLink to="/add/video" variant="secondary">
            Add a video
          </ButtonLink>
        }
      >
        <p>Drafts are private. Only you see them until you submit them.</p>
      </EmptyState>
    );
  }

  return (
    <>
      <ul className="work-list" aria-label="Drafts">
        {drafts.data.items.map((draft) => (
          <li key={draft.id} className="work-item">
            <AffectedRecords records={draft.records} />
            <p className="text-meta">
              <Badge>Draft</Badge> Last saved {formatDateTime(draft.updatedAt)} · Kept until{' '}
              {formatDateTime(draft.expiresAt)}
            </p>
            <div className="work-actions">
              <ButtonLink to={draftPath(draft.id)} variant="primary" size="small">
                Resume
              </ButtonLink>
              <Button
                variant="quiet"
                size="small"
                onClick={() => {
                  discard.reset();
                  setDiscarding(draft);
                }}
              >
                Discard
              </Button>
            </div>
          </li>
        ))}
      </ul>
      <ConfirmDialog
        open={discarding !== null}
        title="Discard this draft?"
        confirmLabel="Discard draft"
        pending={discard.isPending}
        error={discard.isError ? 'The draft could not be discarded. Try again.' : null}
        onCancel={() => setDiscarding(null)}
        onConfirm={() => {
          if (!discarding) return;
          discard.mutate(discarding.id, {
            onSuccess: () => {
              setDiscarding(null);
              toast.show({ message: 'The draft was discarded.' });
            },
          });
        }}
      >
        <p>The whole draft is removed. This cannot be undone. It contains:</p>
        <ul className="dialog-list">
          {discarding?.records.map((record) => (
            <li key={record.ref}>{record.title}</li>
          ))}
        </ul>
      </ConfirmDialog>
    </>
  );
}

function SubmissionsPanel({
  query,
  items,
  empty,
}: {
  query: ReturnType<typeof useSubmissions>;
  items: readonly Submission[];
  empty: ReactNode;
}) {
  if (query.isPending) return <LoadingState label="Loading submissions" rows={3} />;
  if (query.isError) {
    return (
      <ServiceFailureState
        compact
        error={query.error}
        onRetry={() => void query.refetch()}
        retrying={query.isFetching}
      />
    );
  }
  if (items.length === 0) return empty;
  return (
    <ul className="work-list" aria-label="Submissions">
      {items.map((submission) => {
        const status = SUBMISSION_STATUS[submission.status];
        return (
          <li key={submission.id} className="work-item">
            <AffectedRecords records={submission.records} />
            <p className="text-meta">
              <Badge tone={status.tone}>{status.label}</Badge>{' '}
              {submission.status === 'pending'
                ? `Submitted ${formatDateTime(submission.submittedAt)}`
                : `${submission.decision?.reviewer ? `By ${submission.decision.reviewer.username} · ` : ''}Decided ${formatDateTime(submission.decidedAt ?? submission.submittedAt)}`}
            </p>
            {submission.status === 'rejected' && submission.decision?.reason && (
              <p className="decision-reason">
                <strong>Reason:</strong> {submission.decision.reason}
              </p>
            )}
            {submission.status === 'approved' && submission.decision?.comment && (
              <p className="decision-reason">
                <strong>Comment:</strong> {submission.decision.comment}
              </p>
            )}
            <div className="work-actions">
              <ButtonLink to={submissionPath(submission.id)} variant="secondary" size="small">
                {submission.status === 'pending' ? 'View status' : 'View details'}
              </ButtonLink>
            </div>
          </li>
        );
      })}
    </ul>
  );
}
