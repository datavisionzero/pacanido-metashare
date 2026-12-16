import { Link } from 'react-router';
import { ArrowRight } from 'lucide-react';
import { useQueries } from '@tanstack/react-query';
import {
  api,
  archiveApi,
  archiveKeys,
  queryKeys,
  useRecords,
  type DependentSet,
  type FieldError,
  type FormView,
  type ProfileIdentity,
  type ProfilePreview,
} from '../../../api';
import { hasRole } from '../../../app/roles';
import { useMember } from '../../../app/useSession';
import { Badge, Notice, MemberName } from '../../../components';
import { formatCount } from '../../../lib/format';
import { profileFieldLabel } from '../../../lib/profileForms';
import { documentTitle, fieldLabel, recordPath, typeLabel } from '../../../lib/records';
import { ARCHIVE_PATH } from '../../archive/archiveLabels';

function revisionText(identity: ProfileIdentity): string {
  if (identity.builtIn) return 'built in, no revision';
  return identity.publisherRevision ? `revision ${identity.publisherRevision}` : 'no revision yet';
}

function Identity({ identity, label }: { identity: ProfileIdentity; label: string }) {
  return (
    <div className="profile-identity">
      <span className="text-meta">{label}</span>
      <code className="profile-id">{identity.id}</code>
      <span className="text-secondary">{revisionText(identity)}</span>
    </div>
  );
}

const CHANGE_KINDS: Record<string, string> = {
  added: 'Added',
  changed: 'Changed',
  removed: 'Removed',
  deprecated: 'Deprecated',
  reactivated: 'Reactivated',
};

const SECTION_NAMES: Record<string, string> = {
  labels: 'Label',
  externalIds: 'External ID system',
  codes: 'Code',
};

const SHOWN = 10;

/** The rest of a dependent set beyond the linked entries. */
function More({ set, shown }: { set: DependentSet; shown: number }) {
  if (set.count <= shown) return null;
  return <li className="text-meta">and {(set.count - shown).toLocaleString('en')} more</li>;
}

/** Up to ten published records of a dependent set, linked by name. */
function DependentLinks({ set }: { set: DependentSet }) {
  const shown = set.ids.slice(0, SHOWN);
  const { records } = useRecords(shown);
  if (shown.length === 0) return null;
  return (
    <ul className="dependent-links" aria-label="Affected published records">
      {shown.map((id) => {
        const record = records.get(id);
        return (
          <li key={id}>
            {record ? (
              <Link to={recordPath(record.type, id)}>
                {documentTitle(record.document)} ({typeLabel(record.type).toLowerCase()})
              </Link>
            ) : (
              <code>{id}</code>
            )}
          </li>
        );
      })}
      <More set={set} shown={shown.length} />
    </ul>
  );
}

/**
 * Up to ten archived records, linked to the archive by name for members who may open it (Moderators and
 * Administrators, vision: profile preview); others see the record IDs only.
 */
function ArchivedLinks({ set, permitted }: { set: DependentSet; permitted: boolean }) {
  const shown = set.ids.slice(0, SHOWN);
  const archived = useQueries({
    queries: shown.map((id) => ({
      queryKey: archiveKeys.archiveRecord(id),
      queryFn: ({ signal }: { signal: AbortSignal }) => archiveApi.getArchived(id, signal),
      enabled: permitted,
      staleTime: 30_000,
      retry: false,
    })),
  });
  if (shown.length === 0) return null;
  return (
    <ul className="dependent-links" aria-label="Affected archived records">
      {shown.map((id, index) => {
        const archival = archived[index]?.data?.archival;
        if (!permitted) {
          return (
            <li key={id}>
              <code>{id}</code>
            </li>
          );
        }
        return (
          <li key={id}>
            <Link to={`${ARCHIVE_PATH}/${encodeURIComponent(id)}`}>
              {archival ? (
                <>
                  {archival.title || 'Untitled'} ({typeLabel(archival.type).toLowerCase()},
                  archived)
                </>
              ) : (
                <code>{id}</code>
              )}
            </Link>
          </li>
        );
      })}
      <More set={set} shown={shown.length} />
    </ul>
  );
}

/**
 * Up to ten open proposals, linked to their review page by the first proposed record's title for members who review
 * (Moderators and Administrators); others see the count only.
 */
function ProposalLinks({ set, permitted }: { set: DependentSet; permitted: boolean }) {
  const shown = permitted ? set.ids.slice(0, SHOWN) : [];
  const proposals = useQueries({
    queries: shown.map((id) => ({
      queryKey: queryKeys.reviewSubmission(id),
      queryFn: ({ signal }: { signal: AbortSignal }) => api.getReviewSubmission(id, signal),
      staleTime: 30_000,
      retry: false,
    })),
  });
  if (shown.length === 0) return null;
  return (
    <ul className="dependent-links" aria-label="Affected open proposals">
      {shown.map((id, index) => {
        const submission = proposals[index]?.data;
        const first = submission?.records[0];
        return (
          <li key={id}>
            <Link to={`/review/submissions/${encodeURIComponent(id)}`}>
              {submission && first ? (
                <>
                  {first.title || 'Untitled'}
                  {submission.records.length > 1 &&
                    ` and ${formatCount(submission.records.length - 1, 'more record')}`}{' '}
                  (proposal by <MemberName member={submission.author} />)
                </>
              ) : (
                <>
                  Proposal <code>{id}</code>
                </>
              )}
            </Link>
          </li>
        );
      })}
      <More set={set} shown={shown.length} />
    </ul>
  );
}

