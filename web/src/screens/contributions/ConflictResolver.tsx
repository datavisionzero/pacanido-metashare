import { useState, type KeyboardEvent, type ReactNode } from 'react';
import {
  MAX_VIDEO_IMAGES,
  type MergeConflict,
  type MergeResolution,
  type ResolutionChoice,
} from '../../api';
import { ArtworkImage, Button, Notice, TextField } from '../../components';
import { fieldLabel } from '../../lib/records';
import { acceptsCorrection, describeItem, describeValue, type NameLookup } from './values';
import { conflictId, conflictKey, type ConflictLabels } from './conflicts';
import './ConflictResolver.css';

const KIND_TEXT: Record<MergeConflict['kind'], string> = {
  both_changed: 'Changed on both sides',
  removed_and_changed: 'Removed on one side and changed on the other',
  order: 'Reordered differently',
  selection: 'Different choices',
  base_unavailable: 'The starting version is no longer available',
  limit: `More than ${MAX_VIDEO_IMAGES.toString()} images together`,
};

function idsOf(value: unknown): string[] {
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === 'string')
    : [];
}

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
  /** Conflicts that only keeping the other side resolves, such as a correction of a version removed meanwhile. */
  currentOnly?: (conflict: MergeConflict) => boolean;
}

interface Choice {
  choice: ResolutionChoice | null;
  correction: string;
  /** The images to keep, for a gallery over the limit. */
  keep?: string[];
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
  currentOnly = () => false,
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

  const keepOf = (conflict: MergeConflict): string[] =>
    choiceOf(conflict).keep ?? idsOf(conflict.draft).slice(0, MAX_VIDEO_IMAGES);
  const complete = conflicts.every((conflict) => {
    const { choice, correction } = choiceOf(conflict);
    if (choice === null) return false;
    if (choice !== 'correction') return true;
    if (conflict.kind === 'limit') {
      const kept = keepOf(conflict).length;
      return kept > 0 && kept <= MAX_VIDEO_IMAGES;
    }
    return correction.trim() !== '';
  });

  const apply = () => {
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
        if (choice === 'correction') {
          resolution.value = conflict.kind === 'limit' ? keepOf(conflict) : correction.trim();
        }
        return resolution;
      }),
    );
  };

  return (
    // Not a form: the resolver sits inside the editor's form, and forms cannot nest.
    <div
      className="conflict-resolver"
      onKeyDown={(event: KeyboardEvent<HTMLDivElement>) => {
        if (event.key === 'Enter' && event.target instanceof HTMLInputElement) {
          event.preventDefault();
          apply();
        }
      }}
    >
      <ol className="conflict-list">
        {conflicts.map((conflict) => {
          const id = conflictId(idPrefix, conflict);
          const record = recordOf(conflict.ref);
          const { choice, correction } = choiceOf(conflict);
          const item = describeItem(conflict.field, conflict.item, nameOf);
          const limit = conflict.kind === 'limit';
          const correctable = limit || acceptsCorrection(conflict.field, conflict.item);
          const group = `${id}-choice`;
          const combined = limit ? idsOf(conflict.draft) : [];
          const published = new Set(limit ? idsOf(conflict.current) : []);
          const kept = limit ? keepOf(conflict) : [];
          return (
            <li key={id} id={id} tabIndex={-1} className="conflict">
              <div className="conflict-heading">
                <strong>
                  {record ? `${record.title} · ` : ''}
                  {conflict.field ? fieldLabel(conflict.field) : 'Whole record'}
                  {item && !limit ? ` · ${item}` : ''}
                </strong>
                <span className="text-meta">
                  {record?.typeLabel ? `${record.typeLabel} · ` : ''}
                  {KIND_TEXT[conflict.kind]}
                </span>
              </div>
              {limit ? (
                <p className="text-secondary">
                  Your images and the images added meanwhile come to {combined.length.toString()},
                  but a video holds at most {MAX_VIDEO_IMAGES.toString()}. The published gallery has{' '}
                  {published.size.toString()}. Choose which images to keep.
                </p>
              ) : (
                <dl className="conflict-values">
                  <div>
                    <dt>{labels.current}</dt>
                    <dd>
                      {describeValue(conflict.field, conflict.current, nameOf) || (
                        <span className="text-muted">No value</span>
                      )}
                    </dd>
                  </div>
                  <div>
                    <dt>{labels.draft}</dt>
                    <dd>
                      {describeValue(conflict.field, conflict.draft, nameOf) || (
                        <span className="text-muted">No value</span>
                      )}
                    </dd>
                  </div>
                </dl>
              )}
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
                  {limit ? 'Keep the published gallery' : labels.keepCurrent}
                </label>
                {!currentOnly(conflict) && !limit && (
                  <label className="conflict-choice">
                    <input
                      type="radio"
                      name={group}
                      checked={choice === 'draft'}
                      onChange={() => setChoice(conflict, { choice: 'draft' })}
                    />
                    {labels.useDraft}
                  </label>
                )}
                {correctable && (
                  <label className="conflict-choice">
                    <input
                      type="radio"
                      name={group}
                      checked={choice === 'correction'}
                      onChange={() => setChoice(conflict, { choice: 'correction' })}
                    />
                    {limit ? 'Choose the images to keep' : 'Enter a correction'}
                  </label>
                )}
              </fieldset>
              {currentOnly(conflict) && (
                <p className="text-secondary">
                  This file version was removed from the video, so it can no longer be corrected.
                  Keeping the published state drops your correction.
                </p>
              )}
              {limit && choice === 'correction' && (
                <fieldset className="conflict-keep">
                  <legend>
                    {kept.length.toString()} of {MAX_VIDEO_IMAGES.toString()} images chosen
                  </legend>
                  <ul className="conflict-keep-grid">
                    {combined.map((imageId, index) => {
                      const position = (index + 1).toString();
                      const checked = kept.includes(imageId);
                      return (
                        <li key={imageId}>
                          <label className="conflict-keep-image">
                            <input
                              type="checkbox"
                              checked={checked}
                              disabled={!checked && kept.length >= MAX_VIDEO_IMAGES}
                              onChange={() =>
                                setChoice(conflict, {
                                  keep: checked
                                    ? kept.filter((entry) => entry !== imageId)
                                    : combined.filter(
                                        (entry) => entry === imageId || kept.includes(entry),
                                      ),
                                })
                              }
                            />
                            <ArtworkImage id={imageId} alt="" />
                            <span>
                              Image {position}
                              <span className="text-meta">
                                {' '}
                                · {published.has(imageId) ? 'published' : 'yours'}
                              </span>
                            </span>
                          </label>
                        </li>
                      );
                    })}
                  </ul>
                  {missing && kept.length === 0 && (
                    <p className="field-error">Choose at least one image to keep.</p>
                  )}
                </fieldset>
              )}
              {choice === 'correction' && !limit && (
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
        <Button type="button" variant="primary" loading={pending} onClick={apply}>
          {applyLabel}
        </Button>
      </div>
    </div>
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
        const item =
          conflict.kind === 'limit'
            ? 'too many images'
            : describeItem(conflict.field, conflict.item, nameOf);
        const text = `${record ? `${record.title}: ` : ''}${conflict.field ? fieldLabel(conflict.field) : 'whole record'}${item ? ` (${item})` : ''}`;
        return <li key={conflictKey(conflict)}>{linkTo(conflict, text)}</li>;
      })}
    </ul>
  );
}
