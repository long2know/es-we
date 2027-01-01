import { appendFileSync, existsSync, readFileSync, writeFileSync } from 'node:fs'
import { createServer as http } from 'node:http'
import { createServer as https } from 'node:https'
import { connect, createServer as tcp } from 'node:net'
import { setTimeout as delay } from 'node:timers/promises'
import { crc32 } from 'node:zlib'
import { batchCover, cartridge, credentials, screenshot, selectedCover, sourceCover, video } from './fixture.ts'

const screen = 'api.screenscraper.fr'
const games = 'api.thegamesdb.net'
const cdn = 'cdn.thegamesdb.net'
const control = process.argv[2]
const crc = crc32(cartridge).toString(16).toUpperCase().padStart(8, '0')

function match(id: string) {
  const selected = id === '42'
  const origin = `https://${screen}/api2`
  return {
    id,
    systeme: { id: '3' },
    noms: [{ region: 'us', text: 'Harbor & Lights' }],
    synopsis: [{ langue: 'en', text: selected ? 'Listen & play.' : 'Earlier edition.' }],
    dates: [{ region: 'us', text: selected ? '1990-05-03' : '1987-01-01' }],
    developpeur: { text: selected ? 'Teal Workshop' : 'Amber Workshop' },
    joueurs: { text: '1-2' },
    genres: [{ noms: [{ langue: 'en', text: 'Puzzle' }] }],
    medias: [
      { type: 'box-2D', region: 'us', url: `${origin}/mediaJeu.php?jeuid=${id}&media=box-2D(us)` },
      { type: 'ss', region: 'us', url: `${origin}/mediaJeu.php?jeuid=${id}&media=ss(us)` },
      { type: 'video', url: `${origin}/mediaVideoJeu.php?jeuid=${id}&media=video` },
    ],
  }
}

const mock = https({
  cert: readFileSync(`${control}/server.crt`),
  key: readFileSync(`${control}/server.key`),
}, async (request, response) => {
  const host = request.headers.host?.split(':')[0]
  const { pathname, searchParams: query } = new URL(request.url!, `https://${host}`)
  function reply(label: string, value: object, type = 'application/json', status = 200) {
    // Only store symbolic request names, never URLs or credentials.
    appendFileSync(`${control}/calls`, `${label}\n`)
    const bytes = Buffer.isBuffer(value) ? value : Buffer.from(JSON.stringify(value))
    response.writeHead(status, { 'Content-Type': type, 'Content-Length': bytes.length })
    response.end(bytes)
  }
  function reject(label: string) {
    return reply(`unexpected-${label}`, { error: 'private-upstream-error' }, 'application/json', 400)
  }
  if (request.method !== 'GET' || request.headers['transfer-encoding'] || Number(request.headers['content-length'])) {
    return reject('upload')
  }
  if (host === screen) {
    if (pathname === '/api2/mediaJeu.php') {
      if (query.get('media') === 'ss(us)') return reply('screenshot', sourceCover, 'image/png')
      const selected = query.get('jeuid') === '42' && query.get('media') === 'box-2D(us)'
      return reply('image', selected ? selectedCover : screenshot, 'image/png')
    }
    if (pathname === '/api2/mediaVideoJeu.php') return reply('video', video, 'video/webm')
    if (query.get('devid') !== credentials.screenScraperDevId ||
        query.get('devpassword') !== credentials.screenScraperDevPassword ||
        query.get('ssid') !== credentials.screenScraperUser || query.get('sspassword') !== credentials.screenScraperPassword ||
        query.get('systemeid') !== '3' || query.get('output') !== 'json') return reject('screenscraper-settings')
    if (pathname === '/api2/jeuInfos.php' && query.get('romnom') === 'Harbor & Lights.nes' &&
        query.get('romtaille') === String(cartridge.length) && query.get('crc') === crc) {
      return reply('crc', { response: { jeu: { ...match('42'), roms: [{ romcrc: crc }] } } })
    }
    if (pathname === '/api2/jeuRecherche.php' && query.get('recherche') === 'Harbor & Lights') {
      return reply('ambiguous', { response: { jeux: [match('41'), match('42')] } })
    }
    return reject('screen-query')
  }
  if (host === games && pathname === '/v1.1/Games/ByGameName') {
    const name = query.get('name')
    if (query.get('apikey') !== credentials.theGamesDbApiKey || query.get('filter[platform]') !== '7' ||
        !['Harbor & Lights', 'Zinc Harbor'].includes(name!)) return reject('gamesdb-query')
    // Keep a real job active until Playwright has observed the running event and busy guard.
    for (let n = 0; !existsSync(`${control}/release`) && n < 600; n++) await delay(50)
    const game = { id: 51, game_title: name, platform: 7, overview: 'Second cartridge.', players: 2, release_date: '1991-01-02' }
    return reply('gamesdb', {
      code: 200, status: 'Success', data: { count: 1, games: [game] },
      include: { boxart: {
        base_url: { original: `https://${cdn}/images/original/` },
        data: { 51: [{ type: 'boxart', side: 'front', filename: 'boxart/front/51-1.png' }] },
      } },
    })
  }
  if (host === cdn && pathname === '/images/original/boxart/front/51-1.png') {
    return reply('gamesdb-cover', batchCover, 'image/png')
  }
  return reject('endpoint')
})

if (process.argv[3] === '--local') {
  // The published Linux service can use its normal HTTPS proxy support without
  // changing host DNS or trust. Only the three synthetic destinations exist.
  const proxy = http((_, response) => response.writeHead(403).end())
  proxy.on('connect', (request, socket, head) => {
    if (![screen, games, cdn].some(host => request.url === `${host}:443`)) return socket.destroy()
    socket.write('HTTP/1.1 200 Connection established\r\n\r\n')
    if (head.length) socket.unshift(head)
    mock.emit('connection', socket)
  })
  proxy.listen(0, '127.0.0.1', () => {
    const address = proxy.address()
    if (address && typeof address === 'object') writeFileSync(`${control}/proxy`, `http://127.0.0.1:${address.port}`)
  })
} else {
  mock.listen(443)
  // Only this fixture straddles the internal and host-facing networks. Forward
  // bytes unchanged so cookies, Range, SSE and ZIP downloads all reach Kestrel.
  tcp(client => {
    const server = connect(3000, 'eswe-app')
    client.on('error', () => server.destroy())
    server.on('error', () => client.destroy())
    client.pipe(server).pipe(client)
  }).listen(3000)
}
