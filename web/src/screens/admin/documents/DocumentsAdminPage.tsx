import { PageTitle } from '../../../app/shell/PageTitle';
import { Link } from 'react-router';
import { useAdminDocuments, type AdminDocumentSummary } from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  ListCount,
  ListResults,
  LoadingState,
  ServiceFailureState,
  Table,
  type Column,
} from '../../../components';
import './DocumentsAdmin.css';

/** Administration → Community documents: the five documents with their status. */
export function DocumentsAdminPage() {
  useDocumentTitle('Community documents');
  const documents = useAdminDocuments();

  const columns: Column<AdminDocumentSummary>[] = [
    {
      key: 'title',
      header: 'Document',
      rowHeader: true,
      render: (item) => (
        <Link to={`/admin/documents/${item.kind}`} className="record-link">
          {item.title}
        </Link>
      ),
    },
    {
      key: 'status',
      header: 'Status',
      render: (item) =>
        item.publishedRevision ? (
          <Badge tone="success">Published · revision {item.publishedRevision}</Badge>
        ) : (
          <Badge>Not published</Badge>
        ),
    },
    {
      key: 'draft',
      header: 'Draft',
      render: (item) => (item.hasDraft ? <Badge tone="warning">Unpublished draft</Badge> : '—'),
    },
    {
      key: 'registration',
      header: 'Registration',
      render: (item) =>
        item.requiredForRegistration ? (
          'Required to join'
        ) : (
          <span className="text-muted">Not required</span>
        ),
    },
  ];

  return (
    <div className="page">
      <PageTitle help="Write the documents in Markdown and publish numbered revisions. Members can read every published document under Help &amp; community rules.">
        Community documents
      </PageTitle>
      {documents.isPending ? (
        <LoadingState label="Loading the documents" rows={5} />
      ) : documents.isError ? (
        <ServiceFailureState
          error={documents.error}
          onRetry={() => void documents.refetch()}
          retrying={documents.isFetching}
        />
      ) : (
        <ListResults count={documents.data.items.length}>
          <ListCount total={documents.data.items.length} singular="document" />
          <Table
            caption="Community documents"
            columns={columns}
            rows={documents.data.items}
            rowKey={(item) => item.kind}
          />
        </ListResults>
      )}
    </div>
  );
}
