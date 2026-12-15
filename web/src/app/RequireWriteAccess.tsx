import type { ReactNode } from 'react';
import { CirclePause } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { useWritePause } from './useSession';

/**
 * Shows why changes are unavailable instead of an editing screen while the member owes an acknowledgment. The server
 * refuses every change in that state anyway; this explains it before the member starts typing.
 */
export function RequireWriteAccess({ children }: { children: ReactNode }) {
  const pause = useWritePause();
  if (!pause) return children;
  return (
    <EmptyState
      icon={<CirclePause />}
      headingLevel={1}
      title="Changes are paused"
      actions={
        <ButtonLink to="/help/acknowledgments" variant="primary">
          Read and acknowledge
        </ButtonLink>
      }
    >
      <p>{pause} You can still browse and search the catalog.</p>
    </EmptyState>
  );
}
