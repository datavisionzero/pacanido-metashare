import { Link, useParams } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import { isApiError, useDocument } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle } from '../../app/useSession';
import { LoadingState, Markdown, ServiceFailureState } from '../../components';
import { formatDate } from '../../lib/format';
import { SignInPage } from '../signin/SignInPage';
import { DOCUMENT_TITLES, isDocumentKind } from './documentLabels';
import './Documents.css';

/**
 * A community document for signed-out visitors: the documents the landing page shows and every document that
 * registration requires. Any other document asks for sign-in and opens afterwards.
 */
export function PublicDocumentPage() {
  const { kind } = useParams();
  const valid = isDocumentKind(kind);
  const document = useDocument(valid ? kind : null);
  useDocumentTitle(valid ? DOCUMENT_TITLES[kind] : 'Sign in');

  if (!valid) return <SignInPage />;
  if (document.isError && isApiError(document.error) && document.error.status === 404) {
    return <SignInPage />;
  }

  return (
    <PublicLayout wide>
      <Link to="/" className="quiet-link public-back">
        <ArrowLeft aria-hidden="true" /> Back
      </Link>
      {document.isPending ? (
        <LoadingState label="Loading the document" />
      ) : document.isError ? (
        <ServiceFailureState
          headingLevel={1}
          compact
          error={document.error}
          onRetry={() => void document.refetch()}
          retrying={document.isFetching}
        />
      ) : (
        <article className="document-reader">
          <h1>{document.data.title}</h1>
          <p className="text-meta">
            Revision {document.data.revision} · Published {formatDate(document.data.publishedAt)}
          </p>
          <Markdown>{document.data.body}</Markdown>
        </article>
      )}
    </PublicLayout>
  );
}
