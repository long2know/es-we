import { mergeClasses, useMergedRefs } from '@fluentui/react-components'
import { cloneElement, isValidElement, type HTMLAttributes, type RefAttributes } from 'react'

type SlotProps = HTMLAttributes<HTMLElement> & RefAttributes<HTMLElement>

// Keep the router's element, render-prop children and navigation handlers on the actual focus target.
export function Slot({ children, className, style, ref, onClick, ...props }: SlotProps) {
  const child = isValidElement<SlotProps>(children) ? children : null
  const mergedRef = useMergedRefs(ref, child?.props.ref)
  if (!child) {
    throw new Error('asChild requires one element')
  }

  const disabled = props['aria-disabled'] === true || props['aria-disabled'] === 'true'
  return cloneElement(child, {
    ...props,
    className: mergeClasses(className, child.props.className),
    style: { ...style, ...child.props.style },
    ref: mergedRef,
    tabIndex: disabled ? -1 : props.tabIndex ?? child.props.tabIndex,
    onClick(event) {
      if (disabled) {
        event.preventDefault()
        event.stopPropagation()
        return
      }
      child.props.onClick?.(event)
      if (!event.defaultPrevented) {
        onClick?.(event)
      }
    },
  })
}
