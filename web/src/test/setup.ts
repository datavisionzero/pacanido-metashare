import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';
import { setCsrfToken } from '../api/client';

afterEach(() => {
  cleanup();
  setCsrfToken(null);
  document.title = '';
  localStorage.clear();
});

// jsdom does not implement scrolling.
window.scrollTo = () => undefined;
