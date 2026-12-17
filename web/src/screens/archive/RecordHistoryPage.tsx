import { PageTitle } from '../../app/shell/PageTitle';
import { restrictionRefusal } from '../reports/reportLabels';
import { useEffect, useState, type ReactNode } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { ArrowLeft, FileQuestion, GitCompare, RotateCcw } from 'lucide-react';
import {
  isApiError,
  useHistory,
  usePreviewRestoration,
  useRecord,
  useRecords,
  useRestoreRevision,
  useRevisionComparison,
  type HistoryEntry,
  type HistoryView,
  type RecordType,
  type RestorationObstacle,
  type RestorationPreview,
  type RevisionVersionChanges,
  type SubmitResult,
} from '../../api';
import { hasRole } from '../../app/roles';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Badge,
  Button,
  ScrollFooter,
  ButtonLink,
  Comparison,
  Dialog,
  EmptyState,
  LoadingState,
  Notice,
  Select,
  ServiceFailureState,
  useToast,
  creditedName,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { CORRECTION_FIELD_LABELS, versionFieldText } from '../../lib/versionCorrections';
import {
  collectionInfo,
  documentTitle,
  fieldLabel,
  recordPath,
  submissionPath,
  typeLabel,
} from '../../lib/records';
import { ProposalComparison } from '../contributions/comparison';
import { describeItem, describeValue } from '../contributions/values';
import { reviewReasonText } from '../review/reviewState';
import { archivePath } from './archiveLabels';
import { linkedIds } from './archiveLogic';
import './Archive.css';

const KIND_LABELS: Record<string, string> = {
  direct: 'Published directly',
  manual: 'Approved by a reviewer',
  automatic: 'Approved automatically',
  merge: 'Merge',
};

/** Who changed a record and when, newest first. Reviewers also compare retained revisions and restore one. */
export function RecordHistoryPage({ collection }: { collection: string }) {
  const { id = '' } = useParams();
  const history = useHistory(id);
  const info = collectionInfo(collection);
  if (history.isPending) return <LoadingState label="Loading the history" />;
  if (history.isError && !history.data) {
    if (isApiError(history.error) && history.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This history is not available"
          actions={
            <ButtonLink to={`/browse/${info?.id ?? 'videos'}`} variant="secondary">
              Browse the catalog
            </ButtonLink>
          }
        >
          <p>The record may not be published, or the link may be mistyped.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={history.error}
        onRetry={() => void history.refetch()}
        retrying={history.isFetching}
      />
    );
  }
  return <History data={history.data} list={history} />;
}

