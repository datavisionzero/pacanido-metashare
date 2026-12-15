import { useState } from 'react';
import { Ellipsis, Flag } from 'lucide-react';
import type { RecordView } from '../../api';
import { Button, Menu } from '../../components';
import { documentTitle, typeLabel } from '../../lib/records';
import { filled, reportableFields } from './reportLabels';
import { ReportContentDialog, type ReportTarget } from './ReportContentDialog';
import './ContentReports.css';

// The Report action in context (vision: community content reports): in the overflow menu of a record, beside a
// section such as a person's details, in the image viewer, and on a member profile. Every signed-in member, Readers
// included, can report. The server identifies the item again and refuses anything the member cannot see.

/** The overflow menu of a record page with **Report…**, for every member. */
export function RecordReportMenu({ record }: { record: RecordView }) {
  const [target, setTarget] = useState<ReportTarget | null>(null);
  const singular = typeLabel(record.type).toLowerCase();
  return (
    <>
      <Menu
        label={`More actions for this ${singular}`}
        triggerClassName="icon-button"
        trigger={<Ellipsis aria-hidden="true" />}
        items={[
          {
            key: 'report',
            label: `Report this ${singular}…`,
            icon: <Flag aria-hidden="true" />,
            onSelect: () =>
              setTarget({
                kind: 'record',
                recordId: record.id,
                recordType: record.type,
                title: documentTitle(record.document),
                fields: reportableFields(record.type, record.document),
                allowWhole: true,
              }),
          },
        ]}
      />
      <ReportContentDialog target={target} onClose={() => setTarget(null)} />
    </>
  );
}

/** A quiet **Report** button beside a section, offering the section's fields that hold a value. */
export function ReportSectionButton({
  record,
  fields,
  section,
}: {
  record: RecordView;
  fields: readonly string[];
  /** The section's heading, for the accessible name. */
  section: string;
}) {
  const [target, setTarget] = useState<ReportTarget | null>(null);
  const available = fields.filter((name) => filled(record.document[name]));
  if (available.length === 0) return null;
  return (
    <>
      <Button
        variant="quiet"
        size="small"
        icon={<Flag />}
        className="report-section-button"
        aria-label={`Report ${section.toLowerCase()}`}
        onClick={() =>
          setTarget({
            kind: 'record',
            recordId: record.id,
            recordType: record.type,
            title: documentTitle(record.document),
            fields: available,
            field: available[0],
            allowWhole: false,
          })
        }
      >
        Report
      </Button>
      <ReportContentDialog target={target} onClose={() => setTarget(null)} />
    </>
  );
}

/** **Report image** for the image viewer, the cover, a portrait, or a logo. */
export function ReportImageButton({
  imageId,
  title,
  label,
}: {
  imageId: string;
  /** The record's title. */
  title: string;
  /** What the image is, such as “Cover” or “Gallery image 2”. */
  label: string;
}) {
  const [target, setTarget] = useState<ReportTarget | null>(null);
  return (
    <>
      <Button
        variant="quiet"
        size="small"
        icon={<Flag />}
        onClick={() => setTarget({ kind: 'image', imageId, title, label })}
      >
        Report image
      </Button>
      <ReportContentDialog target={target} onClose={() => setTarget(null)} />
    </>
  );
}

/** **Report profile** wherever another member's profile is shown. */
export function ReportProfileButton({ username }: { username: string }) {
  const [target, setTarget] = useState<ReportTarget | null>(null);
  return (
    <>
      <Button
        variant="quiet"
        icon={<Flag />}
        onClick={() => setTarget({ kind: 'profile', username })}
      >
        Report profile
      </Button>
      <ReportContentDialog target={target} onClose={() => setTarget(null)} />
    </>
  );
}
