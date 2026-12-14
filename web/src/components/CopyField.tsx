import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Check, Copy } from 'lucide-react';
import { FormField } from './Field';
import { IconButton } from './IconButton';
import './Field.css';

interface CopyFieldProps {
  label: string;
  value: string;
  hint?: ReactNode;
  /** Prevents the value from being offered to autofill or spell checking. */
  secret?: boolean;
}

type CopyState = 'idle' | 'copied' | 'manual';

/** "Invitation link" becomes "invitation link"; acronyms such as "API base URL" stay intact. */
function lowerFirst(text: string): string {
  const second = text.charAt(1);
  return second && second === second.toLowerCase()
    ? text.charAt(0).toLowerCase() + text.slice(1)
    : text;
}

/** A read-only value, such as an ID, a link, or a one-time secret, with a copy button. */
export function CopyField({ label, value, hint, secret = false }: CopyFieldProps) {
  const id = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  const [state, setState] = useState<CopyState>('idle');

  useEffect(() => {
    if (state !== 'copied') return;
    const timer = window.setTimeout(() => setState('idle'), 2500);
    return () => window.clearTimeout(timer);
  }, [state]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value);
      setState('copied');
    } catch {
      inputRef.current?.select();
      setState('manual');
    }
  };

  return (
    <FormField id={id} label={label} hint={hint}>
      <div className="copy-field-row">
        <input
          ref={inputRef}
          id={id}
          className="input"
          readOnly
          value={value}
          spellCheck={false}
          autoComplete="off"
          data-secret={secret || undefined}
          aria-describedby={hint ? `${id}-hint` : undefined}
          onFocus={(event) => event.currentTarget.select()}
        />
        <IconButton
          label={`Copy ${lowerFirst(label)}`}
          icon={state === 'copied' ? <Check /> : <Copy />}
          onClick={copy}
          tooltip="top"
        />
      </div>
      <p className="copy-field-status" aria-live="polite">
        {state === 'copied' && 'Copied to the clipboard.'}
        {state === 'manual' && 'Press Ctrl+C or Command+C to copy the selected text.'}
      </p>
    </FormField>
  );
}