function History({ data, list }: { data: HistoryView; list: ReturnType<typeof useHistory> }) {
  const member = useSignedInMember();
  const reviewer = hasRole(member.role, 'moderator');
  const published = data.state === 'published';
  const record = useRecord(data.recordId);
  const title = record.data && published ? documentTitle(record.data.document) : data.recordId;
  useDocumentTitle(`History of ${title}`);
  const detailed = data.entries.filter((entry) => entry.detailed);
  const [from, setFrom] = useState<number | null>(null);
  const [to, setTo] = useState<number | null>(null);
  const [restoring, setRestoring] = useState<number | null>(null);

  const compareWithCurrent = (revision: number) => {
    setFrom(revision);
    setTo(null);
    window.setTimeout(() => document.getElementById('history-comparison')?.focus(), 0);
  };

  return (
    <div className="page page-narrow">
      {published ? (
        <Link to={recordPath(data.type, data.recordId)} className="back-link">
          <ArrowLeft aria-hidden="true" />
          Back to the record
        </Link>
      ) : (
        data.state === 'archived' && (
          <Link to={archivePath(data.recordId)} className="back-link">
            <ArrowLeft aria-hidden="true" />
            Back to the archived record
          </Link>
        )
      )}
      <div className="page-heading">
        <p className="text-meta">{typeLabel(data.type)}</p>
        <PageTitle help="Revision details are kept for 30 days or while the revision is current. After that, only who made the change and when remain.">{`History of ${published ? `“${title}”` : data.recordId}`}</PageTitle>
      </div>

      {data.mergedInto && (
        <Notice tone="info" title="Merged into another record">
          This record was a duplicate.{' '}
          <Link to={recordPath(data.type, data.mergedInto)}>
            Open the record it was merged into
          </Link>
        </Notice>
      )}
      {data.state === 'archived' && (
        <Notice tone="info">This record is archived. It returns through reactivation.</Notice>
      )}

      <section className="stack" aria-labelledby="revisions-heading">
        <h2 id="revisions-heading">Revisions ({data.total})</h2>
        <ol className="history-list">
          {data.entries.map((entry) => (
            <RevisionRow
              key={entry.revision}
              entry={entry}
              versionName={(versionId) => {
                const versions = record.data?.versions ?? [];
                const index = versions.findIndex((version) => version.id === versionId);
                return index === -1
                  ? null
                  : versions[index]?.label?.trim() || `Version ${index + 1}`;
              }}
              actions={
                reviewer && entry.detailed && !entry.current ? (
                  <>
                    <Button
                      size="small"
                      variant="secondary"
                      icon={<GitCompare />}
                      onClick={() => compareWithCurrent(entry.revision)}
                      aria-label={`Compare revision ${entry.revision} with the current one`}
                    >
                      Compare
                    </Button>
                    {published && (
                      <Button
                        size="small"
                        variant="secondary"
                        icon={<RotateCcw />}
                        onClick={() => setRestoring(entry.revision)}
                        aria-label={`Restore revision ${entry.revision}`}
                      >
                        Restore this revision
                      </Button>
                    )}
                  </>
                ) : null
              }
            />
          ))}
        </ol>
      </section>

      {reviewer && detailed.length > 1 && (
        <section className="stack" aria-labelledby="compare-heading">
          <h2 id="compare-heading">Compare revisions</h2>
          <div className="history-compare">
            <Select
              label="From"
              value={from === null ? '' : String(from)}
              onChange={(event) => setFrom(event.target.value ? Number(event.target.value) : null)}
              options={[
                { value: '', label: 'Choose a revision' },
                ...detailed
                  .filter((entry) => !entry.current)
                  .map((entry) => ({
                    value: String(entry.revision),
                    label: `Revision ${entry.revision}`,
                  })),
              ]}
            />
            <Select
              label="To"
              value={to === null ? '' : String(to)}
              onChange={(event) => setTo(event.target.value ? Number(event.target.value) : null)}
              options={[
                { value: '', label: 'The current revision' },
                ...detailed
                  .filter((entry) => !entry.current)
                  .map((entry) => ({
                    value: String(entry.revision),
                    label: `Revision ${entry.revision}`,
                  })),
              ]}
            />
          </div>
          {from !== null && (
            <RevisionComparisonView
              recordId={data.recordId}
              type={data.type}
              from={from}
              to={to}
              current={data.currentRevision}
            />
          )}
        </section>
      )}

      {data.merges.length > 0 && (
        <section className="stack" aria-labelledby="merges-heading">
          <h2 id="merges-heading">Merged duplicates ({data.mergeTotal})</h2>
          <ul className="merge-list">
            {data.merges.map((merge) => (
              <li key={merge.id} className="merge-entry">
                <span className="merge-entry-main">
                  <span>
                    {merge.retiredId} merged into this record on {formatDateTime(merge.mergedAt)}
                    {merge.mergedBy && ` by ${creditedName(merge.mergedBy)}`}
                  </span>
                  {merge.reason && <span className="text-meta archive-reason">{merge.reason}</span>}
                </span>
              </li>
            ))}
          </ul>
        </section>
      )}

      <ScrollFooter
        list={list}
        count={data.entries.length + data.merges.length}
        singular="entry"
        plural="entries"
      />

      {restoring !== null && (
        <RestoreDialog
          recordId={data.recordId}
          type={data.type}
          title={title}
          revision={restoring}
          onClose={() => setRestoring(null)}
        />
      )}
    </div>
  );
}

/** A changed version value as text, for the history's version changes. */
function changeText(field: string, value: unknown): string {
  if (value === null || value === undefined) return 'none';
  if (field === 'resolution' && typeof value === 'object') {
    const { width, height } = value as { width?: number; height?: number };
    return versionFieldText('resolution', { width, height }) || 'none';
  }
  if (typeof value === 'string' || typeof value === 'number') {
    return versionFieldText(field, { [field]: value }) || 'none';
  }
  return 'none';
}

/** What a revision did to a video's file versions, for Moderators and Administrators. */
function VersionChanges({
  changes,
  versionName,
}: {
  changes: RevisionVersionChanges;
  versionName: (versionId: string) => string | null;
}) {
  const name = (id: string) => versionName(id) ?? `Version ${id}`;
  const added = changes.added ?? [];
  const removed = changes.removed ?? [];
  const corrected = changes.corrected ?? [];
  if (added.length + removed.length + corrected.length === 0) return null;
  return (
    <ul className="history-version-changes text-meta" aria-label="File version changes">
      {added.length > 0 && <li>Added {formatCount(added.length, 'file version')}</li>}
      {removed.length > 0 && <li>Removed {formatCount(removed.length, 'file version')}</li>}
      {corrected.map((entry) => (
        <li key={entry.versionId}>
          Corrected {name(entry.versionId)}:{' '}
          {Object.entries(entry.changes)
            .map(
              ([field, change]) =>
                `${CORRECTION_FIELD_LABELS[field] ?? field} ${changeText(field, change.from)} → ${changeText(field, change.to)}`,
            )
            .join('; ')}
        </li>
      ))}
    </ul>
  );
}

