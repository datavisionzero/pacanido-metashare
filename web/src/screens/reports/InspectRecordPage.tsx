import { Link, useParams } from 'react-router';
import { ArrowLeft, FileQuestion } from 'lucide-react';
import { isApiError, useRestrictedRecord } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  ArtworkImage,
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { coverOf, imagesOf } from '../../lib/artwork';
import { documentTitle, recordPath, typeLabel } from '../../lib/records';
import { DecisionHistory } from './DecisionHistory';
import { RecordDocumentList } from './RecordValues';
import { RestrictedMarker } from './Restricted';
import { CONTENT_REPORTS_PATH } from './reportLabels';
import './ContentReports.css';

/**
 * Review → Content reports → a record as reviewers inspect it: the stored document unfiltered, every hidden part
 * marked Restricted, the hidden images, and the decisions with Reverse. Members get 403 from the server.
 */
export function InspectRecordPage() {
  const { recordId = '' } = useParams();
  const inspected = useRestrictedRecord(recordId, true);
  useDocumentTitle('Restricted content');

  if (inspected.isPending) return <LoadingState label="Loading the record" />;
  if (inspected.isError) {
    if (isApiError(inspected.error) && inspected.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This record does not exist"
          actions={
            <ButtonLink to={CONTENT_REPORTS_PATH} variant="secondary">
              Back to content reports
            </ButtonLink>
          }
        >
          <p>The link may be mistyped.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={inspected.error}
        onRetry={() => void inspected.refetch()}
        retrying={inspected.isFetching}
      />
    );
  }
  const data = inspected.data;
  const title = documentTitle(data.document);
  const images = imagesOf(data.type, data.document);
  const cover = data.type === 'video' ? coverOf(data.document) : null;
  const restricted =
    data.withheld || data.hiddenFields.length > 0 || data.hiddenImageIds.length > 0;
  return (
    <div className="page page-narrow">
      <Link to={CONTENT_REPORTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to content reports
      </Link>
      <div className="page-heading">
        <p className="record-type">{typeLabel(data.type)}</p>
        <h1>
          <span className="restricted-field">
            {title}
            {data.withheld && <RestrictedMarker />}
          </span>
        </h1>
        <p>
          Revision {data.revision}
          {data.state !== 'published' && ` · ${data.state}`}
        </p>
      </div>
      {data.withheld ? (
        <Notice tone="warning" title="Withheld from members">
          Members cannot open, find, or link to this record. This page shows it unfiltered for
          moderation.
        </Notice>
      ) : restricted ? (
        <Notice
          tone="warning"
          title="Partly restricted"
          actions={
            data.state === 'published' && (
              <ButtonLink to={recordPath(data.type, data.id)} size="small" variant="secondary">
                Open the record as members see it
              </ButtonLink>
            )
          }
        >
          Parts marked Restricted are hidden from members. This page shows them for moderation.
        </Notice>
      ) : (
        <Notice tone="info" title="Nothing is restricted">
          Members see this record in full.
        </Notice>
      )}

      {images.length > 0 && (
        <section className="stack" aria-labelledby="inspect-images-heading">
          <h2 id="inspect-images-heading">Images</h2>
          <ul className="inspect-images">
            {images.map((id) => (
              <li key={id}>
                <ArtworkImage id={id} alt={`Image ${id}`} />
                <span className="row">
                  {id === cover && <Badge tone="accent">Cover</Badge>}
                  {data.hiddenImageIds.includes(id) && <RestrictedMarker />}
                </span>
              </li>
            ))}
          </ul>
        </section>
      )}

      <section className="stack" aria-labelledby="inspect-fields-heading">
        <h2 id="inspect-fields-heading">Stored values</h2>
        <RecordDocumentList type={data.type} document={data.document} hidden={data.hiddenFields} />
      </section>

      <section className="stack" aria-labelledby="inspect-decisions-heading">
        <h2 id="inspect-decisions-heading">Decisions</h2>
        <DecisionHistory area="catalog" decisions={data.decisions} />
      </section>
    </div>
  );
}
