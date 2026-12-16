import { useState, type ReactNode } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { FilePen, History, Hourglass, MessageSquareWarning } from 'lucide-react';
import {
  isApiError,
  useContributionLimits,
  useCopySubmission,
  useDiscardDraft,
  useDrafts,
  useSubmissions,
  useWithdrawSubmission,
  type DraftRecordSummary,
  type LimitUsage,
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
  creditedName,
} from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { draftPath, recordPath, submissionPath, typeLabel } from '../../lib/records';
import { awaitingCorrections, canCopy, closedReasonText, timerState } from '../review/reviewState';
import { OwnMatchReportList } from '../hashes/OwnMatchReports';
import { OwnContentReportList } from '../reports/OwnContentReports';
import { LIMIT_LABELS, usageText } from './limits';
import { lastActivity, submissionBadge } from './submissionStatus';
import './Contributions.css';
import { actionLabel, actionTone } from '../../lib/actions';

type TabId = 'changes' | 'drafts' | 'pending' | 'history' | 'reports' | 'content-reports';

const TAB_IDS: readonly TabId[] = [
  'changes',
  'drafts',
  'pending',
  'history',
  'reports',
  'content-reports',
];

/**
 * My contributions: submissions returned for changes, private drafts, submissions awaiting review, and decided
 * submissions.
 */
export function ContributionsPage() {
  useDocumentTitle('My contributions');
  const [params, setParams] = useSearchParams();
  const requested = params.get('tab');
  const drafts = useDrafts();
  const submissions = useSubmissions();

  const changes = submissions.data?.items.filter((item) => awaitingCorrections(item)) ?? [];
  // Requests for corrections come first: without a chosen tab the page opens on them when any exist.
  const tab: TabId = TAB_IDS.includes(requested as TabId)
    ? (requested as TabId)
    : changes.length > 0
      ? 'changes'
      : 'drafts';
  const pending =
    submissions.data?.items.filter(
      (item) => item.status === 'pending' && !awaitingCorrections(item),
    ) ?? [];
  const decided =
    submissions.data?.items
      .filter((item) => item.status !== 'pending')
      .sort((a, b) => lastActivity(b).localeCompare(lastActivity(a))) ?? [];

  return (
    <div className="page">
      <div className="page-heading">
        <h1>My contributions</h1>
        <ButtonLink to="/add" variant="secondary">
          Add a record
        </ButtonLink>
      </div>
      <LimitsSummary />
      <Tabs
        label="My contributions"
        idPrefix="contributions"
        value={tab}
        onChange={(next) => setParams({ tab: next }, { replace: true })}
        tabs={[
          {
            id: 'changes',
            label: 'Changes requested',
            count: submissions.data ? changes.length : undefined,
          },
          { id: 'drafts', label: 'Drafts', count: drafts.data?.items.length },
          { id: 'pending', label: 'Pending', count: submissions.data ? pending.length : undefined },
          { id: 'history', label: 'History' },
          { id: 'reports', label: 'Match reports' },
          { id: 'content-reports', label: 'Content reports' },
        ]}
      />
      <TabPanel idPrefix="contributions" id={tab}>
        {tab === 'drafts' ? (
          <DraftsPanel drafts={drafts} />
        ) : tab === 'reports' ? (
          <OwnMatchReportList />
        ) : tab === 'content-reports' ? (
          <OwnContentReportList />
        ) : (
          <SubmissionsPanel
            query={submissions}
            items={tab === 'changes' ? changes : tab === 'pending' ? pending : decided}
            empty={
              tab === 'changes' ? (
                <EmptyState
                  compact
                  icon={<MessageSquareWarning />}
                  title="No changes requested"
                  headingLevel={2}
                >
                  <p>
                    When a reviewer asks you to correct a submission, it appears here with the
                    deadline for your revision.
                  </p>
                </EmptyState>
              ) : tab === 'pending' ? (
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
                  <p>
                    Approved, rejected, withdrawn, and closed submissions appear here with the
                    reviewer’s reason. Unsuccessful ones are kept for 30 days.
                  </p>
                </EmptyState>
              )
            }
          />
        )}
      </TabPanel>
    </div>
  );
}

/** The member's limits on unpublished work with the current usage. */
function LimitsSummary() {
  const limits = useContributionLimits();
  if (!limits.data) return null;
  const rows: LimitUsage[] = [limits.data.openSubmissions, limits.data.drafts];
  if (limits.data.unpublishedImages.maximum > 0) rows.push(limits.data.unpublishedImages);
  return (
    <section aria-label="Your limits">
      <ul className="limit-usage">
        {rows.map((usage) => (
          <li
            key={usage.limit}
            className={usage.usage >= usage.maximum ? 'limit-usage-full' : undefined}
          >
            {LIMIT_LABELS[usage.limit]}: {usageText(usage)}
          </li>
        ))}
        <li>
          {LIMIT_LABELS.records_per_submission}: up to{' '}
          {limits.data.recordsPerSubmission.maximum.toLocaleString('en-US')}
        </li>
      </ul>
    </section>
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
            <Badge tone={actionTone(record.action)}>{actionLabel(record.action)}</Badge>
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
            <p className="text-meta">Next: finish it, preview the changes, and submit.</p>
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
            <li key={record.ref}>
              {record.title || 'Untitled'} ({typeLabel(record.type)})
            </li>
          ))}
        </ul>
      </ConfirmDialog>
    </>
  );
}

