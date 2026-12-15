import { Component, type ErrorInfo, type ReactNode } from 'react';
import { TriangleAlert } from 'lucide-react';
import { Button, EmptyState } from '../components';

interface ErrorBoundaryState {
  failed: boolean;
}

/**
 * The last line of defense against a rendering error. Instead of a blank page the member sees what
 * happened and can reload. Nothing about the error is sent anywhere.
 */
export class ErrorBoundary extends Component<{ children: ReactNode }, ErrorBoundaryState> {
  override state: ErrorBoundaryState = { failed: false };

  static getDerivedStateFromError(): ErrorBoundaryState {
    return { failed: true };
  }

  override componentDidCatch(error: unknown, info: ErrorInfo): void {
    // Only the error's kind and the component stack: a message can quote values from the page, such as an OSHash.
    const kind = error instanceof Error ? error.name : typeof error;
    console.error(`Metashare could not render this page (${kind}).`, info.componentStack);
  }

  override render() {
    if (!this.state.failed) return this.props.children;
    return (
      <main className="full-page-state">
        <EmptyState
          icon={<TriangleAlert />}
          headingLevel={1}
          title="Something went wrong"
          actions={
            <Button variant="primary" onClick={() => window.location.reload()}>
              Reload the page
            </Button>
          }
        >
          <p>This page stopped working. Reloading usually fixes it. Saved work is kept.</p>
        </EmptyState>
      </main>
    );
  }
}
