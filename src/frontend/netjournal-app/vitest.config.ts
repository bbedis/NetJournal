import { defineConfig } from 'vitest/config';
import path from 'path';

export default defineConfig({
  resolve: {
    alias: [
      {
        find: /^@angular\/core$/,
        replacement: path.resolve(__dirname, 'src/test-shim.ts'),
        customResolver(source, importer) {
          if (importer && importer.includes('test-shim.ts')) {
            return path.resolve(__dirname, 'node_modules/@angular/core');
          }
          return null;
        }
      },
      { find: '@core', replacement: path.resolve(__dirname, 'src/app/core') },
      { find: '@shared', replacement: path.resolve(__dirname, 'src/app/shared') },
      { find: '@features', replacement: path.resolve(__dirname, 'src/app/features') },
    ]
  },
  test: {
    globals: true,
    environment: 'jsdom',
    setupFiles: ['src/test.ts'],
    include: ['src/**/*.spec.ts'],
    exclude: [
      '**/node_modules/**',
      '**/e2e/**',
      '**/.index.build.ts',
    ],
  },
});
