import type { ProposalItem } from '../../api';
import { useRecord } from '../../api';
import { Checkbox, Notice } from '../../components';
import { technicalDetails } from '../../lib/records';
import { withRemovedVersion } from './versionRemoval';

/**
 * The published file versions of an edited video, each of which the edit can delete. Deleting is part of the
 * proposal and follows the review policy; removing the last valid version archives the video and always needs a
 * Moderator's or Administrator's decision. The preview states the final consequence.
 */
export function RemovedVersions({
  item,
  onChange,
  error,
}: {
  item: ProposalItem;
  onChange: (item: ProposalItem) => void;
  error?: string;
}) {
  const record = useRecord(item.ref);
  const published = record.data?.versions ?? [];
  if (item.action !== 'edit' || item.type !== 'video' || published.length === 0) return null;
  const removed = new Set(item.removedVersions ?? []);
  const remaining = published.filter((version) => !removed.has(version.id)).length;
  const added = (item.versions ?? []).length;

  return (
    <fieldset className="removed-versions fieldset" aria-describedby="removed-versions-hint">
      <legend className="field-label">Published versions</legend>
      <p className="field-hint" id="removed-versions-hint">
        Select a version only to delete it from this video, for example when its OSHash belongs to
        another film. To report a wrong match without editing, use Report incorrect match on the
        video page.
      </p>
      {published.map((version, index) => {
        const name = version.label?.trim() || `Version ${index + 1}`;
        const details = technicalDetails(version);
        return (
          <Checkbox
            key={version.id}
            label={`Delete ${name}`}
            description={
              <>
                <code className="hash">{version.oshash}</code>
                {details.length > 0 && ` · ${details.join(' · ')}`}
                {` · ${version.confirmations} confirmations`}
              </>
            }
            checked={removed.has(version.id)}
            onChange={(event) =>
              onChange(withRemovedVersion(item, version.id, event.target.checked))
            }
          />
        );
      })}
      {error && <p className="field-error">{error}</p>}
      {removed.size > 0 && remaining === 0 && added === 0 && (
        <Notice tone="warning" title="This removes the video’s last valid version">
          When the change is published, the video is archived and leaves the catalog. A Moderator or
          Administrator must decide it. Add a replacement version above to keep the video published.
        </Notice>
      )}
    </fieldset>
  );
}
