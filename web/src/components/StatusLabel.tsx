import type { ReactNode } from 'react';
import { Minus, PenLine, Plus } from 'lucide-react';
import './StatusLabel.css';

export type ChangeKind = 'added' | 'changed' | 'removed';

const CHANGE = {
  added: { label: 'Added', Icon: Plus },
  changed: { label: 'Changed', Icon: PenLine },
  removed: { label: 'Removed', Icon: Minus },
} as const;

/** Marks a proposed value as added, changed, or removed with text, an icon, and color. */
export function StatusLabel({ change }: { change: ChangeKind }) {
  const { label, Icon } = CHANGE[change];
  return (
    <span className={`badge badge-${change}`}>
      <Icon aria-hidden="true" />
      {label}
    </span>
  );
}

export type BadgeTone = 'neutral' | 'accent' | 'success' | 'warning' | 'danger';

/** A short status text such as Active, Pending, or Revoked. The text always carries the meaning. */
export function Badge({ tone = 'neutral', children }: { tone?: BadgeTone; children: ReactNode }) {
  return <span className={`badge badge-${tone}`}>{children}</span>;
}
