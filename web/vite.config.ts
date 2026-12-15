import { cpSync, existsSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import react from '@vitejs/plugin-react';
import { loadEnv, type Plugin } from 'vite';
import { defineConfig } from 'vitest/config';

const apiDocsSource = fileURLToPath(new URL('../docs/api', import.meta.url));

/**
 * Publishes docs/api/ (both API contracts, the guides, and the examples) with the web app at /api-docs/, so every
 * release serves the documentation of its own version (decision record 0024). The build fails without the folder,
 * so an image can never ship without it.
 */
function apiDocs(): Plugin {
  let outDir = '';
  return {
    name: 'metashare-api-docs',
    configResolved(config) {
      outDir = path.resolve(config.root, config.build.outDir);
    },
    writeBundle() {
      if (!existsSync(apiDocsSource)) {
        throw new Error(`The API documentation was not found at ${apiDocsSource}.`);
      }
      cpSync(apiDocsSource, path.join(outDir, 'api-docs'), { recursive: true });
    },
    configureServer(server) {
      server.middlewares.use('/api-docs', (request, response, next) => {
        const relative = decodeURIComponent((request.url ?? '/').split('?')[0] ?? '/');
        const file = path.resolve(apiDocsSource, `.${relative}`);
        if (
          !file.startsWith(apiDocsSource + path.sep) ||
          !existsSync(file) ||
          !statSync(file).isFile()
        ) {
          next();
          return;
        }
        response.setHeader(
          'Content-Type',
          file.endsWith('.json') ? 'application/json' : 'text/plain; charset=utf-8',
        );
        response.end(readFileSync(file));
      });
    },
  };
}

// The dev server forwards /api to the ASP.NET Core server.
// Override the target with METASHARE_API_PROXY, for example in web/.env.local.
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const apiTarget = env.METASHARE_API_PROXY || 'http://localhost:5080';

  return {
    plugins: [react(), apiDocs()],
    build: {
      outDir: 'dist',
      emptyOutDir: true,
      sourcemap: true,
      rolldownOptions: {
        output: {
          // Libraries change less often than the app, so browsers keep them cached across updates.
          codeSplitting: { groups: [{ name: 'vendor', test: /node_modules/ }] },
        },
      },
    },
    server: {
      port: 5173,
      proxy: {
        '/api': { target: apiTarget, changeOrigin: false },
      },
    },
    test: {
      environment: 'jsdom',
      setupFiles: ['./src/test/setup.ts'],
      css: false,
      restoreMocks: true,
      unstubGlobals: true,
    },
  };
});
