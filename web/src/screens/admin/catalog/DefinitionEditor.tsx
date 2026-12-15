import { useState, type ReactNode } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import type { ProfileSlot, RecordType } from '../../../api';
import { Badge, Button, IconButton, Tabs } from '../../../components';
import { RECORD_TYPES, STANDARD_LABELS } from '../../../lib/profileForms';
import { typeLabel } from '../../../lib/records';
import {
  SLOT_GROUPS,
  codeRowError,
  isSlotEnabled,
  newCodeRow,
  slotGroup,
  slotName,
  typeOfPath,
  type CodeRow,
  type ProfileForm,
} from './profileModel';

export interface DefinitionEditorProps {
  form: ProfileForm;
  slots: readonly ProfileSlot[];
  onChange: (update: (form: ProfileForm) => ProfileForm) => void;
  /** Field errors by path, from the draft, the preview, a refused publication, and local checks. */
  errors: Record<string, string>;
  readOnly: boolean;
}

function inputId(prefix: string, key: string): string {
  return `${prefix}-${key}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

/**
 * The definition grouped by record type: labels of standard fields and credit roles, source systems of external ID
 * slots, custom slots, and code tables. Every input shows the server's message for its path.
 */
export function DefinitionEditor({
  form,
  slots,
  onChange,
  errors,
  readOnly,
}: DefinitionEditorProps) {
  const [type, setType] = useState<RecordType>('video');
  const typesWithErrors = new Set(
    Object.keys(errors)
      .map((path) => typeOfPath(path, slots))
      .filter(Boolean),
  );
  const tabs = RECORD_TYPES.map((recordType) => {
    const enabled = slots.filter(
      (slot) => slot.recordType === recordType && isSlotEnabled(form, slot),
    ).length;
    return {
      id: recordType,
      label: (
        <>
          {typeLabel(recordType)}
          {typesWithErrors.has(recordType) && (
            <span className="profile-tab-problem" aria-label="has problems">
              {' '}
              !
            </span>
          )}
        </>
      ),
      count: enabled > 0 ? enabled : undefined,
    };
  });
  const ofType = slots.filter((slot) => slot.recordType === type);

  return (
    <div className="definition-editor">
      <Tabs
        label="Record types"
        idPrefix="profile-type"
        tabs={tabs}
        value={type}
        onChange={setType}
      />
      <div
        role="tabpanel"
        id={`profile-type-panel-${type}`}
        aria-labelledby={`profile-type-tab-${type}`}
        className="definition-panel"
      >
        {SLOT_GROUPS.map((group) => {
          const entries = ofType.filter((slot) => slotGroup(slot) === group.id);
          if (entries.length === 0) return null;
          return (
            <section
              key={group.id}
              className="slot-group"
              aria-labelledby={`slot-group-${group.id}`}
            >
              <div className="slot-group-heading">
                <h3 id={`slot-group-${group.id}`}>{group.title}</h3>
                <p className="text-meta">{group.hint}</p>
              </div>
              <SlotRows
                key={`${type}-${group.id}`}
                entries={entries}
                collapsible={COLLAPSIBLE.has(group.id)}
                render={(slot) => (
                  <SlotRow
                    key={slot.key}
                    slot={slot}
                    form={form}
                    onChange={onChange}
                    errors={errors}
                    readOnly={readOnly}
                  />
                )}
                inUse={(slot) =>
                  isSlotEnabled(form, slot) ||
                  form.codes[slot.key] !== undefined ||
                  Object.keys(errors).some((path) => path.includes(`.${slot.key}`))
                }
              />
            </section>
          );
        })}
        {ofType.length === 0 && (
          <p className="text-secondary">This record type has no fields a profile can change.</p>
        )}
      </div>
    </div>
  );
}

/** Groups with many interchangeable slots: unused ones beyond the first fold away. */
const COLLAPSIBLE = new Set(['external', 'integer', 'string', 'boolean']);

function SlotRows({
  entries,
  collapsible,
  render,
  inUse,
}: {
  entries: readonly ProfileSlot[];
  collapsible: boolean;
  render: (slot: ProfileSlot) => ReactNode;
  inUse: (slot: ProfileSlot) => boolean;
}) {
  // Decided once per visit of the tab, so a slot never moves while the Administrator types into it.
  const [visible] = useState(() => {
    const keys = new Set(entries.filter(inUse).map((slot) => slot.key));
    const first = entries.find((slot) => !keys.has(slot.key));
    if (first) keys.add(first.key);
    return keys;
  });
  if (!collapsible) return <div className="slot-rows">{entries.map(render)}</div>;
  const rest = entries.filter((slot) => !visible.has(slot.key));
  return (
    <div className="slot-rows">
      {entries.filter((slot) => visible.has(slot.key)).map(render)}
      {rest.length > 0 && (
        <details className="slot-more">
          <summary>
            {rest.length} more free {rest.length === 1 ? 'slot' : 'slots'}
          </summary>
          <div className="slot-rows">{rest.map(render)}</div>
        </details>
      )}
    </div>
  );
}

interface SlotRowProps {
  slot: ProfileSlot;
  form: ProfileForm;
  onChange: (update: (form: ProfileForm) => ProfileForm) => void;
  errors: Record<string, string>;
  readOnly: boolean;
}

function setEntry(record: Record<string, string>, key: string, value: string) {
  const others = Object.fromEntries(Object.entries(record).filter(([entry]) => entry !== key));
  return value === '' ? others : { ...others, [key]: value };
}

function SlotRow({ slot, form, onChange, errors, readOnly }: SlotRowProps) {
  const group = slotGroup(slot);
  const name = slotName(slot);
  const enabled = isSlotEnabled(form, slot);
  const labelPath = `definition.labels.${slot.key}`;
  const systemPath = `definition.externalIds.${slot.key}`;
  const codesPath = `definition.codes.${slot.key}`;
  const rows = form.codes[slot.key];
  const canHaveCodes = group === 'coded' || group === 'integer';
  const setCodes = (update: (rows: CodeRow[]) => CodeRow[] | null) =>
    onChange((current) => {
      const next = update(current.codes[slot.key] ?? []);
      const others = Object.fromEntries(
        Object.entries(current.codes).filter(([key]) => key !== slot.key),
      );
      return { ...current, codes: next === null ? others : { ...others, [slot.key]: next } };
    });

  const isExternal = group === 'external';
  const id = inputId(isExternal ? 'system' : 'label', slot.key);
  const error = isExternal ? errors[systemPath] : errors[labelPath];
  const value = isExternal ? (form.externalIds[slot.key] ?? '') : (form.labels[slot.key] ?? '');
  const placeholder = isExternal
    ? 'Not used'
    : group === 'standard' || group === 'credits'
      ? (STANDARD_LABELS[slot.key] ?? name)
      : group === 'coded'
        ? name
        : 'Not used';

  return (
    <div className={['slot-row', error && 'slot-row-invalid'].filter(Boolean).join(' ')}>
      <div className="slot-row-main">
        <label className="slot-name" htmlFor={id}>
          {name}
          <span className="visually-hidden">{isExternal ? ' source system' : ' label'}</span>
        </label>
        <input
          id={id}
          className="input slot-input"
          value={value}
          placeholder={placeholder}
          disabled={readOnly}
          autoComplete="off"
          aria-invalid={error ? true : undefined}
          aria-describedby={error ? `${id}-error` : undefined}
          onChange={(event) => {
            const text = event.target.value;
            onChange((current) =>
              isExternal
                ? { ...current, externalIds: setEntry(current.externalIds, slot.key, text) }
                : { ...current, labels: setEntry(current.labels, slot.key, text) },
            );
          }}
        />
        <span className="slot-state">
          {group !== 'standard' && group !== 'credits' && (
            <Badge tone={enabled ? 'success' : 'neutral'}>{enabled ? 'In use' : 'Off'}</Badge>
          )}
        </span>
      </div>
      {error && (
        <p className="field-error" id={`${id}-error`}>
          {error}
        </p>
      )}
      {canHaveCodes && (
        <CodeTable
          slotKey={slot.key}
          name={name}
          rows={rows}
          tableError={errors[codesPath]}
          errors={errors}
          readOnly={readOnly}
          optional={group === 'integer'}
          onChange={setCodes}
        />
      )}
    </div>
  );
}

interface CodeTableProps {
  slotKey: string;
  name: string;
  rows: CodeRow[] | undefined;
  tableError?: string | undefined;
  errors: Record<string, string>;
  readOnly: boolean;
  /** Custom numbers work without a code table; coded fields need one. */
  optional: boolean;
  onChange: (update: (rows: CodeRow[]) => CodeRow[] | null) => void;
}

function nextCodeValue(rows: readonly CodeRow[]): string {
  const numbers = rows.map((row) => Number(row.value)).filter(Number.isInteger);
  return String(numbers.length > 0 ? Math.max(...numbers) + 1 : 1);
}

function CodeTable({
  slotKey,
  name,
  rows,
  tableError,
  errors,
  readOnly,
  optional,
  onChange,
}: CodeTableProps) {
  if (!rows) {
    if (readOnly) return null;
    return (
      <div className="code-table-start">
        <Button
          size="small"
          variant="quiet"
          icon={<Plus />}
          onClick={() => onChange(() => [newCodeRow('1')])}
        >
          {optional ? `Add a code table to ${name}` : `Add codes for ${name}`}
        </Button>
        {tableError && <p className="field-error">{tableError}</p>}
      </div>
    );
  }
  const update = (key: number, patch: Partial<CodeRow>) =>
    onChange((current) => current.map((row) => (row.key === key ? { ...row, ...patch } : row)));
  return (
    <div className="code-table">
      <table className="code-table-grid">
        <caption className="visually-hidden">Codes of {name}</caption>
        <thead>
          <tr>
            <th scope="col">Code</th>
            <th scope="col">Meaning</th>
            <th scope="col">Deprecated</th>
            <th scope="col">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row, index) => {
            const error = codeRowError(errors, slotKey, row);
            const rowId = inputId(`code-${slotKey}`, String(row.key));
            return (
              <tr key={row.key} className={error ? 'code-row-invalid' : undefined}>
                <td>
                  <input
                    className="input code-value"
                    aria-label={`Code ${index + 1} of ${name}`}
                    inputMode="numeric"
                    value={row.value}
                    disabled={readOnly}
                    aria-invalid={error ? true : undefined}
                    aria-describedby={error ? `${rowId}-error` : undefined}
                    onChange={(event) => update(row.key, { value: event.target.value })}
                  />
                </td>
                <td>
                  <input
                    className="input"
                    aria-label={`Meaning of code ${index + 1} of ${name}`}
                    value={row.meaning}
                    disabled={readOnly}
                    aria-invalid={error ? true : undefined}
                    onChange={(event) => update(row.key, { meaning: event.target.value })}
                  />
                  {error && (
                    <p className="field-error" id={`${rowId}-error`}>
                      {error}
                    </p>
                  )}
                </td>
                <td>
                  <input
                    type="checkbox"
                    className="choice-input"
                    aria-label={`Code ${index + 1} of ${name} is deprecated`}
                    checked={row.deprecated}
                    disabled={readOnly}
                    onChange={(event) => update(row.key, { deprecated: event.target.checked })}
                  />
                </td>
                <td>
                  {!readOnly && (
                    <IconButton
                      size="small"
                      label={`Remove code ${index + 1} of ${name}`}
                      icon={<Trash2 />}
                      onClick={() =>
                        onChange((current) => {
                          const next = current.filter((entry) => entry.key !== row.key);
                          return next.length > 0 ? next : null;
                        })
                      }
                    />
                  )}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      {tableError && <p className="field-error">{tableError}</p>}
      {!readOnly && (
        <Button
          size="small"
          variant="quiet"
          icon={<Plus />}
          onClick={() => onChange((current) => [...current, newCodeRow(nextCodeValue(current))])}
        >
          Add a code to {name}
        </Button>
      )}
    </div>
  );
}
