import type { CSSProperties } from 'react';
import './Spinner.css';

interface SpinnerProps {
  /** Announced to assistive technology. Omit for a decorative spinner inside a labeled control. */
  label?: string;
  size?: number;
}

export function Spinner({ label, size = 18 }: SpinnerProps) {
  const style = { '--spinner-size': `${size}px` } as CSSProperties;
  if (!label) return <span className="spinner" style={style} aria-hidden="true" />;
  return (
    <span className="spinner-labeled" role="status">
      <span className="spinner" style={style} aria-hidden="true" />
      <span className="visually-hidden">{label}</span>
    </span>
  );
}

interface SkeletonProps {
  width?: string | number;
  height?: string | number;
  radius?: string | number;
}

/** A placeholder block that reserves space while content loads. */
export function Skeleton({ width = '100%', height = 16, radius }: SkeletonProps) {
  return (
    <span className="skeleton" aria-hidden="true" style={{ width, height, borderRadius: radius }} />
  );
}
