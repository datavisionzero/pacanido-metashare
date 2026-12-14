import { Lock, ServerCrash } from 'lucide-react';
import { isApiError } from '../api';
import { Button, ButtonLink } from './Button';
import { EmptyState } from './EmptyState';
import { Skeleton, Spinner } from './Spinner';
import './States.css';

// Shared page states. Keep loading, empty, permission restriction, and service failure distinct.

interface LoadingStateProps {
  label?: string;
  /** Shows skeleton rows instead of a spinner, for lists and tables. */
  rows?: number;
}

export function LoadingState({ label = 'Loading', rows }: LoadingStateProps) {
  if (rows) {
    return (
      <div className="loading-rows" aria-busy="true">
        <span className="visually-hidden" role="status">
          {label}
        </span>
        {Array.from({ length: rows }, (_, index) => (
          <Skeleton key={index} height={44} />
        ))}
      </div>
    );
  }
  return (
    <div className="loading-state">
      <Spinner size={22} />
      <span role="status">{label}…</span>
    </div>
  );
}

export function PermissionState({ headingLevel = 1 }: { headingLevel?: 1 | 2 }) {
  return (
    <EmptyState
      icon={<Lock />}
      headingLevel={headingLevel}
      title="You do not have access to this page"
      actions={
        <ButtonLink to="/" variant="secondary">
          Go to Home
        </ButtonLink>
      }
    >
      <p>Your role does not include this area. Ask an Administrator if you think you need it.</p>
    </EmptyState>
  );
}

interface ServiceFailureStateProps {
  error?: unknown;
  onRetry?: () => void;
  retrying?: boolean;
  headingLevel?: 1 | 2;
  compact?: boolean;
}

function failureMessage(error: unknown): string {
  if (isApiError(error)) {
    if (error.status === 403) return 'Your account cannot open this information.';
    return error.message;
  }
  return 'Something went wrong while loading this page.';
}

export function ServiceFailureState({
  error,
  onRetry,
  retrying = false,
  headingLevel = 2,
  compact = false,
}: ServiceFailureStateProps) {
  return (
    <EmptyState
      icon={<ServerCrash />}
      headingLevel={headingLevel}
      compact={compact}
      title="This could not be loaded"
      actions={
        onRetry && (
          <Button variant="secondary" onClick={onRetry} loading={retrying}>
            Try again
          </Button>
        )
      }
    >
      <p>{failureMessage(error)}</p>
    </EmptyState>
  );
}
