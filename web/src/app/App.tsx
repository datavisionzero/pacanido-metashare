import { useState, type ReactNode } from 'react';
import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { BrowserRouter } from 'react-router';
import { createQueryClient, useBootstrap } from '../api';
import { LoadingState, ServiceFailureState, ToastProvider } from '../components';
import { SetupRoutes, SignedInRoutes, SignedOutRoutes } from './routes';

/**
 * Decides between setup, the signed-out landing page, and the signed-in shell from
 * GET /api/web/bootstrap.
 */
export function Boot() {
  const bootstrap = useBootstrap();

  if (bootstrap.data) {
    if (bootstrap.data.setup === 'pending') return <SetupRoutes />;
    if (!bootstrap.data.session) return <SignedOutRoutes />;
    return <SignedInRoutes />;
  }

  return (
    <main className="full-page-state">
      {bootstrap.isError ? (
        <ServiceFailureState
          headingLevel={1}
          error={bootstrap.error}
          onRetry={() => void bootstrap.refetch()}
          retrying={bootstrap.isFetching}
        />
      ) : (
        <LoadingState label="Loading Metashare" />
      )}
    </main>
  );
}

/** Providers shared by the app and by tests. */
export function AppProviders({ client, children }: { client: QueryClient; children: ReactNode }) {
  return (
    <QueryClientProvider client={client}>
      <ToastProvider>{children}</ToastProvider>
    </QueryClientProvider>
  );
}

export function App() {
  const [client] = useState(createQueryClient);
  return (
    <AppProviders client={client}>
      <BrowserRouter>
        <Boot />
      </BrowserRouter>
    </AppProviders>
  );
}
