import { useState, type ReactNode, type SubmitEvent } from 'react';
import type { MergeConflict, MergeResolution, ResolutionChoice } from '../../api';
import { Button, Notice, TextField } from '../../components';
import { fieldLabel } from '../../lib/records';
import { acceptsCorrection, describeItem, describeValue, type NameLookup } from './values';
import './ConflictResolver.css';

/** The stable element id of one conflict, so summaries can link to it. */
export function conflictId(prefix: string, conflict: Pick<MergeConflict, 'ref' | 'field' | 'item'>) {
  return `${prefix}-${conflict.ref}-${conflict.field ?? 'record'}-${conflict.item ?? ''}`.replace(
    /[^A-Za-z0-9_-]/g,
    '-',
  );
}

export function conflictKey(conflict: Pick<MergeConflict, 'ref' | 'field' | 'item'>): string {
  return `${conflict.ref}|${conflict.field ?? ''}|${conflict.item ?? ''}`;
}

const KIND_TEXT: Record<MergeConflict['kind'], string> = {
  both_changed: 'Changed on both sides',
  removed_and_changed: 'Removed on one side and changed on the other',
  order: 'Reordered differently',
  selection: 'Different choices',
  base_unavailable: 'The starting version is no longer available',
};

export interface ConflictLabels {
  /** The heading of the other side, for example "Published" or "Saved elsewhere". */
  current: string;
  /** The choice that keeps the other side, for example "Keep published". */
  keepCurrent: string;
  /** The heading of the author's side. */
  draft: string;
  /** The choice that keeps the author's value. */
  useDraft: string;
}

export const CATALOG_LABELS: ConflictLabels = {
  current: 'Published',
  keepCurrent: 'Keep published',
  draft: 'Your draft',
  useDraft: 'Use mine',
};

export const TAB_LABELS: ConflictLabels = {
  current: 'Saved elsewhere',
  keepCurrent: 'Keep the saved version',
  draft: 'In this tab',
  useDraft: 'Use mine',
};

export interface RecordName {
  title: string;
  typeLabel: string;
}

interface ConflictResolverProps {
  conflicts: readonly MergeConflict[];
  /** The affected record of each conflict. */
  recordOf: (ref: string) => RecordName | null;
  nameOf: NameLookup;
  labels: ConflictLabels;
  onApply: (resolutions: MergeResolution[]) => void;
  pending?: boolean;
  error?: string | null;
  idPrefix: string;
  applyLabel?: string;
}

interface Choice {
  choice: ResolutionChoice | null;
  correction: string;
}

/**
 * One decision per conflicting field or collection item: keep the other side, use the author's
 * value, or enter a correction where a typed value makes sense. Nothing applies until every
 * conflict has a decision.
 */
