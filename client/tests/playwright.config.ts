import { defineConfig } from '@playwright/test'

function deploymentUrl() {
  const address = process.env.ESWE_TEST_URL
  if (!address) return undefined

  const url = new URL(address)
  if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.search || url.hash) {
    throw new Error('ESWE_TEST_URL must be an HTTP(S) origin with an optional deployment path')
  }
  url.pathname = `${url.pathname.replace(/\/+$/u, '')}/`
  return url.href
}

export default defineConfig({
  testDir: '.',
  testMatch: '*.spec.ts',
  outputDir: './test-results',
  forbidOnly: true,
  reporter: 'line',
  workers: 1,
  timeout: 240_000,
  expect: { timeout: 15_000 },
  use: {
    baseURL: deploymentUrl(),
    browserName: 'chromium',
    locale: 'en-US',
    reducedMotion: 'reduce',
    actionTimeout: 15_000,
    screenshot: 'only-on-failure',
    launchOptions: {
      executablePath: process.env.ESWE_TEST_CHROME_PATH || undefined,
      args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--disable-dev-shm-usage'],
    },
  },
})
