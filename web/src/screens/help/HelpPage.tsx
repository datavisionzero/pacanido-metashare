import { PageTitle } from '../../app/shell/PageTitle';
import { Link } from 'react-router';
import { ChevronRight, FileText } from 'lucide-react';
import { useDocuments, type DocumentSummary } from '../../api';
import { useAccess, useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { formatDate } from '../../lib/format';
import { documentPath } from '../documents/documentLabels';
import { GLOSSARY, TASK_GUIDES } from './taskGuides';
import './Help.css';

/** Help & community rules: short task guides, the published community documents, and a glossary. */
export function HelpPage() {
  useDocumentTitle('Help & community rules');
  const documents = useDocuments();
  const access = useAccess();
  const pending = access.pendingAcknowledgments;

  return (
    <div className="page page-narrow">
      <PageTitle>Help &amp; community rules</PageTitle>

      {pending.length > 0 && (
        <Notice
          tone="warning"
          title="Some documents need your acknowledgment"
          actions={
            <ButtonLink to="/help/acknowledgments" variant="secondary" size="small">
              Read and acknowledge
            </ButtonLink>
          }
        >
          Changes are paused until you acknowledge them. You can still browse the catalog.
        </Notice>
      )}

      <section className="section" aria-labelledby="help-guides-heading">
        <h2 id="help-guides-heading">Task guides</h2>
        <ul className="help-list">
          {TASK_GUIDES.map((guide) => (
            <li key={guide.to}>
              <Link to={guide.to} className="help-item">
                <span className="help-item-text">
                  <span className="help-item-title">{guide.title}</span>
                  <span className="text-meta">{guide.summary}</span>
                </span>
                <ChevronRight aria-hidden="true" />
              </Link>
            </li>
          ))}
        </ul>
      </section>

      <section className="section" aria-labelledby="help-documents-heading">
        <h2 id="help-documents-heading">Community documents</h2>
        {documents.isPending ? (
          <LoadingState label="Loading the community documents" rows={3} />
        ) : documents.isError ? (
          <ServiceFailureState
            compact
            error={documents.error}
            onRetry={() => void documents.refetch()}
            retrying={documents.isFetching}
          />
        ) : documents.data.items.length === 0 ? (
          <EmptyState
            icon={<FileText />}
            title="No community documents yet"
            compact
            headingLevel={3}
          >
            <p>The Administrators have not published rules or guidelines for this share yet.</p>
          </EmptyState>
        ) : (
          <ul className="help-list">
            {documents.data.items.map((document) => (
              <li key={document.kind}>
                <DocumentLink document={document} />
              </li>
            ))}
          </ul>
        )}
      </section>

      <section className="section" aria-labelledby="help-glossary-heading">
        <h2 id="help-glossary-heading">Glossary</h2>
        <dl className="help-glossary">
          {GLOSSARY.map((entry) => (
            <div key={entry.term}>
              <dt>{entry.term}</dt>
              <dd>{entry.definition}</dd>
            </div>
          ))}
        </dl>
      </section>
    </div>
  );
}

function DocumentLink({ document }: { document: DocumentSummary }) {
  return (
    <Link to={documentPath(document.kind)} className="help-item">
      <FileText aria-hidden="true" className="help-item-icon" />
      <span className="help-item-text">
        <span className="help-item-title">{document.title}</span>
        <span className="text-meta">
          Revision {document.revision} · Updated {formatDate(document.publishedAt)}
        </span>
      </span>
      {document.pendingRestriction ? (
        <Badge tone="warning">Needs your acknowledgment</Badge>
      ) : document.acknowledgedRevision === document.revision ? (
        <Badge tone="success">Acknowledged</Badge>
      ) : null}
      <ChevronRight aria-hidden="true" />
    </Link>
  );
}
