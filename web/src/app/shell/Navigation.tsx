import { ArrowLeft, ChevronRight, ListChecks, Settings } from 'lucide-react';
import { useState } from 'react';
import { NavLink, useLocation } from 'react-router';
import type { Role } from '../../api';
import { HELP_ITEM, navigationFor, type NavGroup, type NavItem } from '../navigation';
import './Navigation.css';

interface NavigationProps {
  role: Role;
  /** Called after a destination is chosen, used to close the menu on small screens. */
  onNavigate?: () => void;
}

function NavEntry({ item, onNavigate }: { item: NavItem; onNavigate?: () => void }) {
  const Icon = item.icon;
  return (
    <li>
      <NavLink
        to={item.to}
        end={item.end}
        className={({ isActive }) => (isActive ? 'nav-link nav-link-current' : 'nav-link')}
        onClick={onNavigate}
      >
        <Icon aria-hidden="true" />
        <span>{item.label}</span>
      </NavLink>
    </li>
  );
}

/** The main navigation. Shows only destinations the member's role can open. */
export function Navigation({ role, onNavigate }: NavigationProps) {
  const groups = navigationFor(role);

  const { pathname } = useLocation();
  const [area, setArea] = useState<NavGroup['id']>(() => {
    if (/^\/admin(?:\/|$)/.test(pathname)) return 'administration';
    if (pathname.startsWith('/review/')) return 'review';
    return 'main';
  });
  const current = groups.find((group) => group.id === area) ?? groups[0];
  if (!current) return null;
  const sections =
    current.id === 'administration' ? [undefined, 'Community', 'Catalog', 'System'] : [undefined];
  return (
    <div className="nav">
      {current.id !== 'main' && (
        <button className="nav-link nav-back" onClick={() => setArea('main')}>
          <ArrowLeft aria-hidden="true" />
          Main menu
        </button>
      )}
      {sections.map((section) => {
        const label = section ?? current.label;
        return (
          <div key={section ?? current.id} className="nav-group">
            {label && <h2 className="nav-group-heading">{label}</h2>}
            <ul aria-label={label}>
              {current.items
                .filter((item) => item.section === section)
                .map((item) => (
                  <NavEntry key={item.to} item={item} onNavigate={onNavigate} />
                ))}
            </ul>
          </div>
        );
      })}
      {current.id === 'main' && groups.length > 1 && (
        <div className="nav-group nav-areas">
          {groups.slice(1).map((group) => {
            const Icon = group.id === 'review' ? ListChecks : Settings;
            return (
              <button key={group.id} className="nav-link" onClick={() => setArea(group.id)}>
                <Icon aria-hidden="true" />
                {group.label}
                <ChevronRight aria-hidden="true" />
              </button>
            );
          })}
        </div>
      )}
      <ul className="nav-help">
        <NavEntry item={HELP_ITEM} onNavigate={onNavigate} />
      </ul>
    </div>
  );
}
