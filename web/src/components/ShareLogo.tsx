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
  const [failed, setFailed] = useState(false);
  const src = failed ? DEFAULT_LOGO_URL : shareLogoUrl(share);
  return (
    <img
      src={src}
      alt=""
      width={size}
      height={size}
      className={className}
      onError={() => setFailed(true)}
    />
  );
}
