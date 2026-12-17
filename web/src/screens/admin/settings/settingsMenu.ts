import { useContext, useLayoutEffect } from 'react';
import type { SettingsGroup } from '../../../api';
import { SetSectionMenu } from '../../../app/shell/sectionMenu';

const sections = [
  { label: 'Share', ids: ['general', 'landing'] },
  { label: 'Members', ids: ['registration', 'security', 'member_profiles'] },
  { label: 'Catalog', ids: ['moderation', 'contributions', 'review', 'archive'] },
  { label: 'System', ids: ['email', 'api_access', 'audit'] },
];

export function settingsPath(id: string) {
  return `/admin/settings/${id.replaceAll('_', '-')}`;
}

export function groupTitle(group: SettingsGroup) {
  return group.id === 'audit' ? 'Audit log retention' : group.title;
}

export function useSettingsMenu(groups: SettingsGroup[], dirty: SettingsGroup[]) {
  const setMenu = useContext(SetSectionMenu);
  // Only publish navigation metadata. Keystrokes within a dirty group leave the menu alone.
  const dirtyIds = dirty.map((group) => group.id).join(',');
  useLayoutEffect(() => {
    const unsaved = new Set(dirtyIds.split(','));
    const remaining = new Map(groups.map((group) => [group.id, group]));
    const items = sections.map(({ label, ids }) => {
      const links = ids.flatMap((id) => {
        const group = remaining.get(id);
        if (!group) return [];
        remaining.delete(id);
        return [link(group)];
      });
      return { label, links };
    });
    function link(group: SettingsGroup) {
      return {
        to: settingsPath(group.id),
        label: groupTitle(group),
        unsaved: unsaved.has(group.id),
      };
    }
    // Server modules may register groups the web app does not know yet.
    if (remaining.size) items.push({ label: 'Other', links: [...remaining.values()].map(link) });
    setMenu({ parent: '/admin/settings', sections: items.filter((item) => item.links.length) });
    return () => setMenu(null);
  }, [setMenu, groups, dirtyIds]);
}
