import { Search } from 'lucide-react';
import { useSearchParams } from 'react-router';
import { EmptyState } from '../components';
import { useDocumentTitle } from '../app/useSession';

/**
 * The global search results route. The header search box navigates here with ?q=.
 * Catalog search arrives with the catalog; until then this page states that plainly.
 */
export function SearchPage() {
  const [params] = useSearchParams();
  const query = params.get('q')?.trim() ?? '';
  useDocumentTitle(query ? `Search: ${query}` : 'Search');

  return (
    <div className="page">
      <div className="page-heading">
        <h1>Search</h1>
        {query && <p>Results for “{query}”</p>}
      </div>
      <EmptyState icon={<Search />} title="Catalog search is not available yet">
        <p>Search across videos, people, and studios is not built yet.</p>
      </EmptyState>
    </div>
  );
}
