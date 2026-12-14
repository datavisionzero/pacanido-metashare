import { Construction } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { useDocumentTitle } from '../app/useSession';

interface NotAvailableYetProps {
  title: string;
  purpose: string;
}

/**
 * The single placeholder for destinations that are planned but not built yet.
 * Search the code for <NotAvailableYet> or see app/plannedRoutes.ts to find them.
 */
export function NotAvailableYet({ title, purpose }: NotAvailableYetProps) {
  useDocumentTitle(title);
  return (
    <div className="page">
      <div className="page-heading">
        <h1>{title}</h1>
      </div>
      <EmptyState
        icon={<Construction />}
        title="Not available yet"
        actions={
          <ButtonLink to="/" variant="secondary">
            Go to Home
          </ButtonLink>
        }
      >
        <p>{purpose}</p>
        <p>This part of Metashare is not built yet.</p>
      </EmptyState>
    </div>
  );
}
