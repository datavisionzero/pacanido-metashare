import { useCallback, useMemo, useState } from 'react';
import { useRecords, type ProposalItem, type RecordType } from '../../api';
import { itemTitle } from '../../lib/proposal';
import { documentTitle } from '../../lib/records';
import { linksOf } from '../../lib/recordSchema';

export interface LinkName {
  name: string;
  type?: RecordType;
  /** Set when the linked record is part of this proposal. */
  inProposal?: 'new' | 'edit' | 'reactivate';
}

export type NameOf = (id: string) => LinkName | null;

/**
 * Names for every record a proposal links to: records of the proposal by their current title,
 * published records by their published name. Names chosen in a link picker are known at once.
 */
export function useProposalNames(items: readonly ProposalItem[]) {
  const [chosen, setChosen] = useState<ReadonlyMap<string, LinkName>>(new Map());
  const refs = useMemo(() => new Set(items.map((item) => item.ref)), [items]);
  const published = useMemo(
    () =>
      [
        ...new Set(
          items.flatMap((item) => linksOf(item.type, item.document).map((link) => link.id)),
        ),
      ].filter((id) => !refs.has(id)),
    [items, refs],
  );
  const { records } = useRecords(published);

  const nameOf: NameOf = useCallback(
    (id: string) => {
      const item = items.find((candidate) => candidate.ref === id);
      if (item) {
        return {
          name: itemTitle(item) || 'Untitled',
          type: item.type,
          inProposal:
            item.action === 'create' ? 'new' : item.action === 'reactivate' ? 'reactivate' : 'edit',
        };
      }
      const record = records.get(id);
      if (record) return { name: documentTitle(record.document), type: record.type };
      return chosen.get(id) ?? null;
    },
    [chosen, items, records],
  );

  const remember = useCallback((id: string, name: string, type: RecordType) => {
    setChosen((current) => new Map(current).set(id, { name, type }));
  }, []);

  return { nameOf, remember };
}
