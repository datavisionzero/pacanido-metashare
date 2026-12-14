import type { ReactNode } from 'react';
import { ShareLogo } from '../components';
import { shareDisplayName, useShare } from './useSession';
import './PublicLayout.css';

interface PublicLayoutProps {
  children: ReactNode;
  /** Wider column for multi-field forms such as setup. */
  wide?: boolean;
  /** Hide the share identity, for example before setup names the share. */
  showIdentity?: boolean;
}

/** The centered frame for pages shown before sign-in: setup, sign-in, and registration. */
export function PublicLayout({ children, wide = false, showIdentity = true }: PublicLayoutProps) {
  const share = useShare();
  return (
    <div className="public">
      <main className={wide ? 'public-column public-column-wide' : 'public-column'}>
        {showIdentity && (
          <div className="public-identity">
            <ShareLogo share={share} size={56} />
            <p className="public-share-name">{shareDisplayName(share)}</p>
          </div>
        )}
        <div className="public-card">{children}</div>
      </main>
    </div>
  );
}
