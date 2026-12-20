import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

// The built UI is served by the DevEcho server under its admin path (e.g. /admin/), so:
// - assets use relative URLs (base './'); the server sets <base href> to the admin path,
// - the build goes straight into DevEcho.Server/wwwroot.
// In development, /api is proxied to the DevEcho server's admin API, so the UI never needs CORS.
// Override the target with DEVECHO_API_URL.
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '')
  const target = env.DEVECHO_API_URL ?? 'http://localhost:5080/admin/api'
  return {
    plugins: [react()],
    base: './',
    build: {
      outDir: '../DevEcho.Server/wwwroot',
      emptyOutDir: true,
      chunkSizeWarningLimit: 1000,
    },
    server: {
      port: 5173,
      // Guides are Markdown files in ../docs/guides, outside this folder.
      fs: { allow: ['..'] },
      proxy: {
        '/api': {
          target,
          changeOrigin: true,
          rewrite: (path) => path.replace(/^\/api/, ''),
        },
      },
    },
  }
})
