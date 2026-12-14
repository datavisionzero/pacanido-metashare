import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { CircleQuestionMark } from 'lucide-react';
import './HelpTip.css';

interface HelpTipProps {
  /** The topic, used in the button's accessible name: "Help about <label>". */
  label: string;
  children: ReactNode;
}

/** A short explanation behind a help icon. Opens on click, closes with Escape or outside click. */
export function HelpTip({ label, children }: HelpTipProps) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const rootRef = useRef<HTMLSpanElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    const onPointer = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.stopPropagation();
        setOpen(false);
        buttonRef.current?.focus();
      }
    };
    document.addEventListener('pointerdown', onPointer);
    document.addEventListener('keydown', onKey, true);
    return () => {
      document.removeEventListener('pointerdown', onPointer);
      document.removeEventListener('keydown', onKey, true);
    };
  }, [open]);

  return (
    <span className="help-tip" ref={rootRef}>
      <button
        ref={buttonRef}
        type="button"
        className="help-tip-button"
        aria-label={`Help about ${label}`}
        aria-expanded={open}
        aria-controls={id}
        onClick={() => setOpen((value) => !value)}
      >
        <CircleQuestionMark />
      </button>
      <span id={id} className="help-tip-panel" role="note" hidden={!open}>
        {children}
      </span>
    </span>
  );
}
