import { BlobReader, BlobWriter, ZipReader } from '@zip.js/zip.js'
import { isBrowser } from 'es-toolkit'
import { Nostalgist } from 'nostalgist'
import { isCoreName } from '#@/constants/core.ts'
import { cdnHost } from '#@/utils/isomorphic/cdn.ts'
import { extractEmulatorJsCore, isEmulatorJsCore } from './emulatorjs.ts'

const extractCache = new Map<string, ReturnType<typeof extractCore>>()
const coreIntegrity = new Map([
  ['ardens', 'sha256-Jf9CItvnXSxv7ZLMJ41TJ5/Y15oYCAF//UwZY6Jdy+U='],
  ['geargrafx', 'sha256-lSC7WsEfzDthaRkvRoTuH2TlzNkLHiw/sRgj/dfytqU='],
  ['neocd', 'sha256-UcmDqYMUijiVKK5UbfP6+acCJ7R3ntfjYZtCwGww+Pw='],
  ['opera', 'sha256-F8vxrIBnYlnkO0JeQTANIzxeQGmPKeP6cUDLj0f6bP8='],
  ['uzem', 'sha256-146z7mh5dq2bZEWNK9Ml3n2DRbpKPMHCK0+Rr3zXEd4='],
  ['vecx', 'sha256-2r7lFQ3F1uDJRc/bD7PUROXp9uV1dPoiIvW1OjSGeKs='],
  ['vice_x64', 'sha256-uKN0sl2EuW+P14/J8W0n6AatonON/Wcj5Ei35f4bH6Y='],
  ['vice_x64sc', 'sha256-IeIKdMymFtahq0bXdM5ZVCskakJj5zF18CgH3Dba06M='],
  ['vice_xvic', 'sha256-wVpAT6kKBowclWIFvF5tmtItHxWwVJH/1mwBHPlfFrg='],
])

function getCoreCDNUrl(core: string) {
  const externalCores = ['a5200', 'prosystem', 'stella2014', 'mupen64plus_next']
  const segments = externalCores.includes(core)
    ? [
        'npm',
        ['retroassembly-custom-cores', '1.22.2-20260719172358'].join('@'),
        'dist',
        'cores',
        `${core}_libretro.zip`,
      ]
    : [
        'gh',
        ['arianrhodsandlot/retroarch-emscripten-build', 'v1.22.2-1'].join('@'),
        'retroarch',
        `${core}_libretro.zip`,
      ]
  const path = segments.join('/')
  return new URL(path, cdnHost)
}

async function extractCore(core: string) {
  if (!isCoreName(core)) {
    throw new Error('Unsupported emulator core')
  }
  if (isEmulatorJsCore(core)) {
    return await extractEmulatorJsCore(core)
  }
  const url = getCoreCDNUrl(core)
  const integrity = coreIntegrity.get(core)
  const response = await fetch(url, integrity ? { integrity, referrerPolicy: 'no-referrer' } : undefined)
  if (!response.ok) {
    throw new Error(`Failed to fetch ${core}: ${response.status}`)
  }
  const zipReader = new ZipReader(new BlobReader(await response.blob()))
  try {
    const entries = await zipReader.getEntries()
    async function read(extension: string) {
      const entry = entries.find(({ filename }) =>
        integrity ? filename === `${core}_libretro.${extension}` : filename.endsWith(`.${extension}`),
      )
      if (!entry || entry.directory) throw new Error(`Missing ${extension} in ${core}`)
      return await entry.getData(new BlobWriter('application/octet-stream'))
    }
    const [js, wasm] = await Promise.all([read('js'), read('wasm')])
    return { js, wasm }
  } finally {
    await zipReader.close()
  }
}

async function extractCoreWithCache(core: string) {
  const cached = extractCache.get(core)
  if (cached) return cached
  const promise = extractCore(core)
  extractCache.set(core, promise)
  try {
    return await promise
  } finally {
    extractCache.delete(core)
  }
}

const style: Partial<CSSStyleDeclaration> = {
  backgroundPosition: ['left center', 'right center'].join(','),
  backgroundRepeat: 'no-repeat',
  backgroundSize: 'contain',
  border: 'none',
  cursor: 'none',
  opacity: '0',
  outline: 'none',
  transition: 'opacity .1s',
  zIndex: '30',
}

