import { useState, type SubmitEvent } from 'react';
import {
  isApiError,
  useArchivedCorrection,
  useCorrectArchived,
  type ArchivedCorrectionField,
  type ClaimHolder,
  type RecordType,
} from '../../api';
import {
  Button,
  Checkbox,
  Dialog,
  LoadingState,
  Notice,
  ServiceFailureState,
  TextArea,
  TextField,
  useToast,
} from '../../components';
import { fieldLabel } from '../../lib/records';
import { fieldSpec } from '../../lib/recordSchema';
import { ClaimHolderNote } from '../contributions/ClaimHolder';
import { reasonProblem } from './archiveLabels';

// Archived corrections (decision records 0015 and 0019): a Moderator or Administrator corrects an archived record's
// external ID or removes obsolete profile values without reactivating it. A direct moderation action with a reason.

interface Choice {
  remove: boolean;
  /** The typed external ID, for fields that take a new value. */
  value: string;
}

/** The visible name of a profile value: its profile label, the source system for an external ID, or the field. */
export function correctionFieldLabel(type: RecordType, field: ArchivedCorrectionField): string {
  if (field.label) return field.label;
  if (field.kind === 'externalid' && field.system) return `${field.system} ID`;
  return fieldSpec(type, field.field)?.label ?? fieldLabel(field.field);
}

function textOf(value: unknown): string {
  if (value === null || value === undefined) return '';
  if (typeof value === 'string') return value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return JSON.stringify(value);
}

/** What the member chose for each field, as the request's `fields`: a new ID or null to remove the value. */
export function correctionChanges(
  fields: readonly ArchivedCorrectionField[],
  choices: Readonly<Record<string, Choice>>,
): Record<string, string | null> {
  const changes: Record<string, string | null> = {};
  for (const field of fields) {
    const choice = choices[field.field];
    if (!choice) continue;
    const held = field.value !== null && field.value !== undefined;
    if (choice.remove) {
      if (held) changes[field.field] = null;
      continue;
    }
    if (field.correction === 'set_or_remove' && choice.value !== textOf(field.value)) {
      // External IDs are never trimmed; the server refuses a blank one beside the field.
      changes[field.field] = choice.value;
    }
  }
  return changes;
}

function inputId(field: string): string {
  return `archived-correction-${field}`;
}

/**
 * Correct an archived record's profile values: set a new external ID or remove values, with a required reason. The
 * archival, its reason, and a video's reserved OSHashes stay as they are.
 */
