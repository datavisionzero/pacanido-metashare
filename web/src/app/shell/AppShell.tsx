import { useCallback, useEffect, useState } from 'react';
import { Link, Outlet, useLocation } from 'react-router';
import { Bell, Menu as MenuIcon, Plus } from 'lucide-react';
import {
  ButtonLink,
  Dialog,
  IconButton,
  IconLink,
  MemberLinkContext,
  ShareLogo,
  memberProfilePath,
} from '../../components';
import { ADD_ACTION, canAdd } from '../navigation';
import { shareDisplayName, useShare, useSignedInMember } from '../useSession';
import { AccessNotice } from './AccessNotice';
import { AccountMenu } from './AccountMenu';
import { Navigation } from './Navigation';
import { RestoreReviewBanner } from './RestoreReviewBanner';
import { SearchBox } from './SearchBox';
import { useUnreadCount } from './useUnreadCount';
import './AppShell.css';

/** The signed-in frame: brand, header with search and account, navigation, and content. */
export function AppShell() {
  const share = useShare();
  const member = useSignedInMember();
  const location = useLocation();
  const unread = useUnreadCount();
  const [menuOpen, setMenuOpen] = useState(false);
  const shareName = shareDisplayName(share);
  const profiles = share.communityProfiles === true;
  const memberLink = useCallback(
    (username: string) => (profiles ? memberProfilePath(username) : null),
    [profiles],
  );

  useEffect(() => {
    window.scrollTo(0, 0);
  }, [location.pathname]);

  // The solid accent belongs to Add on Browse. Elsewhere the page has its own main action.
  const addProminent = location.pathname.startsWith('/browse');

  return (
    <MemberLinkContext value={memberLink}>
      <div className="shell">
        <a className="skip-link" href="#main">
          Skip to content
        </a>

        <Link to="/" className="shell-brand">
          <ShareLogo share={share} size={32} />
          <span>{shareName}</span>
        </Link>

        <header className="shell-header">
          <IconButton
            className="shell-menu-button"
            label="Open navigation"
            icon={<MenuIcon />}
            onClick={() => setMenuOpen(true)}
            aria-haspopup="dialog"
          />
          <Link to="/" className="shell-compact-brand">
            <ShareLogo share={share} size={26} />
            <span>{shareName}</span>
          </Link>
          <SearchBox />
          <div className="shell-actions">
            {canAdd(member.role) && (
              <ButtonLink
                to={ADD_ACTION.to}
                variant={addProminent ? 'primary' : 'secondary'}
                icon={<Plus />}
                className="shell-add"
              >
                {ADD_ACTION.label}
              </ButtonLink>
            )}
            <IconLink
              to="/notifications"
              label={unread > 0 ? `Notifications, ${unread} unread` : 'Notifications'}
              icon={<Bell />}
              badge={unread > 0 ? (unread > 99 ? '99+' : unread) : undefined}
              className="shell-bell"
            />
            <AccountMenu member={member} />
          </div>
        </header>

        <nav className="shell-nav" aria-label="Main">
          <Navigation role={member.role} />
        </nav>

        <main id="main" className="shell-main" tabIndex={-1}>
          <RestoreReviewBanner />
          <AccessNotice />
          <Outlet />
        </main>

        <Dialog
          open={menuOpen}
          onClose={() => setMenuOpen(false)}
          title={shareName}
          placement="start"
          className="shell-drawer"
        >
          <nav aria-label="Main">
            <Navigation role={member.role} onNavigate={() => setMenuOpen(false)} />
          </nav>
        </Dialog>
      </div>
    </MemberLinkContext>
  );
}