/** What comes next for the member, with the next deadline where there is one. */
function nextAction(submission: Submission): string {
  switch (submission.status) {
    case 'pending': {
      const timer = timerState(submission);
      if (timer.kind === 'corrections') {
        return timer.deadline
          ? `Next: revise and resubmit by ${timer.at} (${timer.relative}), or it closes.`
          : 'Next: revise and resubmit it.';
      }
      if (timer.kind === 'automatic') {
        return `Next: ${timer.label.toLowerCase()} (${timer.at}) unless a reviewer intervenes.`;
      }
      return 'Next: a reviewer decides it. You can revise or withdraw it until then.';
    }
    case 'approved':
      return 'Published.';
    case 'closed':
      return `${closedReasonText(submission.closedReason) ?? 'Closed.'} Nothing was published.`;
    default:
      return 'Nothing was published.';
  }
}

function activityText(submission: Submission): string {
  switch (submission.status) {
    case 'pending':
      return `${submission.revision > 1 ? `Revised (revision ${submission.revision})` : 'Submitted'} ${formatDateTime(submission.submittedAt)}`;
    case 'withdrawn':
      return `Withdrawn ${formatDateTime(lastActivity(submission))}`;
    case 'closed':
      return `Closed ${formatDateTime(lastActivity(submission))}`;
    default:
      return `${submission.decision?.reviewer ? `By ${creditedName(submission.decision.reviewer)} · ` : ''}Decided ${formatDateTime(lastActivity(submission))}`;
  }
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
  const withdraw = useWithdrawSubmission();
  const copy = useCopySubmission();
  const navigate = useNavigate();
  const toast = useToast();
  const [withdrawing, setWithdrawing] = useState<Submission | null>(null);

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
    <>
      <ul className="work-list" aria-label="Submissions">
        {items.map((submission) => {
          const status = submissionBadge(submission);
          const pending = submission.status === 'pending';
          const corrections = awaitingCorrections(submission);
          const copyable = canCopy(submission);
          return (
            <li key={submission.id} className="work-item">
              <AffectedRecords records={submission.records} />
              <p className="text-meta">
                <Badge tone={status.tone}>{status.label}</Badge> {activityText(submission)}
              </p>
              {corrections && submission.changesRequestedReason && (
                <p className="decision-reason">
                  <strong>Reason:</strong> {submission.changesRequestedReason}
                </p>
              )}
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
              <p className="text-meta">{nextAction(submission)}</p>
              {copyable && submission.retainedUntil && (
                <p className="text-meta">
                  Kept until {formatDateTime(submission.retainedUntil)} (deleted{' '}
                  {formatRelative(submission.retainedUntil)}).
                </p>
              )}
              <div className="work-actions">
                {pending && (
                  <ButtonLink
                    to={`${submissionPath(submission.id)}/revise`}
                    variant="primary"
                    size="small"
                  >
                    {corrections ? 'Continue editing' : 'Revise'}
                  </ButtonLink>
                )}
                <ButtonLink to={submissionPath(submission.id)} variant="secondary" size="small">
                  {pending ? 'View status' : 'View details'}
                </ButtonLink>
                {copyable && (
                  <Button
                    variant="secondary"
                    size="small"
                    loading={copy.isPending && copy.variables === submission.id}
                    onClick={() =>
                      copy.mutate(submission.id, {
                        onSuccess: (draft) => {
                          toast.show({ message: 'Copied into a new private draft.' });
                          void navigate(draftPath(draft.id));
                        },
                        onError: (error) =>
                          toast.show({
                            tone: 'danger',
                            message: isApiError(error)
                              ? error.message
                              : 'The submission could not be copied. Try again.',
                          }),
                      })
                    }
                  >
                    Copy to a new draft
                  </Button>
                )}
                {pending && (
                  <Button
                    variant="quiet"
                    size="small"
                    onClick={() => {
                      withdraw.reset();
                      setWithdrawing(submission);
                    }}
                  >
                    Withdraw
                  </Button>
                )}
              </div>
            </li>
          );
        })}
      </ul>
      <ConfirmDialog
        open={withdrawing !== null}
        title="Withdraw this submission?"
        confirmLabel="Withdraw"
        pending={withdraw.isPending}
        error={
          withdraw.isError
            ? isApiError(withdraw.error)
              ? withdraw.error.message
              : 'The submission could not be withdrawn. Try again.'
            : null
        }
        onCancel={() => setWithdrawing(null)}
        onConfirm={() => {
          if (!withdrawing) return;
          withdraw.mutate(withdrawing.id, {
            onSuccess: () => {
              setWithdrawing(null);
              toast.show({ message: 'The submission was withdrawn.' });
            },
          });
        }}
      >
        <p>It leaves the review queue and nothing is published. It affects:</p>
        <ul className="dialog-list">
          {withdrawing?.records.map((record) => (
            <li key={record.ref}>
              {record.title || 'Untitled'} ({typeLabel(record.type)})
            </li>
          ))}
        </ul>
      </ConfirmDialog>
    </>
  );
}
