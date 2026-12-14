import type { ReactNode } from 'react';
import './EmptyState.css';

interface EmptyStateProps {
  icon?: ReactNode;
  title: ReactNode;
  children?: ReactNode;
  /** One short next step, usually a single button or link. */
  actions?: ReactNode;
  /** Use 1 when the empty state is the whole page. */
  headingLevel?: 1 | 2 | 3;
  compact?: boolean;
  className?: string;
}

/** A centered message for an empty list, an empty share, or a state with nothing to show yet. */
export function EmptyState({
  icon,
  title,
  children,
  actions,
  headingLevel = 2,
  compact = false,
  className,
}: EmptyStateProps) {
  const Heading = `h${headingLevel}` as const;
  return (
    <div
      className={['empty-state', compact && 'empty-state-compact', className]
        .filter(Boolean)
        .join(' ')}
    >
      {icon && (
        <span className="empty-state-icon" aria-hidden="true">
          {icon}
        </span>
      )}
      <Heading className="empty-state-title">{title}</Heading>
      {children && <div className="empty-state-text">{children}</div>}
      {actions && <div className="empty-state-actions">{actions}</div>}
    </div>
  );
}