function RevisionRow({
  entry,
  actions,
  versionName,
}: {
  entry: HistoryEntry;
  actions: ReactNode;
  versionName: (versionId: string) => string | null;
}) {
  const kind = entry.kind ? (KIND_LABELS[entry.kind] ?? entry.kind) : null;
  const who = [
    entry.author ? `by ${creditedName(entry.author)}` : null,
    entry.reviewer ? `approved by ${creditedName(entry.reviewer)}` : null,
  ]
    .filter(Boolean)
    .join(', ');
  return (
    <li
      className={['history-entry', entry.current && 'history-entry-current']
        .filter(Boolean)
        .join(' ')}
      aria-label={`Revision ${entry.revision}`}
    >
      <span className="history-entry-main">
        <span>
          <strong>Revision {entry.revision}</strong>{' '}
          {entry.current && <Badge tone="accent">Current</Badge>}{' '}
          {!entry.detailed && <Badge>Details expired</Badge>}
        </span>
        <span className="text-meta">
          {[kind, who, formatDateTime(entry.publishedAt)].filter(Boolean).join(' · ')}
        </span>
        {entry.versionChanges && (
          <VersionChanges changes={entry.versionChanges} versionName={versionName} />
        )}
      </span>
      {actions && <span className="archive-actions">{actions}</span>}
    </li>
  );
}

function RevisionComparisonView({
  recordId,
  type,
  from,
  to,
  current,
}: {
  recordId: string;
  type: RecordType;
  from: number;
  to: number | null;
  current: number;
}) {
  const comparison = useRevisionComparison(recordId, from, to);
  const changes = comparison.data?.changes ?? [];
  const { records } = useRecords(linkedIds(changes));
  const nameOf = (id: string) => {
    const linked = records.get(id);
    return linked ? documentTitle(linked.document) : null;
  };
  if (comparison.isPending) return <LoadingState label="Comparing the revisions" rows={2} />;
  if (comparison.isError) {
    return (
      <Notice tone="danger">
        {isApiError(comparison.error) ? comparison.error.message : 'The comparison failed.'}
      </Notice>
    );
  }
  const target = to ?? current;
  return (
    <div id="history-comparison" tabIndex={-1} className="stack">
      <Comparison
        records={[
          {
            ref: `${from}-${target}`,
            label: 'Edit',
            title: `Revision ${from} → revision ${target}${to === null ? ' (current)' : ''}`,
            typeLabel: typeLabel(type),
            changes,
          },
        ]}
        fieldLabel={fieldLabel}
        formatValue={(field, value) => describeValue(field, value, nameOf)}
        formatItem={(field, key, value) =>
          field === 'alternativeNames' || field === 'alternativeTitles'
            ? describeValue(field, value, nameOf)
            : describeItem(field, key, nameOf)
        }
        headingLevel={3}
      />
    </div>
  );
}

function routeText(preview: RestorationPreview): string {
  const route = preview.proposal?.review;
  if (!route) return 'Restoring creates a new revision.';
  if (route.route === 'publish_directly') {
    return 'Publishes at once as a new revision with your name and today’s date.';
  }
  return `Waits for another reviewer before it is published: ${reviewReasonText(route.reason).toLowerCase()}.`;
}

