import { Fragment, type ReactNode } from 'react'

/** Krótkie informacje w jednym wierszu, rozdzielone kropką. Puste odpadają. */
export function Joined({ parts }: { parts: ReactNode[] }) {
  return parts
    .filter((part) => part || part === 0)
    .map((part, index) => (
      <Fragment key={index}>
        {index > 0 && ' · '}
        {part}
      </Fragment>
    ))
}
