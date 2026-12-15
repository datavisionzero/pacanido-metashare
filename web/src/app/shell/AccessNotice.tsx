import { useLocation } from 'react-router';
import { ButtonLink, Notice } from '../../components';
import { useWritePause } from '../useSession';

/**
 * The persistent notice of a read-only restriction: the member can browse, but changes wait for an acknowledgment.
 * It stays on every page until the member acknowledges, except on the page where they do so.
 */
export function AccessNotice() {
  const pause = useWritePause();
  const location = useLocation();
  if (!pause || location.pathname === '/help/acknowledgments') return null;
  return (
    <Notice
      tone="warning"
      className="access-notice"
      actions={
        <ButtonLink to="/help/acknowledgments" variant="secondary" size="small">
          Read and acknowledge
        </ButtonLink>
      }
    >
      {pause} You can still browse and search.
    </Notice>
  );
}
