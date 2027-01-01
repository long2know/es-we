import { clsx } from 'clsx'
import type { ReactNode } from 'react'
import type { TouchControl, TouchLayout } from './touch-input.ts'

type VirtualGamepadButtonProps = {
  children?: ReactNode
  className?: string
  title?: string
} & (
  | { control: TouchControl; layout?: never; onActivate?: never }
  | { control: 'pause' | 'visibility' | 'layout'; layout?: TouchLayout; onActivate: () => void }
)

export function VirtualGamepadButton({
  children,
  className,
  control,
  layout,
  onActivate,
  title,
}: Readonly<VirtualGamepadButtonProps>) {
  return (
    <button
      aria-label={title}
      className={clsx('touch-button', className)}
      data-control={onActivate ? undefined : control}
      data-layout={layout}
      data-testid={`touch-${control}`}
      onClick={onActivate}
      onMouseDown={(event) => event.preventDefault()}
      onPointerUp={(event) => {
        // A second finger doesn't generate a click while the first is steering.
        if (event.pointerType === 'touch' && !event.isPrimary) {
          onActivate?.()
        }
      }}
      title={title}
      type='button'
    >
      {children ?? control.toUpperCase()}
    </button>
  )
}
