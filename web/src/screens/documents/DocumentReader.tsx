import type { ReactNode } from 'react';
import { FileX } from 'lucide-react';
import { isApiError, useDocument, type CommunityDocument } from '../../api';
import { EmptyState, LoadingState, Markdown, ServiceFailureState } from '../../components';
import { formatDate } from '../../lib/format';

interface DocumentReaderProps {
  kind: string;
  /** Shows the document's title as a heading of this level; omit when the page shows it. */
  headingLevel?: 1 | 2 | 3;
  /** Rendered after the text once it has loaded, for example an acknowledgment. */
  footer?: (document: CommunityDocument) => ReactNode;
}

/** Loads a published community document and renders its Markdown. */
export function DocumentReader({ kind, headingLevel, footer }: DocumentReaderProps) {
  const document = useDocument(kind);

  if (document.isPending) return <LoadingState label="Loading the document" />;
  if (document.isError) {
    if (isApiError(document.error) && document.error.status === 404) {
      return (
        <EmptyState icon={<FileX />} title="This document is not available" compact>
          <p>It is not published yet, or you need to sign in to read it.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        compact
        error={document.error}
        onRetry={() => void document.refetch()}
        retrying={document.isFetching}
      />
    );
  }

  const data = document.data;
  const Heading = headingLevel ? (`h${headingLevel}` as const) : null;
  return (
    <article className="document-reader">
      {Heading && <Heading>{data.title}</Heading>}
      <p className="text-meta">
        Revision {data.revision} · Published {formatDate(data.publishedAt)}
      </p>
      <Markdown>{data.body}</Markdown>
      {footer?.(data)}
    </article>
  );
}
