import type { ReactNode } from 'react';
import type { ComparedRecord, ProposedVersionView } from '../../api';
import { Badge, Comparison, Notice, type ComparisonRecord } from '../../components';
import { fieldLabel } from '../../lib/records';
import { technicalDetails } from '../../lib/records';
import { CORRECTION_FIELD_LABELS, versionFieldText } from '../../lib/versionCorrections';
import { toComparisonRecords } from './comparisonData';
import { describeItem, describeValue, type NameLookup } from './values';
import { renderImageValue } from './ImageComparison';

interface ProposalComparisonProps {
  records: readonly ComparedRecord[];
  link?: (record: ComparedRecord) => ReactNode;
  renderExtra?: (record: ComparisonRecord) => ReactNode;
  headingLevel?: 2 | 3;
  /** Names of linked records, so links read as names instead of IDs. */
  nameOf?: NameLookup;
  /** Notes beside the record, a field, or an item, for example targeted review comments. */
  renderNote?: (ref: string, field: string | null, item: string | null) => ReactNode;
}

/** The comparison of a proposal, as the preview, the submission page, and review show it. */
export function ProposalComparison({
  records,
  link,
  renderExtra,
  headingLevel,
  nameOf = () => null,
  renderNote,
}: ProposalComparisonProps) {
  return (
    <Comparison
      records={toComparisonRecords(records, link, (record) =>
        (record.versions && record.versions.length > 0) || record.consequence ? (
          <>
            {record.consequence === 'archive_last_version_lost' && (
              <ArchivalConsequence record={record} />
            )}
            {record.versions && record.versions.length > 0 && <ProposedVersions record={record} />}
          </>
        ) : null,
      )}
      fieldLabel={fieldLabel}
      formatValue={(field, value) => describeValue(field, value, nameOf)}
      formatItem={(field, key, value) =>
        field === 'alternativeNames' || field === 'alternativeTitles'
          ? describeValue(field, value, nameOf)
          : describeItem(field, key, nameOf)
      }
      renderExtra={renderExtra}
      headingLevel={headingLevel}
      renderValue={renderImageValue}
      renderNote={renderNote}
    />
  );
}

/** The final consequence of an edit that removes the video's last valid version. */
function ArchivalConsequence({ record }: { record: ComparedRecord }) {
  return (
    <Notice tone="danger" title="This video will be archived">
      The edit removes the last valid version of “{record.title}”. Publishing it archives the video,
      so it leaves the catalog and its OSHash no longer resolves. A Moderator or Administrator must
      decide this change.
    </Notice>
  );
}

/** A corrected published version: the published values against the proposed ones, field by field. */
function CorrectedVersion({ version }: { version: ProposedVersionView }) {
  const fields = version.changedFields ?? [];
  const name = version.published?.label?.trim() || version.label?.trim() || 'Version';
  return (
    <li className="corrected-version">
      <div className="corrected-version-head">
        <span>{name}</span>
        <code className="hash">{version.oshash}</code>
        <Badge tone="warning">Corrected</Badge>
        <span className="text-meta">OSHash and confirmations unchanged</span>
      </div>
      <table className="corrected-version-table">
        <thead>
          <tr>
            <th scope="col">Field</th>
            <th scope="col">Published</th>
            <th scope="col">Proposed</th>
          </tr>
        </thead>
        <tbody>
          {fields.map((field) => {
            const before = versionFieldText(field, version.published);
            const after = versionFieldText(field, version);
            return (
              <tr key={field}>
                <th scope="row">{CORRECTION_FIELD_LABELS[field] ?? field}</th>
                <td className="value-removed">
                  {before || <span className="text-muted">No value</span>}
                </td>
                <td className="value-added">
                  {after || <span className="text-muted">Removed</span>}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </li>
  );
}

/** The file versions a proposal adds to, corrects, or deletes from a video and what publication does with each. */
function ProposedVersions({ record }: { record: ComparedRecord }) {
  return (
    <div className="proposed-versions">
      <h4>File versions</h4>
      <ul>
        {record.versions?.map((version) =>
          version.status === 'correct' ? (
            <CorrectedVersion
              key={`correct-${version.versionId ?? version.oshash}`}
              version={version}
            />
          ) : (
            <li key={`${version.status}-${version.versionId ?? version.oshash}`}>
              <code className="hash">{version.oshash}</code>
              {version.label && <span>{version.label}</span>}
              {technicalDetails(version).length > 0 && (
                <span className="text-meta">{technicalDetails(version).join(' · ')}</span>
              )}
              {version.status === 'remove' ? (
                <Badge tone="danger">Deleted from this video</Badge>
              ) : version.status === 'already_live' ? (
                <Badge>Already published on this video</Badge>
              ) : (
                <Badge tone="success">New version</Badge>
              )}
            </li>
          ),
        )}
      </ul>
    </div>
  );
}
