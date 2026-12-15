import { useState } from 'react';
import { DEFAULT_LOGO_URL, shareLogoUrl, type ShareInfo } from '../api';

interface ShareLogoProps {
  share: Pick<ShareInfo, 'hasLogo'> | undefined;
  size?: number;
  className?: string;
}

/**
 * The share's logo, or the bundled share mark when no logo is set or the logo fails to load.
 * It is decorative: the share name always appears beside it.
 */
export function ShareLogo({ share, size = 32, className }: ShareLogoProps) {
  const wanted = shareLogoUrl(share);
  // Remember which address failed, so a replaced logo gets its own chance to load.
  const [failed, setFailed] = useState<string | null>(null);
  const src = failed === wanted ? DEFAULT_LOGO_URL : wanted;
  return (
    <img
      src={src}
      alt=""
      width={size}
      height={size}
      className={className}
      // An uploaded logo keeps its aspect ratio inside the square.
      style={{ objectFit: 'contain' }}
      onError={() => setFailed(wanted)}
    />
  );
}
