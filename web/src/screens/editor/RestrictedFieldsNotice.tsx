import { useRecords, type ProposalItem } from '../../api';
import { Notice } from '../../components';
import { reportFieldLabel } from '../reports/reportLabels';

/**
 * Names the fields of an edited record whose content moderators have hidden. The server sends the field names only,
 * never the hidden content (decision record 0021), so the contributor understands why a field looks emptier than
 * expected and what an edit does with content they cannot see.
 */
export function RestrictedFieldsNotice({ item }: { item: ProposalItem }) {
  const { records } = useRecords(item.action === 'edit' ? [item.ref] : []);
  const fields = records.get(item.ref)?.restrictedFields ?? [];
  if (item.action !== 'edit' || fields.length === 0) return null;
  const names = fields.map((field) => reportFieldLabel(field, item.type));
  return (
    <Notice tone="info" title="Moderators have hidden some content of this record">
      <p>Affected fields: {names.join(', ')}.</p>
      <p>
        You cannot see the hidden content, and your edit keeps it. Leaving such a field empty keeps
        a hidden value. A new value replaces it.
      </p>
    </Notice>
  );
}
