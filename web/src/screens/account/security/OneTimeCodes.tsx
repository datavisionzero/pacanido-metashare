import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Check, Copy } from 'lucide-react';
import { Button, Notice } from '../../../components';

interface OneTimeCodesProps {
  title: string;
  /** What the codes are for, in one or two sentences. */
  children: ReactNode;
  codes: readonly string[];
  /** Hides the codes. They cannot be shown again. */
  onDone: () => void;
  doneLabel?: string;
}

type CopyState = 'idle' | 'copied' | 'manual';

/**
 * A set of single-use codes, shown once with a copy button and a reminder to save them. The codes live only in the
 * caller's component state; nothing is written to browser storage.
 */
export function OneTimeCodes({
  title,
  children,
  codes,
  onDone,
  doneLabel = 'I saved these codes',
}: OneTimeCodesProps) {
  const headingId = useId();
  const listRef = useRef<HTMLOListElement>(null);
  const [state, setState] = useState<CopyState>('idle');

  useEffect(() => {
    if (state !== 'copied') return;
    const timer = window.setTimeout(() => setState('idle'), 2500);
    return () => window.clearTimeout(timer);
  }, [state]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(codes.join('\n'));
      setState('copied');
    } catch {
      const list = listRef.current;
      const selection = window.getSelection();
      if (list && selection) {
        const range = document.createRange();
        range.selectNodeContents(list);
        selection.removeAllRanges();
        selection.addRange(range);
      }
      setState('manual');
    }
  };

  return (
    <section className="one-time-codes" aria-labelledby={headingId}>
      <h3 id={headingId}>{title}</h3>
      <div className="one-time-codes-intro">{children}</div>
      <Notice tone="warning" title="Save these codes now">
        They are shown only once. Keep them somewhere safe outside this device, such as a password
        manager or on paper.
      </Notice>
      <ol ref={listRef} className="one-time-code-list" aria-label={title}>
        {codes.map((code) => (
          <li key={code}>
            <code>{code}</code>
          </li>
        ))}
      </ol>
      <div className="row">
        <Button
          variant="secondary"
          icon={state === 'copied' ? <Check /> : <Copy />}
          onClick={() => void copy()}
        >
          Copy all codes
        </Button>
        <Button variant="primary" onClick={onDone}>
          {doneLabel}
        </Button>
      </div>
      <p className="copy-field-status" aria-live="polite">
        {state === 'copied' && 'Copied to the clipboard.'}
        {state === 'manual' && 'Press Ctrl+C or Command+C to copy the selected codes.'}
      </p>
    </section>
  );
}
