import {
  useId,
  useState,
  type InputHTMLAttributes,
  type ReactNode,
  type SelectHTMLAttributes,
  type TextareaHTMLAttributes,
} from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { limitCounter } from '../lib/forms';
import { HelpTip } from './HelpTip';
import { IconButton } from './IconButton';
import './Field.css';

interface FieldMeta {
  label: ReactNode;
  hint?: ReactNode;
  error?: string | undefined;
  /** Adds "(optional)" to the label. Required fields carry no marker. */
  optional?: boolean;
  /** An explanation shown behind a help icon beside the label. */
  help?: ReactNode;
}

interface LimitMeta {
  /**
   * The most characters the server accepts. Shows a counter near the limit and a warning past it. Use it instead of
   * maxLength, which cuts pasted text silently; the form refuses text that is too long, and so does the server.
   */
  limit?: number;
}

function describedBy(
  id: string,
  hint: unknown,
  error: unknown,
  counter: unknown = null,
): string | undefined {
  const ids = [
    hint ? `${id}-hint` : null,
    counter ? `${id}-counter` : null,
    error ? `${id}-error` : null,
  ].filter(Boolean);
  return ids.length ? ids.join(' ') : undefined;
}

function counterFor(value: unknown, limit: number | undefined) {
  return limit === undefined ? null : limitCounter(typeof value === 'string' ? value : '', limit);
}

export interface FormFieldProps extends FieldMeta {
  id: string;
  children: ReactNode;
  className?: string;
  /** A character counter under the hint. */
  counter?: { text: string; over: boolean } | null;
}

/** Label, hint, inline error, and optional help around one control. */
export function FormField({
  id,
  label,
  hint,
  error,
  optional,
  help,
  children,
  className,
  counter,
}: FormFieldProps) {
  return (
    <div className={['field', error && 'field-invalid', className].filter(Boolean).join(' ')}>
      <div className="field-label-row">
        <label className="field-label" htmlFor={id}>
          {label}
          {optional && <span className="field-optional"> (optional)</span>}
        </label>
        {help && <HelpTip label={typeof label === 'string' ? label : 'this field'}>{help}</HelpTip>}
      </div>
      {children}
      {hint && (
        <p className="field-hint" id={`${id}-hint`}>
          {hint}
        </p>
      )}
      {counter && (
        <p
          className={counter.over ? 'field-hint field-counter-over' : 'field-hint'}
          id={`${id}-counter`}
          aria-live="polite"
        >
          {counter.text}
        </p>
      )}
      {error && (
        <p className="field-error" id={`${id}-error`}>
          {error}
        </p>
      )}
    </div>
  );
}

export interface TextFieldProps
  extends FieldMeta, LimitMeta, Omit<InputHTMLAttributes<HTMLInputElement>, 'children'> {
  /** A control shown inside the input on the right, such as a reveal button. */
  trailing?: ReactNode;
}

export function TextField({
  label,
  hint,
  error,
  optional,
  help,
  trailing,
  limit,
  id: providedId,
  className,
  ...input
}: TextFieldProps) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  const counter = counterFor(input.value, limit);
  return (
    <FormField
      id={id}
      label={label}
      hint={hint}
      error={error}
      optional={optional}
      help={help}
      className={className}
      counter={counter}
    >
      <div className={trailing ? 'input-wrap input-wrap-trailing' : 'input-wrap'}>
        <input
          type="text"
          {...input}
          id={id}
          className="input"
          aria-invalid={error ? true : undefined}
          aria-describedby={describedBy(id, hint, error, counter)}
        />
        {trailing && <span className="input-trailing">{trailing}</span>}
      </div>
    </FormField>
  );
}

export type PasswordFieldProps = Omit<TextFieldProps, 'type' | 'trailing'>;

/** A password input with a button that shows or hides the value. */
export function PasswordField(props: PasswordFieldProps) {
  const [visible, setVisible] = useState(false);
  return (
    <TextField
      autoComplete="current-password"
      spellCheck={false}
      autoCapitalize="none"
      {...props}
      type={visible ? 'text' : 'password'}
      trailing={
        <IconButton
          size="small"
          tooltip="top"
          label={visible ? 'Hide password' : 'Show password'}
          icon={visible ? <EyeOff /> : <Eye />}
          aria-pressed={visible}
          onClick={() => setVisible((value) => !value)}
        />
      }
    />
  );
}

export interface TextAreaProps
  extends FieldMeta, LimitMeta, Omit<TextareaHTMLAttributes<HTMLTextAreaElement>, 'children'> {}

