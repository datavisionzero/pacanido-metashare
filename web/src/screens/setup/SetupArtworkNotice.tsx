import { useQuery } from '@tanstack/react-query';
import { api } from '../../api';
import { Notice } from '../../components';

/**
 * Whether setup turned catalog artwork on. Setup enables it when the operator configured object storage and the
 * connection test passed, and leaves it off otherwise. The share's public information says which happened; it is
 * read once here without replacing the app's own state, so the completion page stays until the Administrator
 * continues.
 */
export function SetupArtworkNotice() {
  const share = useQuery({
    queryKey: ['setup', 'completed-share'],
    queryFn: ({ signal }) => api.getBootstrap(signal),
    select: (bootstrap) => bootstrap.share,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
  if (!share.data) return null;
  return share.data.artworkEnabled ? (
    <Notice tone="success" title="Catalog artwork is on">
      The object storage connection passed its test, so members can add covers, galleries,
      portraits, and logos. Profile pictures are on as well.
    </Notice>
  ) : (
    <Notice tone="info" title="Catalog artwork is off">
      No verified object storage connection was found. The share works without it. To add images
      later, the operator configures the storage in the deployment configuration, and you test the
      connection and turn artwork on under Administration → Storage and artwork.
    </Notice>
  );
}
