import { PageTitle } from '../../app/shell/PageTitle';
import { Link, useParams } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import { useAccess, useDocumentTitle } from '../../app/useSession';
import { NotFoundPage } from '../NotFoundPage';
import { AcknowledgmentFlow } from '../documents/AcknowledgmentFlow';
import { DocumentReader } from '../documents/DocumentReader';
import { DOCUMENT_TITLES, isDocumentKind } from '../documents/documentLabels';
import '../documents/Documents.css';
import './Help.css';

/** One community document. When the member still owes an acknowledgment, they can give it here. */
export function HelpDocumentPage() {
  const { kind } = useParams();
  const access = useAccess();
  useDocumentTitle(isDocumentKind(kind) ? DOCUMENT_TITLES[kind] : 'Community document');
  if (!isDocumentKind(kind)) return <NotFoundPage />;
  const pending = access.pendingAcknowledgments.filter((item) => item.kind === kind);

  return (
    <div className="page page-narrow">
      <Link to="/help" className="quiet-link help-back">
        <ArrowLeft aria-hidden="true" /> Help &amp; community rules
      </Link>
      {pending.length > 0 ? (
        <>
          <PageTitle>{DOCUMENT_TITLES[kind]}</PageTitle>
          <AcknowledgmentFlow pending={pending} />
        </>
      ) : (
        <DocumentReader kind={kind} headingLevel={1} />
      )}
    </div>
  );
}
