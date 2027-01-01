import { atom, useAtom } from 'jotai'
import { useEffect, useEffectEvent, useState } from 'react'
import { esde, scraperProgress, type ScraperProgress } from '#@/api/esde.ts'

interface Job {
  id: string
  userId: string
  system?: string
  progress?: ScraperProgress
}

// Keep a running job across dialogs and routes, but never persist its handle in browser storage.
const jobAtom = atom<Job>()

export function useToolsJob(userId: string, onFinished: () => void) {
  const [latest, setLatest] = useAtom(jobAtom)
  const [lost, setLost] = useState<string>()
  const job = latest?.userId === userId ? latest : undefined
  const active = Boolean(job && (!job.progress || job.progress.state === 'running'))
  const disconnected = Boolean(job && lost === job.id)
  const id = active && !disconnected ? job?.id : undefined
  const finish = useEffectEvent(onFinished)

  useEffect(() => {
    if (!id) {
      return
    }
    let stream: EventSource
    try {
      stream = new EventSource(esde.eventsUrl(id))
    } catch {
      setLost(id)
      return
    }
    let closed = false
    function close() {
      closed = true
      stream.close()
    }
    function disconnect() {
      if (!closed) {
        close()
        setLost(id)
      }
    }
    stream.onerror = disconnect
    stream.onmessage = ({ data }) => {
      if (closed) {
        return
      }
      let progress: ScraperProgress
      try {
        progress = scraperProgress.parse(JSON.parse(data))
      } catch {
        disconnect()
        return
      }
      setLatest((current) => current?.id === id ? { ...current, progress } : current)
      if (progress.state !== 'running') {
        close()
        finish()
      }
    }
    return close
  }, [id, setLatest])

  function started(id: string, system?: string) {
    setLost(undefined)
    setLatest({ id, userId, system })
  }

  return {
    active,
    disconnected,
    job,
    started,
    reconnect: () => setLost(undefined),
    dismiss: () => setLatest(undefined),
  }
}
