import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import type {
  ArchivedRecordView,
  ComparedRecord,
  MergeConflict,
  Preview,
  PreviewMessage,
  ProposalItem,
} from '../../api';
import { Notice } from '../../components';
import { itemTitle } from '../../lib/proposal';
import { fieldLabel, recordPath, typeLabel } from '../../lib/records';
import { ProposalComparison } from './comparison';
import { comparisonNames } from './comparisonData';
import { ClaimedElsewhere, type Holder } from '../hashes/ClaimedHashNotice';
import { ReportMatchDialog } from '../record/ReportMatchDialog';
import { ClaimHolderNote } from './ClaimHolder';
import { ConflictSummary, type RecordName } from './ConflictResolver';
import { DuplicateReview } from './DuplicateReview';
import { QualityMessages } from './QualityMessages';
import { ArchivedReferenceIssue, OneDecisionNotice } from './Reactivation';
import { duplicateId, explanationId } from './duplicates';
import './DuplicateReview.css';

// Preview errors about a whole record rather than a field. The editor cannot fix them directly.
const RECORD_ISSUES = new Set([
  'record_locked',
  'base_revision_outdated',
  'record_not_found',
  'hash_conflict',
]);

const ISSUE_TEXT: Partial<Record<string, string>> = {
  record_locked:
    'Another member’s open submission is changing this record. You can submit once it is decided; linking to it stays possible.',
  name_taken:
    'A published record already uses this exact name. Names of this type are unique, so choose a different name or use the existing record.',
};

export interface PreviewBodyProps {
  preview: Preview;
  items: readonly ProposalItem[];
  mainRef?: string;
  /** A link to the editor for a field error. */
  editorLink: (message: PreviewMessage, text: ReactNode) => ReactNode;
  /** A link to one conflict in the editor's resolution view. */
  conflictLink: (conflict: MergeConflict, text: string) => ReactNode;
  explanations: Readonly<Record<string, string>>;
  onExplanationChange: (ref: string, text: string) => void;
  onUseExisting?: (ref: string, recordId: string, name: string) => void;
  /** Replaces a new record with the reactivation of the archived record it duplicates. */
  onRequestReactivation?: (ref: string, recordId: string) => void;
  /** Adds a linked archived record to the proposal for reactivation. */
  onIncludeForReactivation?: (view: ArchivedRecordView) => void;
  showExplanationErrors: boolean;
}

/**
 * The comparison of a whole proposal before confirmation: what blocks it, potential duplicates,
 * every affected record with New and Edit labels, and the published records it links to.
 */
