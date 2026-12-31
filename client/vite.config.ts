import { fileURLToPath } from 'node:url'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  base: './',
  build: {
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            { name: 'react', test: /node_modules[\\/](react|react-dom|react-router|scheduler)[\\/]/u },
            {
              name: 'fluent-system',
              test: /node_modules[\\/](@griffel|tabster|@floating-ui|@fluentui[\\/](tokens|react-(provider|utilities|positioning|portal|theme|tabster|shared-contexts)))[\\/]/u,
            },
            { name: 'fluent-controls', test: /node_modules[\\/]@fluentui[\\/]/u },
          ],
        },
      },
    },
  },
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: { '#@': fileURLToPath(new URL('./src', import.meta.url)) },
  },
  define: {
    'import.meta.env.VITE_BUILD_DATE': JSON.stringify(new Date().toISOString().slice(0, 10)),
  },
})
