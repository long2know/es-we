import { Button, type ButtonProps } from './button.tsx'

export function IconButton({ children, title, ...props }: ButtonProps) {
  return <Button aria-label={title} {...props} icon={children} title={title} />
}