/** Previews the restoration, lists substitutions and obstacles, states the route, and confirms. */
function RestoreDialog({
  recordId,
  type,
  title,
  revision,
  onClose,
}: {
  recordId: string;
  type: RecordType;
  title: string;
  revision: number;
  onClose: () => void;
}) {
  const preview = usePreviewRestoration(recordId);
  const restore = useRestoreRevision(recordId);
  const toast = useToast();
  const navigate = useNavigate();
  const [notice, setNotice] = useState<string | null>(null);
  const [blocked, setBlocked] = useState<RestorationObstacle[] | null>(null);
  const [submitted, setSubmitted] = useState<SubmitResult | null>(null);
  const run = preview.mutate;

  useEffect(() => {
    run(revision);
  }, [run, revision]);

  const data = preview.data;
  const obstacles = blocked ?? data?.obstacles ?? [];
  const canConfirm = Boolean(data?.previewToken) && obstacles.length === 0;

  const confirm = () => {
    if (!data?.previewToken) return;
    setNotice(null);
    restore.mutate(
      { revision, currentRevision: data.currentRevision, previewToken: data.previewToken },
      {
        onSuccess: (result) => {
          if (result.outcome === 'published') {
            toast.show({ message: `Revision ${revision} is restored as a new revision.` });
            onClose();
            void navigate(recordPath(type, recordId));
            return;
          }
          setSubmitted(result);
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.code === 'restoration_blocked') {
            const raw = failure.details.obstacles;
            setBlocked(Array.isArray(raw) ? (raw as RestorationObstacle[]) : []);
            return;
          }
          if (isApiError(failure) && failure.code === 'preview_outdated') {
            setNotice(
              'The record changed since the preview. Check the new preview and confirm again.',
            );
            setBlocked(null);
            run(revision);
            return;
          }
          setNotice(isApiError(failure) ? failure.message : 'The revision was not restored.');
        },
      },
    );
  };

  return (
    <Dialog
      open
      onClose={onClose}
      dismissible={!restore.isPending}
      size="large"
      title={
        submitted ? 'Restoration waits for review' : `Restore revision ${revision} of “${title}”?`
      }
      description={
        submitted ? undefined : (
          <p>
            The metadata, relationships, and artwork of revision {revision} replace the current
            values. File versions, OSHash matches, confirmations, blocks, and reports stay as they
            are.
          </p>
        )
      }
    >
      {submitted ? (
        <div className="stack">
          <p>
            Another Moderator or Administrator decides it. The record stays as it is until then.
          </p>
          <div className="dialog-footer">
            {submitted.submissionId && (
              <ButtonLink to={submissionPath(submitted.submissionId)} variant="secondary">
                View the submission
              </ButtonLink>
            )}
            <Button variant="primary" onClick={onClose} data-autofocus>
              Done
            </Button>
          </div>
        </div>
      ) : (
        <div className="stack">
          {notice && <Notice tone="warning">{notice}</Notice>}
          {preview.isPending && <LoadingState label="Preparing the restoration" rows={2} />}
          {preview.isError && (
            <Notice tone="danger">
              {isApiError(preview.error) ? preview.error.message : 'The preview failed.'}
            </Notice>
          )}
          {data && data.substitutions.length > 0 && (
            <Notice tone="info" title="Links to merged records now point to the surviving records">
              <ul className="message-list">
                {data.substitutions.map((substitution) => (
                  <li key={`${substitution.field}-${substitution.from}`}>
                    {fieldLabel(substitution.field.split(/[.[]/)[0] ?? substitution.field)}:{' '}
                    {substitution.from} → {substitution.to}
                  </li>
                ))}
              </ul>
            </Notice>
          )}
          {obstacles.length > 0 && (
            <Notice tone="danger" title="This revision cannot be restored as a whole">
              {restrictionRefusal(obstacles) && <p>{restrictionRefusal(obstacles)}</p>}
              <ul className="message-list">
                {obstacles.map((obstacle, index) => (
                  <li key={`${obstacle.code}-${index}`}>
                    {obstacle.field && (
                      <strong>
                        {fieldLabel(obstacle.field.split(/[.[]/)[0] ?? obstacle.field)}:{' '}
                      </strong>
                    )}
                    {obstacle.message}
                  </li>
                ))}
              </ul>
              <p>
                <Link to={`${recordPath(type, recordId)}/edit`}>Start a corrected proposal</Link>{' '}
                instead.
              </p>
            </Notice>
          )}
          {data?.proposal && obstacles.length === 0 && (
            <>
              {data.proposal.errors.length > 0 && (
                <Notice tone="danger" title="Fix these before you restore">
                  <ul className="message-list">
                    {data.proposal.errors.map((error, index) => (
                      <li key={`${error.code}-${index}`}>{error.message}</li>
                    ))}
                  </ul>
                </Notice>
              )}
              <ProposalComparison records={data.proposal.records} headingLevel={3} />
              <p className="review-route">
                <strong>Route:</strong> {routeText(data)}
              </p>
            </>
          )}
          <div className="dialog-footer">
            <Button variant="secondary" onClick={onClose} disabled={restore.isPending}>
              Cancel
            </Button>
            <Button
              variant="primary"
              onClick={confirm}
              disabled={!canConfirm}
              loading={restore.isPending}
            >
              Restore this revision
            </Button>
          </div>
        </div>
      )}
    </Dialog>
  );
}