if (isBrowser()) {
  const { path } = Nostalgist.vendors
  Nostalgist.configure({
    beforeLaunch(nostalgist) {
      const FS = nostalgist.getEmscriptenFS()
      const options = nostalgist.getOptions()
      const shadersDirectory = '/home/web_user/retroarch/bundle/shaders/shaders_glsl/shaders'
      switch (options.shader) {
        case 'crt/crt-easymode-halation':
          FS.mkdirTree(path.join(shadersDirectory, 'crt-easymode-halation'))
          for (const name of ['linearize', 'blur_horiz', 'blur_vert', 'threshold', 'crt-easymode-halation']) {
            FS.rename(
              path.join(shadersDirectory, `${name}.glsl`),
              path.join(shadersDirectory, 'crt-easymode-halation', `${name}.glsl`),
            )
          }

          break

        case 'crt/crt-interlaced-halation':
          FS.mkdirTree(path.join(shadersDirectory, 'crt-interlaced-halation'))
          for (const n of [0, 1, 2]) {
            FS.rename(
              path.join(shadersDirectory, `crt-interlaced-halation-pass${n}.glsl`),
              path.join(shadersDirectory, 'crt-interlaced-halation', `crt-interlaced-halation-pass${n}.glsl`),
            )
          }
          FS.mkdirTree('/home/web_user/retroarch/bundle/shaders/interpolation/shaders')
          FS.rename(
            path.join(shadersDirectory, 'quilez.glsl'),
            path.join('/home/web_user/retroarch/bundle/shaders/interpolation/shaders/quilez.glsl'),
          )

          break
      }
    },
    cache: true,
    async resolveCoreJs(core) {
      if (typeof core !== 'string') {
        throw new TypeError('Invalid core js file')
      }
      const response = await extractCoreWithCache(core)
      return response.js
    },
    async resolveCoreWasm(core) {
      if (typeof core !== 'string') {
        throw new TypeError('Invalid core js file')
      }
      const response = await extractCoreWithCache(core)
      return response.wasm
    },
    resolveShader(name) {
      if (!name) {
        return []
      }
      const cdnBaseUrl = 'https://cdn.jsdelivr.net/gh'
      const shaderRepo = 'libretro/glsl-shaders'
      const shaderVersion = '468f67b6f6788e2719d1dd28dfb2c9b7c3db3cc7'
      const prefix = `${cdnBaseUrl}/${shaderRepo}@${shaderVersion}`

      const preset = `${prefix}/${name}.glslp`

      const { path } = Nostalgist.vendors
      const segments = name.split(path.sep)
      segments.splice(-1, 0, 'shaders')
      const glsls = {
        'crt/crt-easymode-halation': [
          `${prefix}/crt/shaders/crt-easymode-halation/linearize.glsl`,
          `${prefix}/crt/shaders/crt-easymode-halation/blur_horiz.glsl`,
          `${prefix}/crt/shaders/crt-easymode-halation/blur_vert.glsl`,
          `${prefix}/crt/shaders/crt-easymode-halation/threshold.glsl`,
          `${prefix}/crt/shaders/crt-easymode-halation/crt-easymode-halation.glsl`,
        ],
        'crt/crt-hyllian': [`${prefix}/crt/shaders/zfast_crt.glsl`],
        'crt/crt-interlaced-halation': [
          `${prefix}/crt/shaders/crt-interlaced-halation/crt-interlaced-halation-pass0.glsl`,
          `${prefix}/crt/shaders/crt-interlaced-halation/crt-interlaced-halation-pass1.glsl`,
          `${prefix}/crt/shaders/crt-interlaced-halation/crt-interlaced-halation-pass2.glsl`,
          `${prefix}/interpolation/shaders/quilez.glsl`,
        ],
        'crt/zfast-crt': [`${prefix}/crt/shaders/zfast_crt.glsl`],
        'deblur/sedi': [`${prefix}/deblur/shaders/sedi-v1.0.glsl`],
        'handheld/gba-color': [`${prefix}/handheld/shaders/color/gba-color.glsl`],
        'handheld/vba-color': [`${prefix}/handheld/shaders/color/vba-color.glsl`],
        'handheld/zfast-lcd': [`${prefix}/handheld/shaders/zfast_lcd.glsl`],
        'sabr/sabr': [`${prefix}/sabr/shaders/sabr-v3.0.glsl`],
      }[name] || [`${prefix}/${segments.join(path.sep)}.glsl`]

      return [preset, ...glsls]
    },
    style,
  })
}
