import type { FormFieldView, ProposalItem, RecordType } from '../../api';
import { useActiveProfile } from '../../api';
import { Select, TextField } from '../../components';
import {
  formFor,
  inputText,
  limitHint,
  parseIntegerInput,
  profileFieldLabel,
  profileFieldsOf,
} from '../../lib/profileForms';
import { CUSTOM_STRING_MAX, EXTERNAL_ID_MAX } from '../../lib/recordSchema';
import { fieldId } from './fieldIds';

/** The profile-defined fields of a record type under the active profile. Empty while the profile loads. */
export function useProfileFields(type: RecordType): FormFieldView[] {
  const profile = useActiveProfile();
  return profileFieldsOf(formFor(profile.data, type));
}

const REQUIRED_HINT = 'Required by this share for new records.';

function joinHints(...hints: (string | undefined)[]): string | undefined {
  const present = hints.filter(Boolean);
  return present.length > 0 ? present.join(' ') : undefined;
}

export interface ProfileFieldControlProps {
  field: FormFieldView;
  item: ProposalItem;
  error?: string | undefined;
  onValue: (value: unknown) => void;
}

/**
 * One field the active profile defines: an external ID labeled with its source system, a custom number, text, or
 * yes-or-no value, or a coded selection from the profile's code table. Values are kept exactly as typed; the server
 * checks them and its message appears beside the field.
 */
export function ProfileFieldControl({ field, item, error, onValue }: ProfileFieldControlProps) {
  const id = fieldId(item.ref, field.field);
  const label = profileFieldLabel(field);
  const value: unknown = item.document[field.field];
  const optional = !field.required;
  const required = field.required ? REQUIRED_HINT : undefined;

  if (field.codes) {
    const current = typeof value === 'number' ? value : null;
    const known = field.codes.find((code) => code.value === current);
    const options = [
      { value: '', label: 'Not set' },
      ...field.codes
        .filter((code) => !code.deprecated || code.value === current)
        .map((code) => ({
          value: String(code.value),
          label: code.deprecated ? `${code.meaning} (deprecated)` : code.meaning,
        })),
    ];
    if (current !== null && !known) {
      options.push({ value: String(current), label: `Unknown code ${current}` });
    }
    const deprecated = known?.deprecated
      ? `“${known.meaning}” is deprecated. It can stay, but new assignments need an active code.`
      : undefined;
    return (
      <Select
        id={id}
        label={label}
        optional={optional}
        hint={joinHints(deprecated, required)}
        options={options}
        value={current === null ? '' : String(current)}
        onChange={(event) =>
          onValue(event.target.value === '' ? undefined : Number(event.target.value))
        }
        error={error}
      />
    );
  }

  switch (field.kind) {
    case 'external_id': {
      const text = inputText(value);
      return (
        <TextField
          id={id}
          label={label}
          optional={optional}
          hint={joinHints(
            field.system
              ? `The ID of this record in ${field.system}, exactly as it appears there. Case and leading zeros count.`
              : undefined,
            limitHint(text, EXTERNAL_ID_MAX),
            required,
          )}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
          autoComplete="off"
          spellCheck={false}
          autoCapitalize="none"
          className="profile-field-id"
        />
      );
    }
    case 'custom_integer': {
      const text = inputText(value);
      return (
        <TextField
          id={id}
          label={label}
          optional={optional}
          hint={joinHints('A whole number.', required)}
          inputMode="numeric"
          value={text}
          onChange={(event) => onValue(parseIntegerInput(event.target.value))}
          error={error}
          autoComplete="off"
        />
      );
    }
    case 'custom_boolean':
      return (
        <Select
          id={id}
          label={label}
          optional={optional}
          hint={required}
          options={[
            { value: '', label: 'Unknown' },
            { value: 'true', label: 'Yes' },
            { value: 'false', label: 'No' },
          ]}
          value={typeof value === 'boolean' ? String(value) : ''}
          onChange={(event) =>
            onValue(event.target.value === '' ? undefined : event.target.value === 'true')
          }
          error={error}
        />
      );
    default: {
      const text = inputText(value);
      return (
        <TextField
          id={id}
          label={label}
          optional={optional}
          hint={joinHints(limitHint(text, CUSTOM_STRING_MAX), required)}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
          autoComplete="off"
        />
      );
    }
  }
}
