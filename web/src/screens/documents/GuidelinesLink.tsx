import { BookOpen, ExternalLink } from 'lucide-react';
import { useDocuments } from '../../api';
import { documentPath } from './documentLabels';
import './Documents.css';

/**
 * Opens the current Contribution Guidelines in a new tab, so the open editor keeps its work. Shown only while the
 * guidelines are published.
 */
export function GuidelinesLink() {
  const documents = useDocuments();
  const guidelines = documents.data?.items.find((item) => item.kind === 'contribution_guidelines');
  if (!guidelines) return null;
  return (
    <p className="guidelines-link">
      <BookOpen aria-hidden="true" />
      <a href={documentPath('contribution_guidelines')} target="_blank" rel="noopener">
        Contribution Guidelines
        <ExternalLink aria-hidden="true" />
        <span className="visually-hidden"> (opens in a new tab)</span>
      </a>
    </p>
  );
}
