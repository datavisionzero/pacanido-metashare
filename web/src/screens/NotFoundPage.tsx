import { MapPinOff } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { useDocumentTitle } from '../app/useSession';

export function NotFoundPage() {
  useDocumentTitle('Page not found');
  return (
    <EmptyState
      icon={<MapPinOff />}
      headingLevel={1}
      title="Page not found"
      actions={
        <ButtonLink to="/" variant="secondary">
          Go to Home
        </ButtonLink>
      }
    >
      <p>The address may be mistyped, or the page may have moved.</p>
    </EmptyState>
  );
}
