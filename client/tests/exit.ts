import { expect, type Page } from '@playwright/test'

export function pauseButton(page: Page, name: 'Resume' | 'Save & Exit' | 'Exit') {
  return page.locator('.game-overlay').getByRole('button', { name, exact: true })
}

export async function requestExit(page: Page, action: 'click' | 'tap' = 'click') {
  await pauseButton(page, 'Exit')[action]()
  const dialog = page.getByRole('alertdialog', { name: 'Exit game?' })
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused()
  await expect(dialog.getByRole('button', { name: 'Save & Exit' })).toBeEnabled()
  return dialog
}

export async function exitWithoutSaving(page: Page, action: 'click' | 'tap' = 'click') {
  const dialog = await requestExit(page, action)
  await dialog.getByRole('button', { name: 'Exit without saving' })[action]()
  await expect(dialog).not.toBeAttached()
}
