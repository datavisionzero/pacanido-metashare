import { useEffect, useState } from 'react';
import { Dialog } from '../../components';
import { SearchBox } from './SearchBox';

/** Slash focuses the local search. The catalog shortcut always searches across record types. */
export function CatalogShortcut() {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    function shortcut(event: KeyboardEvent) {
      const catalog = (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k';
      const slash = event.key === '/' && !event.metaKey && !event.ctrlKey;
      if (
        event.defaultPrevented ||
        event.altKey ||
        (!catalog && !slash) ||
        document.querySelector('dialog[open]')
      )
        return;
      if (
        slash &&
        event.target instanceof HTMLElement &&
        (event.target.isContentEditable || event.target.matches('input,textarea,select'))
      )
        return;
      event.preventDefault();
      const field = document.querySelector<HTMLInputElement>(
        catalog ? 'main .search-box input' : 'main input[type="search"]:enabled',
      );
      if (field) field.focus();
      else setOpen(true);
    }
    document.addEventListener('keydown', shortcut);
    return () => document.removeEventListener('keydown', shortcut);
  }, []);
  return (
    <Dialog
      open={open}
      onClose={() => setOpen(false)}
      title="Search the catalog"
      className="catalog-dialog"
    >
      <SearchBox onNavigate={() => setOpen(false)} />
    </Dialog>
  );
}