export function PreviewBody({
  preview,
  items,
  mainRef,
  editorLink,
  conflictLink,
  explanations,
  onExplanationChange,
  onUseExisting,
  onRequestReactivation,
  onIncludeForReactivation,
  showExplanationErrors,
}: PreviewBodyProps) {
  // Reporting the match that holds an OSHash this proposal claims.
  const [holder, setHolder] = useState<(Holder & { claimedFor: string | null }) | null>(null);
  const nameOf = comparisonNames(preview.records, preview.linkedRecords, items);
  const conflicts = preview.conflicts ?? [];
  const duplicates = preview.duplicates ?? [];
  const errors = preview.errors.filter((error) => error.code !== 'merge_conflict');
  const recordOf = (ref: string): RecordName | null => {
    const record = preview.records.find((entry) => entry.ref === ref);
    if (record) return { title: record.title || 'Untitled', typeLabel: typeLabel(record.type) };
    const item = items.find((entry) => entry.ref === ref);
    return item ? { title: itemTitle(item) || 'Untitled', typeLabel: typeLabel(item.type) } : null;
  };

  const issue = (message: PreviewMessage) => {
    const record = message.ref ? recordOf(message.ref) : null;
    const prefix = record ? <strong>{record.title}: </strong> : null;
    const text = ISSUE_TEXT[message.code] ?? message.message;
    if (message.code === 'explanation_required' && message.ref) {
      return (
        <>
          {prefix}
          <a
            href={`#${explanationId(message.ref)}`}
            onClick={(event) => {
              event.preventDefault();
              const target =
                document.getElementById(explanationId(message.ref ?? '')) ??
                document.getElementById(duplicateId(message.ref ?? ''));
              target?.focus();
            }}
          >
            {text}
          </a>
        </>
      );
    }
    if (message.code === 'archived_reference') {
      return (
        <>
          {prefix}
          <ArchivedReferenceIssue message={message} onInclude={onIncludeForReactivation} />
        </>
      );
    }
    if (message.code === 'hash_conflict' && message.claim) {
      const compared = preview.records.find((entry) => entry.ref === message.ref);
      // The member's video is suggested as the correct one when it is published (an edit).
      const claimedFor = compared?.action === 'edit' ? compared.ref : null;
      return (
        <>
          {prefix}
          <ClaimedElsewhere
            claimed={{
              reportId: message.claim.reportId,
              videoId: message.claim.videoId ?? null,
              versionId: message.claim.versionId ?? null,
            }}
            title={record?.title ?? 'this video'}
            outcome="This proposal cannot be submitted with it."
            onReport={(found) => setHolder({ ...found, claimedFor })}
          />
        </>
      );
    }
    if (RECORD_ISSUES.has(message.code)) {
      const compared = preview.records.find((entry) => entry.ref === message.ref);
      return (
        <>
          {prefix}
          {text}{' '}
          {compared?.action === 'edit' && (
            <Link to={recordPath(compared.type, compared.ref)}>Open the published record</Link>
          )}
        </>
      );
    }
    const field = message.field ? `${fieldLabel(message.field.split('.')[0] ?? '')}: ` : '';
    return (
      <>
        {prefix}
        {editorLink(message, `${field}${text}`)}
        {message.holder && (
          <>
            {' '}
            <ClaimHolderNote holder={message.holder} />
          </>
        )}
        {message.recordId && (
          <>
            {' '}
            <Link to={recordPath('video', message.recordId)}>Open the affected video</Link>
          </>
        )}
      </>
    );
  };

  const linked = Object.entries(preview.linkedRecords ?? {}).filter(
    ([id]) => !preview.records.some((record) => record.ref === id),
  );

  return (
    <>
      {holder && (
        <ReportMatchDialog
          open
          videoId={holder.videoId}
          title={holder.title}
          version={holder.version}
          initialSuggestion={
            holder.claimedFor
              ? { id: holder.claimedFor, title: recordOf(holder.claimedFor)?.title ?? 'This video' }
              : undefined
          }
          replacesClaim
          onClose={() => setHolder(null)}
        />
      )}
      {errors.length > 0 && (
        <div className="error-summary" role="alert">
          <h2>Fix these before you continue</h2>
          <p className="text-secondary">
            Nothing in this proposal enters the review queue until every record passes.
          </p>
          <ul>
            {errors.map((message, index) => (
              <li key={`${message.code}-${message.ref ?? ''}-${index}`}>{issue(message)}</li>
            ))}
          </ul>
        </div>
      )}
      {conflicts.length > 0 && (
        <Notice tone="warning" title="The catalog changed in ways that conflict with this proposal">
          <p>
            Decide each conflict in the editor before you can confirm. Changes that do not conflict
            are carried over automatically.
          </p>
          <ConflictSummary
            conflicts={conflicts}
            recordOf={recordOf}
            nameOf={nameOf}
            linkTo={conflictLink}
          />
        </Notice>
      )}
      {preview.warnings.length > 0 && (
        <Notice tone="warning" title="Check before you continue">
          <ul className="message-list">
            {preview.warnings.map((message, index) => (
              <li key={`${message.code}-${index}`}>
                {message.ref && recordOf(message.ref) ? (
                  <strong>{recordOf(message.ref)?.title}: </strong>
                ) : null}
                {message.message}
              </li>
            ))}
          </ul>
        </Notice>
      )}
      <QualityMessages
        improvements={preview.improvements}
        titleOf={(ref) => recordOf(ref)?.title}
      />

      {duplicates.length > 0 && (
        <section className="stack" aria-labelledby="duplicates-heading">
          <h2 id="duplicates-heading">Potential duplicates</h2>
          <DuplicateReview
            mode="author"
            flags={duplicates}
            explanations={explanations}
            onExplanationChange={onExplanationChange}
            onUseExisting={onUseExisting}
            onRequestReactivation={onRequestReactivation}
            mainRef={mainRef}
            showErrors={showExplanationErrors}
          />
        </section>
      )}

      <OneDecisionNotice records={preview.records} />

      <section className="stack" aria-labelledby="records-heading">
        <h2 id="records-heading">
          {preview.records.length === 1
            ? 'The affected record'
            : `${preview.records.length} affected records, decided together`}
        </h2>
        <ProposalComparison
          records={preview.records}
          nameOf={nameOf}
          headingLevel={3}
          link={(record: ComparedRecord) =>
            record.action === 'edit' ||
            record.action === 'archive' ||
            record.action === 'reassign' ? (
              <Link to={recordPath(record.type, record.ref)}>Open the published record</Link>
            ) : null
          }
        />
      </section>

      {linked.length > 0 && (
        <section className="stack" aria-labelledby="linked-heading">
          <h2 id="linked-heading">Linked published records</h2>
          <p className="text-secondary">These stay unchanged. The proposal only links to them.</p>
          <ul className="linked-records">
            {linked.map(([id, record]) => (
              <li key={id} className="linked-chip">
                <span className="text-meta">{typeLabel(record.type)}</span>
                <Link to={recordPath(record.type, id)}>{record.name}</Link>
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  );
}
