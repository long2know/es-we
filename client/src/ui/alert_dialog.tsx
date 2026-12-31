import { Root as DialogRoot, type RootProps } from './dialog.tsx'

export { Close as Cancel, Content, Description, type RootProps, Title, Trigger } from './dialog.tsx'

export function Root(props: RootProps) {
  return <DialogRoot {...props} modalType='alert' />
}
