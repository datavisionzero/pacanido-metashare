import { ChevronDown, Plus, RotateCcw } from 'lucide-react';
import { ButtonLink, Menu } from '../../components';
import { COLLECTIONS, type CollectionInfo, typeLabel } from '../../lib/records';

export function BrowseAdd({ collection, query }: { collection: CollectionInfo; query: string }) {
  return (
    <div className="browse-add">
      <ButtonLink
        to={'/add/' + collection.type}
        state={query ? { existingSearch: query } : null}
        variant="primary"
        icon={<Plus />}
      >
        Add {collection.singular}
      </ButtonLink>
      <Menu
        label="Add another record type"
        triggerClassName="add-options"
        trigger={<ChevronDown />}
        items={[
          ...COLLECTIONS.filter((item) => item !== collection).map(({ type }) => ({
            key: type,
            label: typeLabel(type),
            to: '/add/' + type,
          })),
          {
            key: 'reactivate',
            label: 'Reactivate an archived record',
            icon: <RotateCcw />,
            to: '/add/reactivation',
          },
        ]}
      />
    </div>
  );
}
