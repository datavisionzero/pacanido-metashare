import { useEffect, useRef } from 'react';
import './Field.css';

export interface SummaryError {
  /** The id of the control to focus. */
  id: string;
  message: string;
}

interface ErrorSummaryProps {
  errors: readonly SummaryError[];
  title?: string;
}

/**
 * Lists form errors with links to the affected fields. It takes focus when it appears or
 * when the errors change, so keyboard and screen reader users notice the failure.
 */
export function ErrorSummary({
  errors,
  title = 'Check the highlighted fields',
}: ErrorSummaryProps) {
  const ref = useRef<HTMLDivElement>(null);
  const signature = errors.map((error) => `${error.id}:${error.message}`).join('|');

  useEffect(() => {
    if (signature) ref.current?.focus();
  }, [signature]);

  if (errors.length === 0) return null;

  return (
    <div
      className="error-summary"
      role="alert"
      tabIndex={-1}
      ref={ref}
      aria-labelledby="error-summary-title"
    >
      <h2 id="error-summary-title">{title}</h2>
      <ul>
        {errors.map((error) => (
          <li key={error.id}>
            <a
              href={`#${error.id}`}
              onClick={(event) => {
                event.preventDefault();
                const target = document.getElementById(error.id);
                target?.focus();
                if (typeof target?.scrollIntoView === 'function')
                  target.scrollIntoView({ block: 'center' });
              }}
            >
              {error.message}
            </a>
          </li>
        ))}
      </ul>
    </div>
  );
}
