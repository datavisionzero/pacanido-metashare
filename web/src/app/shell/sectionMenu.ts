import { createContext } from 'react';

export interface SectionMenu {
  parent: string;
  sections: {
    label: string;
    links: { to: string; label: string; unsaved: boolean }[];
  }[];
}

/** A page can replace the current sidebar menu in both the desktop shell and the drawer. */
export const SetSectionMenu = createContext<(menu: SectionMenu | null) => void>(() => {});
