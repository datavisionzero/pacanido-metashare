import { Link } from 'react-router';
import { ExternalLink } from 'lucide-react';
import type { DuplicateFlag, DuplicateMatch } from '../../api';
import { Badge, Button, TextArea } from '../../components';
import { recordPath, reviewPath, typeLabel } from '../../lib/records';
import { EXPLANATION_MAX } from '../../lib/recordSchema';
import './DuplicateReview.css';

const STRENGTH: Record<DuplicateMatch['strength'], string> = {
  exact: 'Same name',
  normalized: 'Same name, different spelling',
  similar: 'Similar name',
};

export function duplicateId(ref: string): string {
  return `duplicate-${ref}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

export function explanationId(ref: string): string {
  return `explanation-${ref}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

/** Characters as the server counts them, after trimming surrounding whitespace. */
export function explanationLength(text: string): number {
  return [...text.trim()].length;
}

/** The explanation problem of one flag, or null when nothing is missing. */
export function explanationProblem(flag: DuplicateFlag, text: string | undefined): string | null {
  if (!flag.explanationRequired) return null;
  const value = text ?? '';
  if (!value.trim()) return 'Explain why this record is distinct, or use the existing record.';
  if (explanationLength(value) > EXPLANATION_MAX) {
    return `Use at most ${EXPLANATION_MAX.toLocaleString('en-US')} characters.`;
  }
  return null;
}

interface AuthorProps {
  mode: 'author';
  flags: readonly DuplicateFlag[];
  explanations: Readonly<Record<string, string>>;
  onExplanationChange: (ref: string, text: string) => void;
  /** Links the existing record in place of the new one. Absent for the main record. */
  onUseExisting?: (ref: string, recordId: string, name: string) => void;
  /** The record the editor was opened for, which cannot be replaced by another record. */
  mainRef?: string;
  /** Show missing explanations as errors, after the member tried to continue. */
  showErrors: boolean;
}

interface ReviewerProps {
  mode: 'reviewer';
  flags: readonly DuplicateFlag[];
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
              <ul className="duplicate-matches" aria-label={`Published records like ${flag.proposedName}`}>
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
                      <span className="duplicate-actions">
                        {author.onUseExisting && flag.ref !== author.mainRef && (
                          <Button
                            size="small"
                            variant="secondary"
                            onClick={() =>
                              author.onUseExisting?.(flag.ref, match.recordId!, match.name ?? '')
                            }
                          >
                            Link to it instead
                          </Button>
                        )}
                        <Link to={`${recordPath(flag.type, match.recordId)}/edit`} className="small-link">
                          Edit it instead
                        </Link>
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
