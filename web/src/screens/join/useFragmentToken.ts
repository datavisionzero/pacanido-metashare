import { useEffect, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';

/** Reads the invitation token from the URL fragment. Fragments never reach the server. */
function tokenFromHash(hash: string): string | null {
  const raw = hash.replace(/^#/, '').trim();
  if (!raw) return null;
  try {
    return decodeURIComponent(raw);
  } catch {
    return raw;
  }
}

/**
 * Returns the token from the URL fragment once, then removes the fragment from the address bar
 * so the token does not linger in the visible URL or history entry. The token stays in memory only.
 */
export function useFragmentToken(): string | null {
  const location = useLocation();
  const navigate = useNavigate();
  const [token] = useState(() => tokenFromHash(location.hash));

  useEffect(() => {
    if (location.hash) {
      void navigate({ pathname: location.pathname, search: location.search }, { replace: true });
    }
  }, [location.hash, location.pathname, location.search, navigate]);

  return token;
}
