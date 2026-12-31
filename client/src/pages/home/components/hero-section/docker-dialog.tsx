import { Button, Dialog, Tabs, VisuallyHidden } from '#@/ui/index.ts'
import { useTranslation } from 'react-i18next'
import { metadata } from '#@/constants/metadata.ts'
import { DialogRoot } from '#@/pages/library/components/dialog-root.tsx'
import { CodeBlock } from './code-block.tsx'

const composeYaml = `services:
  es-we:
    build: .
    ports: ["8000:8000"]
    volumes: [./data:/app/data]
    restart: unless-stopped`

const dockerCommand = String.raw`docker build -t es-we . && docker run -d \
  --name es-we \
  -p 8000:8000 \
  -v es-we-data:/app/data \
  es-we`

export function DockerDialog({ onOpenChange, ...props }: Readonly<Dialog.RootProps>) {
  const { t } = useTranslation()

  function handleOpenChange(open: boolean) {
    onOpenChange?.(open)
  }

  return (
    <DialogRoot {...props} onOpenChange={handleOpenChange}>
      <Dialog.Content aria-describedby={undefined} width='600px'>
        <VisuallyHidden>
          <Dialog.Title>{t('home.selfHostingTitle')}</Dialog.Title>
        </VisuallyHidden>

        <div>
          <Tabs.Root defaultValue='compose'>
            <Tabs.List>
              <Tabs.Trigger value='compose'>{t('home.dockerComposeTitle')}</Tabs.Trigger>
              <Tabs.Trigger value='cli'>{t('home.dockerCliTitle')}</Tabs.Trigger>
            </Tabs.List>

            <Tabs.Content className='mt-4' value='compose'>
              <div className='flex flex-col gap-4'>
                <div>
                  <h3 className='mb-2 font-semibold'>{t('home.dockerStep1')}</h3>
                  <CodeBlock className='overflow-x-auto rounded bg-(--gray-3) p-4 text-sm' code={composeYaml} />
                </div>

                <div>
                  <h3 className='mb-2 font-semibold'>{t('home.dockerStep2')}</h3>
                  <CodeBlock
                    className='overflow-x-auto rounded bg-(--gray-3) p-4 text-sm'
                    code='docker compose up -d'
                  />
                </div>
              </div>
            </Tabs.Content>

            <Tabs.Content className='mt-4' value='cli'>
              <div className='flex flex-col gap-4'>
                <div>
                  <h3 className='mb-2 font-semibold'>{t('home.runWithDockerCli')}</h3>
                  <CodeBlock className='overflow-x-auto rounded bg-(--gray-3) p-4 text-sm' code={dockerCommand} />
                </div>

                <div>
                  <h3 className='mb-2 font-semibold'>{t('auth.accessApplication')}</h3>
                  <p className='text-sm text-(--gray-11)'>{t('home.dockerInstructionsOpenBrowser')}</p>
                </div>
              </div>
            </Tabs.Content>
          </Tabs.Root>
        </div>

        <hr className='my-4 border-(--gray-3)' />

        <div>
          <a
            className='inline-flex items-center gap-1 text-sm text-(--accent-9)'
            href={metadata.link}
            rel='noreferrer noopener'
            target='_blank'
          >
            <span className='icon-[mdi--github] text-lg' />
            ES-WE · GitHub
          </a>
        </div>

        <div className='absolute top-6 right-6'>
          <Dialog.Close>
            <Button variant='ghost'>
              <span className='icon-[mdi--close] size-5' />
            </Button>
          </Dialog.Close>
        </div>
      </Dialog.Content>
    </DialogRoot>
  )
}
