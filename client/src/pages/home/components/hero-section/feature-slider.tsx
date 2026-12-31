import { Cloud24Regular, Desktop24Regular, Games24Regular, Keyboard24Regular, Rewind24Regular } from '@fluentui/react-icons'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'

const features = [
  { key: 'browserGameplay', icon: Games24Regular },
  { key: 'multiPlatform', icon: Desktop24Regular },
  { key: 'keyboardNavigation', icon: Keyboard24Regular },
  { key: 'cloudSync', icon: Cloud24Regular },
  { key: 'rewindGameplay', icon: Rewind24Regular },
]

const SLIDE_DURATION = 3000

export function FeatureSlider() {
  const { t } = useTranslation()
  const [currentIndex, setCurrentIndex] = useState(0)

  useEffect(() => {
    const timer = setInterval(() => {
      setCurrentIndex((prev) => (prev + 1) % features.length)
    }, SLIDE_DURATION)
    return () => clearInterval(timer)
  }, [])

  return (
    <div className='hidden flex-1 shrink-0 flex-col items-center justify-center gap-10 xl:flex'>
      <div className='rounded border border-(--gray-4) bg-(--color-background) p-2'>
        <div className='relative aspect-video w-2xl overflow-hidden rounded'>
          <div
            className='flex h-full transition-transform duration-500 ease-in-out'
            style={{ transform: `translateX(-${currentIndex * 100}%)` }}
          >
            {features.map(({ icon: Icon, key }, index) => (
              <article
                aria-hidden={index !== currentIndex}
                className='flex size-full shrink-0 flex-col items-center justify-center gap-6 bg-(--accent-3) px-12 text-center'
                key={key}
              >
                <Icon className='size-24! text-(--accent-11)' />
                <h2 className='text-3xl font-semibold'>{t(`home.${key}Title`)}</h2>
                <p className='text-lg'>{t(`home.${key}Description`)}</p>
              </article>
            ))}
          </div>
        </div>
      </div>

      <div className='flex gap-2'>
        {features.map(({ key }, index) => (
          <button
            aria-pressed={index === currentIndex}
            className='relative h-1.5 w-20 overflow-hidden rounded-xs bg-(--accent-4) transition-colors'
            key={key}
            onClick={() => setCurrentIndex(index)}
            title={t(`home.${key}Title`)}
            type='button'
          >
            {index === currentIndex && <ProgressBar duration={SLIDE_DURATION} />}
          </button>
        ))}
      </div>
    </div>
  )
}

function ProgressBar({ duration }: { readonly duration: number }) {
  const [width, setWidth] = useState(0)

  useEffect(() => {
    const frame = requestAnimationFrame(() => {
      setWidth(100)
    })
    return () => cancelAnimationFrame(frame)
  }, [])

  return (
    <div
      className='absolute top-0 left-0 h-full rounded bg-(--accent-9)'
      style={{
        transition: `width ${duration}ms linear`,
        width: `${width}%`,
      }}
    />
  )
}