export function TextArea({
  label,
  hint,
  error,
  optional,
  help,
  limit,
  id: providedId,
  className,
  rows = 4,
  ...textarea
}: TextAreaProps) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  const counter = counterFor(textarea.value, limit);
  return (
    <FormField
      id={id}
      label={label}
      hint={hint}
      error={error}
      optional={optional}
      help={help}
      className={className}
      counter={counter}
    >
      <textarea
        {...textarea}
        rows={rows}
        id={id}
        className="input textarea"
        aria-invalid={error ? true : undefined}
        aria-describedby={describedBy(id, hint, error, counter)}
      />
    </FormField>
  );
}

export interface SelectOption {
  value: string;
  label: string;
  disabled?: boolean;
}

export interface SelectProps
  extends FieldMeta, Omit<SelectHTMLAttributes<HTMLSelectElement>, 'children'> {
  options: readonly SelectOption[];
}

export function Select({
  label,
  hint,
  error,
  optional,
  help,
  options,
  id: providedId,
  className,
  ...select
}: SelectProps) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  return (
    <FormField
      id={id}
      label={label}
      hint={hint}
      error={error}
      optional={optional}
      help={help}
      className={className}
    >
      <select
        {...select}
        id={id}
        className="input select"
        aria-invalid={error ? true : undefined}
        aria-describedby={describedBy(id, hint, error)}
      >
        {options.map((option) => (
          <option key={option.value} value={option.value} disabled={option.disabled}>
            {option.label}
          </option>
        ))}
      </select>
    </FormField>
  );
}

export interface CheckboxProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> {
  label: ReactNode;
  description?: ReactNode;
}

export function Checkbox({
  label,
  description,
  id: providedId,
  className,
  ...input
}: CheckboxProps) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  return (
    <div className={['choice', className].filter(Boolean).join(' ')}>
      <input
        {...input}
        type="checkbox"
        id={id}
        className="choice-input"
        aria-describedby={
          [input['aria-describedby'], description ? `${id}-description` : null]
            .filter(Boolean)
            .join(' ') || undefined
        }
      />
      <label htmlFor={id} className="choice-label">
        {label}
      </label>
      {description && (
        <p className="choice-description" id={`${id}-description`}>
          {description}
        </p>
      )}
    </div>
  );
}

export interface FieldsetProps {
  legend: ReactNode;
  hint?: ReactNode;
  error?: string | undefined;
  id?: string;
  children: ReactNode;
  className?: string;
}

/** Groups related checkboxes or radio buttons under one legend with an inline error. */
export function Fieldset({
  legend,
  hint,
  error,
  id: providedId,
  children,
  className,
}: FieldsetProps) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  return (
    <fieldset
      id={id}
      tabIndex={-1}
      className={['fieldset', error && 'field-invalid', className].filter(Boolean).join(' ')}
      aria-describedby={describedBy(id, hint, error)}
    >
      <legend className="field-label">{legend}</legend>
      {hint && (
        <p className="field-hint" id={`${id}-hint`}>
          {hint}
        </p>
      )}
      <div className="fieldset-options">{children}</div>
      {error && (
        <p className="field-error" id={`${id}-error`}>
          {error}
        </p>
      )}
    </fieldset>
  );
}

export interface RadioOption<T extends string> {
  value: T;
  label: ReactNode;
  description?: ReactNode;
}

export interface RadioGroupProps<T extends string> {
  legend: ReactNode;
  name: string;
  value: T;
  options: readonly RadioOption<T>[];
  onChange: (value: T) => void;
  hint?: ReactNode;
  error?: string | undefined;
  id?: string;
}

export function RadioGroup<T extends string>({
  legend,
  name,
  value,
  options,
  onChange,
  hint,
  error,
  id: providedId,
}: RadioGroupProps<T>) {
  const generatedId = useId();
  const id = providedId ?? generatedId;
  return (
    <Fieldset legend={legend} hint={hint} error={error} id={id}>
      {options.map((option) => {
        const optionId = `${id}-${option.value}`;
        return (
          <div className="choice" key={option.value}>
            <input
              type="radio"
              className="choice-input"
              id={optionId}
              name={name}
              value={option.value}
              checked={option.value === value}
              onChange={() => onChange(option.value)}
              aria-describedby={option.description ? `${optionId}-description` : undefined}
            />
            <label htmlFor={optionId} className="choice-label">
              {option.label}
            </label>
            {option.description && (
              <p className="choice-description" id={`${optionId}-description`}>
                {option.description}
              </p>
            )}
          </div>
        );
      })}
    </Fieldset>
  );
}
