import { useEffect, useState } from 'react';
import { Check, Copy } from 'lucide-react';
import { IconButton } from './IconButton';
import './CopyValue.css';

interface CopyValueProps {
  value: string;
  /** What is copied, used in the button name: "Copy <label>". */
  label: string;
  /** Shows the value in a monospace font, for IDs and hashes. */
  mono?: boolean;
}

/** An inline value with a copy icon, for example an OSHash in a version row. */
export function CopyValue({ value, label, mono = true }: CopyValueProps) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle');

  useEffect(() => {
    if (state === 'idle') return;
    const timer = window.setTimeout(() => setState('idle'), 2500);
    return () => window.clearTimeout(timer);
  }, [state]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value);
      setState('copied');
    } catch {
      setState('failed');
    }
  };

  return (
    <span className="copy-value">
      <span className={mono ? 'copy-value-text copy-value-mono' : 'copy-value-text'}>{value}</span>
      <IconButton
        size="small"
        tooltip="top"
        label={`Copy ${label}`}
        icon={state === 'copied' ? <Check /> : <Copy />}
        onClick={copy}
      />
      <span className="copy-value-status" aria-live="polite">
        {state === 'copied' && 'Copied'}
        {state === 'failed' && 'Select the text and copy it manually.'}
      </span>
    </span>
  );
}
