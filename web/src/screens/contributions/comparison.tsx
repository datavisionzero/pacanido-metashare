import type { ReactNode } from 'react';
import type { ComparedRecord } from '../../api';
import { Comparison, type ComparisonRecord } from '../../components';
import { fieldLabel } from '../../lib/records';
import { formatFieldValue, toComparisonRecords } from './comparisonData';

interface ProposalComparisonProps {
  records: readonly ComparedRecord[];
  link?: (record: ComparedRecord) => ReactNode;
  renderExtra?: (record: ComparisonRecord) => ReactNode;
  headingLevel?: 2 | 3;
}

/** The comparison of a proposal, as the preview, the submission page, and review show it. */
export function ProposalComparison({
  records,
  link,
  renderExtra,
  headingLevel,
}: ProposalComparisonProps) {
  return (
    <Comparison
      records={toComparisonRecords(records, link)}
      fieldLabel={fieldLabel}
      formatValue={formatFieldValue}
      renderExtra={renderExtra}
      headingLevel={headingLevel}
    />
  );
}