export function ArchivedCorrectionDialog({
  recordId,
  type,
  title,
  open,
  onClose,
}: {
  recordId: string;
  type: RecordType;
  title: string;
  open: boolean;
  onClose: () => void;
}) {
  const view = useArchivedCorrection(recordId, open);
  const correct = useCorrectArchived(recordId);
  const toast = useToast();
  const [choices, setChoices] = useState<Record<string, Choice>>({});
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [holder, setHolder] = useState<{ field: string; holder: ClaimHolder } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  const fields = view.data?.fields ?? [];
  const choiceOf = (field: ArchivedCorrectionField): Choice =>
    choices[field.field] ?? { remove: false, value: textOf(field.value) };
  const setChoice = (field: ArchivedCorrectionField, change: Partial<Choice>) => {
    setChoices((current) => ({ ...current, [field.field]: { ...choiceOf(field), ...change } }));
    setFieldErrors((current) => {
      const next = { ...current };
      delete next[field.field];
      return next;
    });
    if (holder?.field === field.field) setHolder(null);
    setProblem(null);
  };

  const close = () => {
    correct.reset();
    setChoices({});
    setReason('');
    setReasonError(null);
    setFieldErrors({});
    setHolder(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!view.data) return;
    const changes = correctionChanges(fields, choices);
    if (Object.keys(changes).length === 0) {
      setProblem('Change an external ID or select a value to remove.');
      return;
    }
    const found = reasonProblem(reason, 'Explain why the archived record is corrected.');
    setReasonError(found);
    if (found) {
      document.getElementById('archived-correction-reason')?.focus();
      return;
    }
    setProblem(null);
    correct.mutate(
      { reason: reason.trim(), revision: view.data.revision, fields: changes },
      {
        onSuccess: (result) => {
          toast.show({
            message:
              result.changed.length === 1
                ? 'The archived record was corrected. It stays archived.'
                : `${result.changed.length} values of the archived record were corrected. It stays archived.`,
          });
          close();
        },
        onError: (failure) => {
          if (!isApiError(failure)) {
            setProblem('The correction was not saved.');
            return;
          }
          const field = failure.detail('field');
          if (
            (failure.code === 'external_id_taken' || failure.code === 'external_id_pending') &&
            field
          ) {
            setFieldErrors({ [field]: failure.message });
            const found = failure.details.holder as ClaimHolder | undefined;
            if (found && typeof found === 'object') setHolder({ field, holder: found });
            document.getElementById(inputId(field))?.focus();
            return;
          }
          const byField: Record<string, string> = {};
          for (const entry of failure.fields) {
            if (entry.field === 'reason') setReasonError(entry.message);
            else if (entry.field.startsWith('fields.')) {
              byField[entry.field.slice('fields.'.length)] ??= entry.message;
            }
          }
          if (Object.keys(byField).length > 0) {
            setFieldErrors(byField);
            return;
          }
          if (failure.fields.some((entry) => entry.field === 'reason')) return;
          setProblem(failure.message);
          if (failure.code === 'record_changed') void view.refetch();
        },
      },
    );
  };

  let body;
  if (view.isPending) body = <LoadingState label="Loading the profile values" rows={2} />;
  else if (view.isError)
    body = (
      <ServiceFailureState
        compact
        error={view.error}
        onRetry={() => void view.refetch()}
        retrying={view.isFetching}
      />
    );
  else if (fields.length === 0)
    body = (
      <p className="text-secondary">
        This record holds no profile values, and the profile maps no external ID for it.
      </p>
    );
  else
    body = (
      <form className="stack" noValidate onSubmit={submit}>
        {view.data.locked && (
          <Notice tone="warning" title="An open submission holds this record">
            A reactivation request or another submission includes it. Correct it after that
            decision.
          </Notice>
        )}
        <ul className="archived-correction-fields">
          {fields.map((field) => {
            const label = correctionFieldLabel(type, field);
            const choice = choiceOf(field);
            const held = field.value !== null && field.value !== undefined;
            const error = fieldErrors[field.field];
            return (
              <li key={field.field} className="archived-correction-field">
                {field.correction === 'set_or_remove' ? (
                  <TextField
                    id={inputId(field.field)}
                    label={label}
                    hint={
                      field.enabled
                        ? 'Enter the corrected ID exactly; leading zeros and letter case count.'
                        : 'This field is not enabled in the active profile.'
                    }
                    value={choice.value}
                    disabled={choice.remove || view.data.locked}
                    onChange={(event) => setChoice(field, { value: event.target.value })}
                    error={error}
                    autoComplete="off"
                    spellCheck={false}
                  />
                ) : (
                  <div className="stack">
                    <span className="field-label">{label}</span>
                    <span>{textOf(field.value)}</span>
                    {error && (
                      <p className="field-error" id={inputId(field.field)}>
                        {error}
                      </p>
                    )}
                  </div>
                )}
                {holder?.field === field.field && <ClaimHolderNote holder={holder.holder} />}
                {held && (
                  <Checkbox
                    label={`Remove the ${label}`}
                    checked={choice.remove}
                    disabled={view.data.locked}
                    onChange={(event) => setChoice(field, { remove: event.target.checked })}
                    description={
                      field.correction === 'remove'
                        ? 'Values other than external IDs can only be removed from an archived record.'
                        : undefined
                    }
                  />
                )}
              </li>
            );
          })}
        </ul>
        <TextArea
          id="archived-correction-reason"
          label="Reason"
          hint="Recorded in the history and the audit log."
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setReasonError(null);
          }}
          error={reasonError ?? undefined}
        />
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={correct.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            variant="primary"
            loading={correct.isPending}
            disabled={view.data.locked}
          >
            Save correction
          </Button>
        </div>
      </form>
    );

  return (
    <Dialog
      open={open}
      onClose={close}
      dismissible={!correct.isPending}
      title={`Correct profile values of “${title}”`}
      description={
        <p>
          The record stays archived. Its archival reason and date and any reserved OSHashes stay as
          they are. Other changes need a reactivation.
        </p>
      }
    >
      {body}
    </Dialog>
  );
}
