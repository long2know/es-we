import { readFile, writeFile } from 'node:fs/promises'
import { applyPatch, parsePatch, reversePatch } from 'diff'

for (const dependency of ['goodcodes-parser', 'selector-set', 'spatial-navigation-ts']) {
  const diff = await readFile(new URL(`${dependency}.patch`, import.meta.url), 'utf8')
  for (const patch of parsePatch(diff)) {
    const file = new URL(`../node_modules/${dependency}/${patch.newFileName.slice(2)}`, import.meta.url)
    const original = patch.oldFileName === '/dev/null' ? '' : await readFile(file, 'utf8')
    const updated = applyPatch(original, patch)
    if (updated === false) {
      if (applyPatch(original, reversePatch(patch)) !== false) {
        continue
      }
      throw new Error(`Failed to patch ${dependency}/${patch.newFileName}`)
    }
    await writeFile(file, updated)
  }
}