/** The resulting contribution forms: the fields of each record type with labels and requirements. */
function FormsPreview({ forms }: { forms: readonly FormView[] }) {
  return (
    <details className="forms-preview">
      <summary>Resulting contribution forms</summary>
      <div className="forms-preview-grid">
        {forms.map((form) => (
          <section key={form.recordType} aria-label={`${typeLabel(form.recordType)} form`}>
            <h4>{typeLabel(form.recordType)}</h4>
            <ul>
              {form.fields.map((field) => (
                <li key={field.field}>
                  {field.kind === 'external_id' ||
                  field.kind.startsWith('custom_') ||
                  field.kind === 'code'
                    ? profileFieldLabel(field)
                    : (field.label ?? fieldLabel(field.field))}
                  {field.codes && (
                    <span className="text-meta"> · {formatCount(field.codes.length, 'code')}</span>
                  )}
                  {field.required && <Badge tone="accent">Required</Badge>}
                </li>
              ))}
              {form.creditRoles &&
                Object.entries(form.creditRoles).map(([role, label]) => (
                  <li key={role}>
                    {label} <span className="text-meta">({role} credits)</span>
                  </li>
                ))}
            </ul>
          </section>
        ))}
      </div>
    </details>
  );
}

export interface ProfilePreviewPanelProps {
  preview: ProfilePreview;
  /** Errors of a refused publication, which replace the preview's own. */
  blocked?: readonly FieldError[] | null;
  /** Errors whose path no editor input shows. */
  otherErrors: readonly FieldError[];
}

/**
 * What publishing the draft would do: the current and next profile ID and revision, the changed definition entries,
 * blocking problems with their reasons, the affected records and proposals, warnings for connected libraries, and the
 * resulting forms.
 */
export function ProfilePreviewPanel({ preview, blocked, otherErrors }: ProfilePreviewPanelProps) {
  const errors = blocked ?? preview.errors;
  const { publishedRecords, archivedRecords, openProposals, requirements } = preview.impact;
  const affected = publishedRecords.count + archivedRecords.count + openProposals.count;
  // The editor is for Administrators, but each list still follows the permission of the page it links to.
  const moderator = hasRole(useMember()?.role, 'moderator');
  return (
    <section className="profile-preview" aria-labelledby="profile-preview-heading">
      <h2 id="profile-preview-heading" tabIndex={-1}>
        Preview of the change
      </h2>
      <div className="profile-identities">
        <Identity identity={preview.current} label="Active now" />
        <ArrowRight aria-hidden="true" className="profile-identity-arrow" />
        <Identity identity={preview.next} label="After publishing" />
      </div>
      <p className="text-secondary">
        {preview.switchesProfile
          ? 'Publishing switches the share to another profile ID.'
          : preview.definitionChanged
            ? 'The definition changes, so the publisher revision advances by one.'
            : 'The definition is unchanged, so the publisher revision stays the same.'}
      </p>

      {errors.length > 0 && (
        <Notice tone="danger" title="This change cannot be published">
          <p>Nothing changes until every problem is resolved. The draft stays available.</p>
          <ul className="message-list">
            {(blocked ? errors : otherErrors).map((error, index) => (
              <li key={`${error.field}-${index}`}>{error.message}</li>
            ))}
            {!blocked && otherErrors.length < errors.length && (
              <li>
                {formatCount(errors.length - otherErrors.length, 'problem')} marked beside the
                fields.
              </li>
            )}
          </ul>
        </Notice>
      )}

      {preview.warnings.map((warning) => (
        <Notice key={warning.code} tone="warning">
          {warning.message}
        </Notice>
      ))}

      <div className="profile-preview-columns">
        <section aria-labelledby="profile-changes-heading">
          <h3 id="profile-changes-heading">Changed definitions ({preview.changes.length})</h3>
          {preview.changes.length === 0 ? (
            <p className="text-secondary">No label, external ID system, or code changes.</p>
          ) : (
            <ul className="profile-changes">
              {preview.changes.map((change) => (
                <li key={`${change.section}-${change.key}`}>
                  <Badge
                    tone={
                      change.kind === 'removed' || change.kind === 'changed' ? 'warning' : 'neutral'
                    }
                  >
                    {CHANGE_KINDS[change.kind] ?? change.kind}
                  </Badge>{' '}
                  <span className="text-meta">{SECTION_NAMES[change.section]}</span>{' '}
                  <code>{change.key}</code>
                  {change.before && change.after
                    ? `: ${change.before} → ${change.after}`
                    : change.after
                      ? `: ${change.after}`
                      : change.before
                        ? `: ${change.before}`
                        : ''}
                </li>
              ))}
            </ul>
          )}
        </section>
        <section aria-labelledby="profile-impact-heading">
          <h3 id="profile-impact-heading">Affected catalog</h3>
          <dl className="impact-list">
            <div>
              <dt>Published records</dt>
              <dd>{publishedRecords.count.toLocaleString('en')}</dd>
            </div>
            <div>
              <dt>Archived records</dt>
              <dd>{archivedRecords.count.toLocaleString('en')}</dd>
            </div>
            <div>
              <dt>Open proposals</dt>
              <dd>{openProposals.count.toLocaleString('en')}</dd>
            </div>
          </dl>
          {affected === 0 && (
            <p className="text-secondary">No record or proposal uses the changed fields.</p>
          )}
          <DependentLinks set={publishedRecords} />
          <ArchivedLinks set={archivedRecords} permitted={moderator} />
          <ProposalLinks set={openProposals} permitted={moderator} />
          {requirements.length > 0 && (
            <ul className="message-list">
              {requirements.map((entry) => (
                <li key={`${entry.recordType}-${entry.field}`}>
                  {typeLabel(entry.recordType)}, {fieldLabel(entry.field)}: {entry.message}
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
      <FormsPreview forms={preview.forms} />
    </section>
  );
}
