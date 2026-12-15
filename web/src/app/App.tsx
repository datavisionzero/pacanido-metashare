import { useState, type ReactNode } from 'react';
import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { createQueryClient, useBootstrap } from '../api';
import { LoadingState, ServiceFailureState, ToastProvider } from '../components';
import { ErrorBoundary } from './ErrorBoundary';
import { LimitedRoutes, SetupRoutes, SignedInRoutes, SignedOutRoutes } from './routes';
import { SignedInMemberContext } from './useSession';

/**
 * Decides between setup, the signed-out landing page, a limited session, and the signed-in shell
 * from GET /api/web/bootstrap.
 */
export function Boot() {
  const bootstrap = useBootstrap();

  if (bootstrap.data) {
    if (bootstrap.data.setup === 'pending') return <SetupRoutes />;
    if (!bootstrap.data.session) return <SignedOutRoutes />;
    // A limited session reaches only one step, such as email verification, until it is complete.
    const limitedTo = bootstrap.data.access?.limitedTo;
    return (
      <SignedInMemberContext value={bootstrap.data.session.member}>
        {limitedTo ? <LimitedRoutes reason={limitedTo} /> : <SignedInRoutes />}
      </SignedInMemberContext>
    );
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

/**
 * A data router with one catch-all route: <Boot> renders the route tree for the current state.
 * The data router is needed for navigation blocking, which guards unsaved editor changes.
 */
function createRouter() {
  return createBrowserRouter([
    {
      path: '*',
      element: (
        <ErrorBoundary>
          <Boot />
        </ErrorBoundary>
      ),
    },
  ]);
}

export function App() {
  const [client] = useState(createQueryClient);
  const [router] = useState(createRouter);
  return (
    <AppProviders client={client}>
      <RouterProvider router={router} />
    </AppProviders>
  );
}
