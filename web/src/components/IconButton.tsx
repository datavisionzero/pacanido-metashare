import type { ButtonHTMLAttributes, ReactNode } from 'react';
import { Link, type LinkProps } from 'react-router';
import './Button.css';

type TooltipPlacement = 'bottom' | 'top' | 'end';

function tooltipClass(placement: TooltipPlacement): string {
  return placement === 'bottom' ? 'tooltip' : `tooltip tooltip-${placement}`;
}

export interface IconButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'children'> {
  /** The accessible name, also shown as the tooltip. */
  label: string;
  icon: ReactNode;
  size?: 'medium' | 'small';
  tooltip?: TooltipPlacement;
  /** A small count shown on the icon, such as unread notifications. */
  badge?: ReactNode;
}

/** A familiar action shown as an icon with an accessible name and a tooltip. */
export function IconButton({
  label,
  icon,
  size = 'medium',
  tooltip = 'bottom',
  badge,
  className,
  type = 'button',
  ...rest
}: IconButtonProps) {
  return (
    <button
      {...rest}
      type={type}
      aria-label={label}
      className={['icon-button', size === 'small' && 'icon-button-small', className]
        .filter(Boolean)
        .join(' ')}
    >
      {icon}
      {badge !== undefined && (
        <span className="icon-button-badge" aria-hidden="true">
          {badge}
        </span>
      )}
      <span className={tooltipClass(tooltip)} aria-hidden="true">
        {label}
      </span>
    </button>
  );
}

export interface IconLinkProps extends Omit<LinkProps, 'children'> {
  label: string;
  icon: ReactNode;
  tooltip?: TooltipPlacement;
  badge?: ReactNode;
}

/** A navigation link shown as an icon with an accessible name and a tooltip. */
export function IconLink({
  label,
  icon,
  tooltip = 'bottom',
  badge,
  className,
  ...rest
}: IconLinkProps) {
  return (
    <Link
      {...rest}
      aria-label={label}
      className={['icon-button', className].filter(Boolean).join(' ')}
    >
      {icon}
      {badge !== undefined && (
        <span className="icon-button-badge" aria-hidden="true">
          {badge}
        </span>
      )}
      <span className={tooltipClass(tooltip)} aria-hidden="true">
        {label}
      </span>
    </Link>
  );
}