export function ConflictResolver({
  conflicts,
  recordOf,
  nameOf,
  labels,
  onApply,
  pending = false,
  error,
  idPrefix,
  applyLabel = 'Apply decisions',
}: ConflictResolverProps) {
  const [choices, setChoices] = useState<Record<string, Choice>>({});
  const [missing, setMissing] = useState(false);

  const choiceOf = (conflict: MergeConflict): Choice =>
    choices[conflictKey(conflict)] ?? { choice: null, correction: '' };
  const setChoice = (conflict: MergeConflict, change: Partial<Choice>) => {
    setMissing(false);
    setChoices((current) => ({
      ...current,
      [conflictKey(conflict)]: { ...choiceOf(conflict), ...change },
    }));
  };

  const complete = conflicts.every((conflict) => {
    const { choice, correction } = choiceOf(conflict);
    return choice !== null && (choice !== 'correction' || correction.trim() !== '');
  });

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!complete) {
      setMissing(true);
      const first = conflicts.find((conflict) => choiceOf(conflict).choice === null);
      if (first) document.getElementById(conflictId(idPrefix, first))?.focus();
      return;
    }
    onApply(
      conflicts.map((conflict) => {
        const { choice, correction } = choiceOf(conflict);
        const resolution: MergeResolution = {
          ref: conflict.ref,
          field: conflict.field ?? null,
          item: conflict.item ?? null,
          choice: choice ?? 'draft',
        };
        if (choice === 'correction') resolution.value = correction.trim();
        return resolution;
      }),
    );
  };

  return (
    <form className="conflict-resolver" onSubmit={submit} noValidate>
      <ol className="conflict-list">
        {conflicts.map((conflict) => {
          const id = conflictId(idPrefix, conflict);
          const record = recordOf(conflict.ref);
          const { choice, correction } = choiceOf(conflict);
          const item = describeItem(conflict.field, conflict.item, nameOf);
          const correctable = acceptsCorrection(conflict.field, conflict.item);
          const group = `${id}-choice`;
          return (
            <li key={id} id={id} tabIndex={-1} className="conflict">
              <div className="conflict-heading">
                <strong>
                  {record ? `${record.title} · ` : ''}
                  {conflict.field ? fieldLabel(conflict.field) : 'Whole record'}
                  {item ? ` · ${item}` : ''}
                </strong>
                <span className="text-meta">
                  {record?.typeLabel ? `${record.typeLabel} · ` : ''}
                  {KIND_TEXT[conflict.kind]}
                </span>
              </div>
              <dl className="conflict-values">
                <div>
                  <dt>{labels.current}</dt>
                  <dd>{describeValue(conflict.field, conflict.current, nameOf) || <span className="text-muted">No value</span>}</dd>
                </div>
                <div>
                  <dt>{labels.draft}</dt>
                  <dd>{describeValue(conflict.field, conflict.draft, nameOf) || <span className="text-muted">No value</span>}</dd>
                </div>
              </dl>
              <fieldset className="conflict-choices">
                <legend className="visually-hidden">
                  Decision for {conflict.field ? fieldLabel(conflict.field) : 'the record'}
                  {record ? ` of ${record.title}` : ''}
                </legend>
                <label className="conflict-choice">
                  <input
                    type="radio"
                    name={group}
                    checked={choice === 'current'}
                    onChange={() => setChoice(conflict, { choice: 'current' })}
                  />
                  {labels.keepCurrent}
                </label>
                <label className="conflict-choice">
                  <input
                    type="radio"
                    name={group}
                    checked={choice === 'draft'}
                    onChange={() => setChoice(conflict, { choice: 'draft' })}
                  />
                  {labels.useDraft}
                </label>
                {correctable && (
                  <label className="conflict-choice">
                    <input
                      type="radio"
                      name={group}
                      checked={choice === 'correction'}
                      onChange={() => setChoice(conflict, { choice: 'correction' })}
                    />
                    Enter a correction
                  </label>
                )}
              </fieldset>
              {choice === 'correction' && (
                <TextField
                  id={`${id}-correction`}
                  label="Correction"
                  value={correction}
                  onChange={(event) => setChoice(conflict, { correction: event.target.value })}
                  error={missing && !correction.trim() ? 'Enter the corrected value.' : undefined}
                />
              )}
              {missing && choice === null && (
                <p className="field-error">Choose which value to keep.</p>
              )}
            </li>
          );
        })}
      </ol>
      {error && <Notice tone="danger">{error}</Notice>}
      <div>
        <Button type="submit" variant="primary" loading={pending}>
          {applyLabel}
        </Button>
      </div>
    </form>
  );
}

interface ConflictSummaryProps {
  conflicts: readonly MergeConflict[];
  recordOf: (ref: string) => RecordName | null;
  /** Renders the link to one conflict. */
  linkTo: (conflict: MergeConflict, text: string) => ReactNode;
  nameOf: NameLookup;
}

/** A short list of open conflicts with a link to each, for the preview and the editor. */
export function ConflictSummary({ conflicts, recordOf, linkTo, nameOf }: ConflictSummaryProps) {
  return (
    <ul className="message-list">
      {conflicts.map((conflict) => {
        const record = recordOf(conflict.ref);
        const item = describeItem(conflict.field, conflict.item, nameOf);
        const text = `${record ? `${record.title}: ` : ''}${conflict.field ? fieldLabel(conflict.field) : 'whole record'}${item ? ` (${item})` : ''}`;
        return <li key={conflictKey(conflict)}>{linkTo(conflict, text)}</li>;
      })}
    </ul>
  );
}
