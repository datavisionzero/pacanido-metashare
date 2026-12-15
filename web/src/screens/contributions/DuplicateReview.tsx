import type { ReactNode } from 'react';
import { Link } from 'react-router';
import { ExternalLink } from 'lucide-react';
import type { DuplicateFlag, DuplicateMatch } from '../../api';
import { Badge, Button, TextArea } from '../../components';
import { recordPath, reviewPath, typeLabel } from '../../lib/records';
import { archivePath } from '../archive/archiveLabels';
import { EXPLANATION_MAX } from '../../lib/recordSchema';
import { duplicateId, explanationId, explanationLength, explanationProblem } from './duplicates';
import './DuplicateReview.css';

const STRENGTH: Record<DuplicateMatch['strength'], string> = {
  exact: 'Same name',
  normalized: 'Same name, different spelling',
  similar: 'Similar name',
};

interface AuthorProps {
  mode: 'author';
  flags: readonly DuplicateFlag[];
  explanations: Readonly<Record<string, string>>;
  onExplanationChange: (ref: string, text: string) => void;
  /** Links the existing record in place of the new one. Absent for the main record. */
  onUseExisting?: (ref: string, recordId: string, name: string) => void;
  /** The record the editor was opened for, which cannot be replaced by another record. */
  mainRef?: string;
  /** Replaces the new record with the reactivation of the archived record it duplicates. */
  onRequestReactivation?: (ref: string, recordId: string) => void;
  /** Show missing explanations as errors, after the member tried to continue. */
  showErrors: boolean;
}

interface ReviewerProps {
  mode: 'reviewer';
  flags: readonly DuplicateFlag[];
  /** A link to merge a published duplicate once both records are published, for example after approval. */
  mergeLink?: (flag: DuplicateFlag, match: DuplicateMatch) => ReactNode;
}

function MatchActions({
  author,
  flag,
  recordId,
  name,
}: {
  author: AuthorProps;
  flag: DuplicateFlag;
  recordId: string;
  name: string;
}) {
  const { onUseExisting } = author;
  return (
    <span className="duplicate-actions">
      {onUseExisting && flag.ref !== author.mainRef && (
        <Button
          size="small"
          variant="secondary"
          onClick={() => onUseExisting(flag.ref, recordId, name)}
        >
          Link to it instead
        </Button>
      )}
      <Link to={`${recordPath(flag.type, recordId)}/edit`} className="small-link">
        Edit it instead
      </Link>
    </span>
  );
}

/**
 * Potential duplicates of new records. The author sees the published matches they may inspect,
 * can link one instead, edit it instead, or explain why the new record is distinct. Another
 * member's pending work shows only the conflict and the next step. Reviewers see each explanation
 * beside the matches.
 */
export function DuplicateReview(props: AuthorProps | ReviewerProps) {
  const { flags } = props;
  return (
    <div className="duplicates">
      {flags.map((flag) => {
        const singular = typeLabel(flag.type).toLowerCase();
        const published = flag.matches.filter((match) => match.kind === 'published_record');
        const pending = flag.matches.filter((match) => match.kind === 'pending_submission');
        const archived = flag.matches.filter((match) => match.kind === 'archived_record');
        const author = props.mode === 'author' ? props : null;
        const text = author ? (author.explanations[flag.ref] ?? '') : (flag.explanation ?? '');
        const problem = author?.showErrors ? explanationProblem(flag, text) : null;
        return (
          <section
            key={flag.ref}
            id={duplicateId(flag.ref)}
            className="duplicate"
            aria-labelledby={`${duplicateId(flag.ref)}-h`}
            tabIndex={-1}
          >
            <div className="duplicate-heading">
              <h3 id={`${duplicateId(flag.ref)}-h`}>
                {props.mode === 'author'
                  ? `“${flag.proposedName}” may already exist`
                  : `“${flag.proposedName}” may be a duplicate`}
              </h3>
              <Badge tone="warning">Potential duplicate</Badge>
              <span className="text-meta">New {singular}</span>
            </div>
            {published.length > 0 && (
              <ul
                className="duplicate-matches"
                aria-label={`Published records like ${flag.proposedName}`}
              >
                {published.map((match) => (
                  <li key={match.recordId} className="duplicate-match">
                    <span className="duplicate-match-name">
                      <Link
                        to={recordPath(flag.type, match.recordId ?? '')}
                        target="_blank"
                        rel="noopener"
                      >
                        {match.name}
                        <ExternalLink aria-hidden="true" className="inline-icon" />
                      </Link>
                      <span className="text-meta">
                        {STRENGTH[match.strength]}
                        {match.matchedName && match.matchedName !== match.name
                          ? ` · matches “${match.matchedName}”`
                          : ''}
                      </span>
                    </span>
                    {author && match.recordId && (
                      <MatchActions
                        author={author}
                        flag={flag}
                        recordId={match.recordId}
                        name={match.name ?? ''}
                      />
                    )}
                    {props.mode === 'reviewer' && props.mergeLink?.(flag, match)}
                  </li>
                ))}
              </ul>
            )}
            {archived.length > 0 && (
              <ul
                className="duplicate-matches"
                aria-label={`Archived records like ${flag.proposedName}`}
              >
                {archived.map((match) => (
                  <li key={match.recordId} className="duplicate-match">
                    <span className="duplicate-match-name">
                      <span>
                        {props.mode === 'reviewer' && match.recordId ? (
                          <Link to={archivePath(match.recordId)} target="_blank" rel="noopener">
                            {match.name}
                          </Link>
                        ) : (
                          <strong>{match.name}</strong>
                        )}{' '}
                        <Badge tone="danger">Archived</Badge>
                      </span>
                      <span className="text-meta">
                        {STRENGTH[match.strength]} · ID {match.recordId}
                        {match.requiresOshash === true && ' · reactivation needs a new OSHash'}
                      </span>
                    </span>
                    {author?.onRequestReactivation && match.recordId && (
                      <span className="duplicate-actions">
                        <Button
                          size="small"
                          variant="secondary"
                          onClick={() =>
                            author.onRequestReactivation?.(flag.ref, match.recordId ?? '')
                          }
                        >
                          Request reactivation instead
                        </Button>
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {pending.length > 0 && (
              <ul className="duplicate-matches">
                {pending.map((match, index) => (
                  <li key={`pending-${index}`} className="duplicate-match">
                    {props.mode === 'reviewer' && match.submissionId ? (
                      <span>
                        A pending submission proposes a similar {singular}.{' '}
                        <Link to={reviewPath(match.submissionId)}>Open that submission</Link>
                      </span>
                    ) : (
                      <span>
                        Another member’s pending submission proposes a similar {singular}. Next
                        step: try again after it has been reviewed, then link to it if it fits.
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {author && flag.explanationRequired && (
              <TextArea
                id={explanationId(flag.ref)}
                label={`Why is this a different ${singular}?`}
                hint={`Required for a new record like a published one. Reviewers see it next to the matches. ${explanationLength(text).toLocaleString('en-US')} of ${EXPLANATION_MAX.toLocaleString('en-US')} characters.`}
                rows={3}
                value={text}
                error={problem ?? undefined}
                onChange={(event) => author.onExplanationChange(flag.ref, event.target.value)}
              />
            )}
            {props.mode === 'reviewer' && flag.explanationRequired && (
              <div className="duplicate-explanation">
                <p className="text-meta">The author’s explanation</p>
                <p>{flag.explanation || <span className="text-muted">No explanation.</span>}</p>
              </div>
            )}
          </section>
        );
      })}
    </div>
  );
}
