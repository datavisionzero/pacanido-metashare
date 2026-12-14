import type { ReactNode } from 'react';
import {
  CircleCheck,
  CircleExclamationPoint,
  Info,
  TriangleExclamationPoint,
  X,
} from 'lucide-react';
import { IconButton } from './IconButton';
import './Notice.css';

export type NoticeTone = 'info' | 'success' | 'warning' | 'danger';

const ICONS = {
  info: Info,
  success: CircleCheck,
  warning: TriangleExclamationPoint,
  danger: CircleExclamationPoint,
} as const;

interface NoticeProps {
  tone?: NoticeTone;
  title?: ReactNode;
  children?: ReactNode;
  actions?: ReactNode;
  /** Shows a close button. Without it the notice stays until the condition is resolved. */
  onDismiss?: () => void;
  /** A full-width banner at the top of a page instead of an inline notice. */
  banner?: boolean;
  className?: string;
}

/** An inline message or page banner. Danger and warning messages are announced immediately. */
export function Notice({
  tone = 'info',
  title,
  children,
  actions,
  onDismiss,
  banner = false,
  className,
}: NoticeProps) {
  const Icon = ICONS[tone];
  const urgent = tone === 'danger' || tone === 'warning';
  return (
    <div
      className={['notice', `notice-${tone}`, banner && 'notice-banner', className]
        .filter(Boolean)
        .join(' ')}
      role={urgent ? 'alert' : 'status'}
    >
      <Icon className="notice-icon" aria-hidden="true" />
      <div className="notice-content">
        {title && <p className="notice-title">{title}</p>}
        {children && <div className="notice-text">{children}</div>}
        {actions && <div className="notice-actions">{actions}</div>}
      </div>
      {onDismiss && (
        <IconButton label="Dismiss" icon={<X />} size="small" onClick={onDismiss} tooltip="end" />
      )}
    </div>
  );
}
