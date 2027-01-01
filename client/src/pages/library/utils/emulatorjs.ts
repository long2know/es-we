import { cdnHost } from '#@/utils/isomorphic/cdn.ts'

const archives = {
  desmume2015: 'sha256-b0XafzcAfAppt9kUkLQ+gpTU1kLRzErJmbNBQW8c4T8=',
  puae: 'sha256-i1jXdiRMZQyHLcqvhpOi11/ZKlIZxyUM9b5fUXsR8bU=',
  virtualjaguar: 'sha256-WEvNnQ4FHsPP5pDTLlFs9nep/34gcRj0qMwUem4SPek=',
  yabause: 'sha256-qyU6wmO9mOMSTiykX/WB6XZzQm7Qbs7AAlMzBgzYEnw=',
}

export function isEmulatorJsCore(core: unknown): core is keyof typeof archives {
  return typeof core === 'string' && Object.hasOwn(archives, core)
}

interface Unpacker {
  callMain: (args: string[]) => number
  FS: {
    readFile: (name: string) => Uint8Array<ArrayBuffer>
    writeFile: (name: string, data: Uint8Array) => void
  }
}

export async function runtimeAsset(path: string, integrity: string) {
  const response = await fetch(new URL(path, cdnHost), { integrity, referrerPolicy: 'no-referrer' })
  if (!response.ok) {
    throw new Error(`Failed to fetch emulator runtime asset: ${response.status}`)
  }
  return await response.arrayBuffer()
}

export async function openUnpacker(stdout?: (byte: number) => void) {
  const [script, wasmBinary] = await Promise.all([
    runtimeAsset('npm/7z-wasm@1.2.0/7zz.es6.js', 'sha256-8gEMuNc0yscpCisnJ4sw8rvNDTVPkAFztMrWt9Rqdno='),
    runtimeAsset('npm/7z-wasm@1.2.0/7zz.wasm', 'sha256-4Wxpl+LqqJV1wN0fMFB0vmKcP02HJGJE03/RnevIooU='),
  ])
  const url = URL.createObjectURL(new Blob([script], { type: 'text/javascript' }))
  try {
    const {
      default: unpack,
    }: {
      default: (args: {
        locateFile: () => string
        stdout?: (byte: number) => void
        wasmBinary: ArrayBuffer
      }) => Promise<Unpacker>
    } = await import(/* @vite-ignore */ url)
    return await unpack({ locateFile: () => '7zz.wasm', stdout, wasmBinary })
  } finally {
    URL.revokeObjectURL(url)
  }
}

export async function extractEmulatorJsCore(core: string) {
  if (!isEmulatorJsCore(core)) {
    throw new Error('Unsupported EmulatorJS core')
  }
  const [archive, { callMain, FS }] = await Promise.all([
    runtimeAsset(`npm/@emulatorjs/core-${core}@4.2.3/${core}-wasm.data`, archives[core]),
    openUnpacker(),
  ])
  const jsName = `${core}_libretro.js`
  const wasmName = `${core}_libretro.wasm`
  FS.writeFile('core.7z', new Uint8Array(archive))
  if (callMain(['x', 'core.7z', jsName, wasmName])) {
    throw new Error(`Could not unpack ${core}`)
  }
  // The non-threaded EJS factory is not an ES module. Expose Nostalgist's
  // lifecycle hooks without running the separate EmulatorJS frontend.
  const source = new TextDecoder().decode(FS.readFile(jsName))
  const entry = 'readyPromiseResolve(Module)'
  if (!source.includes(entry) || !source.includes('var EJS_Runtime')) {
    throw new Error(`Unexpected EmulatorJS factory for ${core}`)
  }
  const js = source.replace(
    entry,
    'readyPromiseResolve({ Module, AL, Browser, JSEvents, stackSave, stackRestore, exit: _emscripten_force_exit })',
  )
  const adapter =
    '\nexport function getEmscripten({ Module }) { Module.parent = Module.canvas; return EJS_Runtime(Module) }'
  return {
    js: new Blob([js, adapter], { type: 'text/javascript' }),
    wasm: new Blob([FS.readFile(wasmName)], { type: 'application/wasm' }),
  }
}
