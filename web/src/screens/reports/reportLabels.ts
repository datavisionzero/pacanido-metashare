import type { BadgeTone } from '../../components';
import type {
  ContentReviewArea,
  ContentSubjectKind,
  ContentReportStatus,
  RecordDocument,
  RecordType,
} from '../../api';
import { fieldLabel, typeLabel } from '../../lib/records';
import { fieldsOf, primaryField } from '../../lib/recordSchema';
import { isImageField } from '../../lib/artwork';

// Routes and readable texts of the community content report screens (decision record 0021). Incorrect OSHash matches
// keep their own screens under hashes/.

export const OWN_CONTENT_REPORTS_PATH = '/contributions/content-reports';
export const CONTENT_REPORTS_PATH = '/review/content-reports';
export const PROFILE_REPORTS_PATH = '/admin/profile-reports';

export function ownContentReportPath(id: string): string {
  return `${OWN_CONTENT_REPORTS_PATH}/${encodeURIComponent(id)}`;
}

/** The queue of an area: Review for catalog content, Administration for member profiles. */
export function queuePath(area: ContentReviewArea): string {
  return area === 'catalog' ? CONTENT_REPORTS_PATH : PROFILE_REPORTS_PATH;
}

/** One reported subject. Subject keys contain colons, so they are encoded as one segment. */
export function subjectPath(area: ContentReviewArea, subjectKey: string): string {
  return `${queuePath(area)}/${encodeURIComponent(subjectKey)}`;
}

/** The decisions of an area, optionally one decision highlighted. */
export function decisionsPath(area: ContentReviewArea, decisionId?: string): string {
  const base = `${queuePath(area)}?tab=decisions`;
  return decisionId ? `${base}&decision=${encodeURIComponent(decisionId)}` : base;
}

/** A record as reviewers inspect it, unfiltered, with its restrictions and decisions. */
export function inspectRecordPath(recordId: string): string {
  return `${CONTENT_REPORTS_PATH}/records/${encodeURIComponent(recordId)}`;
}

export const REPORT_STATUS: Record<
  ContentReportStatus,
  { label: string; tone: BadgeTone; detail: string }
> = {
  open: {
    label: 'Open',
    tone: 'warning',
    detail: 'A reviewer has not decided yet. Nothing changed while the report is open.',
  },
  dismissed: {
    label: 'Dismissed',
    tone: 'neutral',
    detail: 'A reviewer kept the content as it was.',
  },
  hidden: {
    label: 'Content hidden',
    tone: 'success',
    detail: 'A reviewer hid the reported content from members.',
  },
  closed: {
    label: 'Closed',
    tone: 'neutral',
    detail: 'The report closed without a decision, for example because the content was removed.',
  },
};

export const KIND_LABELS: Record<ContentSubjectKind, string> = {
  record: 'Whole record',
  field: 'Field',
  image: 'Image',
  profile: 'Member profile',
};

/** A readable field name for a record type, with the primary name called by its type's word. */
export function reportFieldLabel(field: string, type?: RecordType): string {
  if (type && field === primaryField(type)) return type === 'video' ? 'Title' : 'Name';
  if (field === 'credits') return 'People';
  return fieldLabel(field);
}

export interface SubjectNames {
  kind: ContentSubjectKind;
  field?: string;
  username?: string;
  recordType?: RecordType;
  /** The record's title when the viewer may see it. */
  title?: string | null;
}

/** One line naming the reported item, such as “Description of Harbor at dawn” or “Profile of rhea”. */
export function subjectText(subject: SubjectNames): string {
  const record = subject.title
    ? `“${subject.title}”`
    : subject.recordType
      ? `a ${typeLabel(subject.recordType).toLowerCase()}`
      : 'a record';
  switch (subject.kind) {
    case 'record':
      return `The record ${record}`;
    case 'field':
      return `${reportFieldLabel(subject.field ?? '', subject.recordType)} of ${record}`;
    case 'image':
      return subject.title ? `An image of ${record}` : 'An image';
    case 'profile':
      return `The profile of ${subject.username ?? 'a member'}`;
  }
}

/** What a hide decision does, stated before the reviewer confirms it. */
export function hideConsequence(
  kind: ContentSubjectKind,
  options: { field?: string; recordType?: RecordType; imagePurpose?: string; fields?: string[] },
): string[] {
  switch (kind) {
    case 'record': {
      if (options.fields && options.fields.length > 0) {
        const names = options.fields.map((f) => reportFieldLabel(f, options.recordType));
        const label = options.recordType ? primaryField(options.recordType) : 'title';
        return [
          `Members no longer see these fields: ${names.join(', ')}. The rest of the record stays available.`,
          ...(options.fields.includes(label)
            ? [
                'The primary title or name is among them, so the whole record is withheld from members.',
              ]
            : []),
        ];
      }
      return [
        'Members no longer find or open this record: it is left out of browsing, search, links from other records, and both APIs.',
        'Records that link to it stay available without the link.',
      ];
    }
    case 'field': {
      const label = options.recordType ? primaryField(options.recordType) : 'title';
      const lines = [
        `Members no longer see the reported value of “${reportFieldLabel(options.field ?? '', options.recordType)}”. The rest of the record stays available.`,
      ];
      if (options.field === label || options.field === 'title' || options.field === 'name') {
        lines.push(
          'This is the title or name of the record. Hiding it withholds the whole record from members, because it cannot be shown without it.',
        );
      }
      lines.push(
        'Edits, restoration, and reactivation cannot bring the hidden value back. A new value replaces it.',
      );
      return lines;
    }
    case 'image':
      return [
        options.imagePurpose === 'video'
          ? 'This image use disappears from the video: if it is the cover, the cover is removed while the video and the rest of its gallery stay.'
          : 'This image use disappears from the record. The record itself stays available.',
        'Its old address and thumbnail answer “not found”. The same picture used elsewhere under another image ID stays available there.',
      ];
    case 'profile':
      return [
        'Other members no longer see this member’s display name or current profile picture.',
        'The member’s role and sign-in status stay unchanged.',
      ];
  }
}

export const DISMISS_CONSEQUENCE =
  'Nothing changes for members. The reports close and the reporters see your reason. Members can report the content again later.';

const PROFILE_SLOT = /^(externalId|customInteger|customString|customBoolean)\d+$/;

export function filled(value: unknown): boolean {
  if (value === null || value === undefined) return false;
  if (typeof value === 'string') return value.trim() !== '';
  if (Array.isArray(value)) return value.length > 0;
  return true;
}

/** The fields of a record a member can report: every non-image field that holds a value, in display order. */
export function reportableFields(type: RecordType, document: RecordDocument): string[] {
  const known = fieldsOf(type)
    .map((field) => field.name)
    .filter((name) => filled(document[name]));
  const slots = Object.keys(document)
    .filter((name) => PROFILE_SLOT.test(name) && filled(document[name]))
    .sort();
  return [...known, ...slots].filter((name) => !isImageField(name));
}

const RESTRICTION_CODES = new Set(['image_hidden', 'content_hidden', 'record_hidden']);

/** A sentence for restoration refusals caused by restricted content, without naming the content. */
export function restrictionRefusal(obstacles: readonly { code: string }[]): string | null {
  return obstacles.some((obstacle) => RESTRICTION_CODES.has(obstacle.code))
    ? 'This revision holds restricted content that a reviewer hid after a content report. Restoration cannot bring restricted content back.'
    : null;
}
