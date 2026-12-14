import { useId } from 'react';
import { NavLink } from 'react-router';
import type { Role } from '../../api';
import { HELP_ITEM, navigationFor, type NavItem } from '../navigation';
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
  const prefix = useId();
  return (
    <div className="nav">
      {groups.map((group) => {
        const headingId = `${prefix}-${group.id}`;
        return (
          <div className="nav-group" key={group.id}>
            {group.label && (
              <h2 className="nav-group-heading" id={headingId}>
                {group.label}
              </h2>
            )}
            <ul aria-labelledby={group.label ? headingId : undefined}>
              {group.items.map((item) => (
                <NavEntry key={item.to} item={item} onNavigate={onNavigate} />
              ))}
            </ul>
          </div>
        );
      })}
      <ul className="nav-help">
        <NavEntry item={HELP_ITEM} onNavigate={onNavigate} />
      </ul>
    </div>
  );
}
