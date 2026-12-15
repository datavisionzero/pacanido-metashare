import type { ReactNode } from 'react';
import type { Setting, SettingValue } from '../../../api';
import { Checkbox, Fieldset, FormField, RadioGroup, Select, TextField } from '../../../components';
import {
  fieldSpec,
  formatSettingValue,
  sameValue,
  settingFieldId,
  type FieldSpec,
} from './settingFields';

export interface SecretDraft {
  text: string;
  remove: boolean;
}

interface SettingFieldProps {
  setting: Setting;
  value: SettingValue | undefined;
  onChange: (value: SettingValue) => void;
  secret: SecretDraft | undefined;
  onSecretChange: (draft: SecretDraft) => void;
  error?: string;
  warning?: string;
}

/** One share setting with its label, description, default, inline error, and any recommendation. */
export function SettingField({
  setting,
  value,
  onChange,
  secret,
  onSecretChange,
  error,
  warning,
}: SettingFieldProps) {
  const spec = fieldSpec(setting);
  const id = settingFieldId(setting.key);
  const hint = (
    <>
      {setting.description}
      {spec.help && <span className="setting-help">{spec.help}</span>}
      {!setting.secret && (
        <span className="setting-default">
          {' '}
          Default: {formatSettingValue(spec, setting.default)}
          {!sameValue(setting.value, setting.default) && ' · Changed'}
        </span>
      )}
      {warning && <span className="setting-warning">{warning}</span>}
    </>
  );
  return (
    <div className="setting-field" data-setting={setting.key}>
      {renderControl(spec, id, setting, value, onChange, secret, onSecretChange, hint, error)}
    </div>
  );
}

function renderControl(
  spec: FieldSpec,
  id: string,
  setting: Setting,
  value: SettingValue | undefined,
  onChange: (value: SettingValue) => void,
  secret: SecretDraft | undefined,
  onSecretChange: (draft: SecretDraft) => void,
  hint: ReactNode,
  error: string | undefined,
) {
  const control = spec.control;
  switch (control.kind) {
    case 'radio':
      return (
        <RadioGroup
          id={id}
          legend={spec.label}
          name={id}
          value={typeof value === 'string' ? value : ''}
          options={control.options}
          onChange={onChange}
          hint={hint}
          error={error}
        />
      );
    case 'select':
      return (
        <Select
          id={id}
          label={spec.label}
          value={typeof value === 'string' ? value : ''}
          options={control.options}
          onChange={(event) => onChange(event.target.value)}
          hint={hint}
          error={error}
        />
      );
    case 'checkbox':
      return (
        <Fieldset id={id} legend={spec.label} hint={hint} error={error}>
          <Checkbox
            id={`${id}-input`}
            label={control.label}
            checked={value === true}
            onChange={(event) => onChange(event.target.checked)}
          />
        </Fieldset>
      );
    case 'checklist': {
      const selected = Array.isArray(value) ? value : [];
      return (
        <Fieldset id={id} legend={spec.label} hint={hint} error={error}>
          {control.options.map((option) => (
            <Checkbox
              key={option.value}
              id={`${id}-${option.value}`}
              label={option.label}
              checked={selected.includes(option.value)}
              onChange={(event) =>
                onChange(
                  event.target.checked
                    ? [...selected, option.value]
                    : selected.filter((item) => item !== option.value),
                )
              }
            />
          ))}
        </Fieldset>
      );
    }
    case 'number':
      return (
        <TextField
          id={id}
          label={spec.label}
          type="number"
          inputMode="numeric"
          min={control.min}
          max={control.max}
          step={1}
          value={value === null || value === undefined ? '' : String(value)}
          onChange={(event) => {
            const text = event.target.value;
            const number = Number(text);
            onChange(text.trim() !== '' && Number.isInteger(number) ? number : text);
          }}
          hint={hint}
          error={error}
          className="setting-number"
        />
      );
    case 'secret': {
      const draft = secret ?? { text: '', remove: false };
      return (
        <FormField id={id} label={spec.label} hint={hint} error={error}>
          <input
            id={id}
            type="password"
            className="input"
            autoComplete="new-password"
            spellCheck={false}
            value={draft.text}
            disabled={draft.remove}
            placeholder={setting.isSet ? 'Stored. Enter a new password to replace it.' : 'Not set'}
            onChange={(event) => onSecretChange({ text: event.target.value, remove: false })}
            aria-invalid={error ? true : undefined}
            aria-describedby={`${id}-hint${error ? ` ${id}-error` : ''}`}
          />
          {setting.isSet && (
            <Checkbox
              id={`${id}-remove`}
              label="Remove the stored password"
              checked={draft.remove}
              onChange={(event) => onSecretChange({ text: '', remove: event.target.checked })}
            />
          )}
        </FormField>
      );
    }
    case 'text':
      return (
        <TextField
          id={id}
          label={spec.label}
          type={control.inputType ?? 'text'}
          maxLength={control.maxLength}
          placeholder={control.placeholder}
          value={
            typeof value === 'string'
              ? value
              : value === null || value === undefined
                ? ''
                : String(value)
          }
          onChange={(event) => onChange(event.target.value)}
          hint={hint}
          error={error}
          autoComplete="off"
          spellCheck={false}
        />
      );
  }
}
