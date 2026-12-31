import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Actions } from './Actions'
import styles from './AvatarCrop.module.css'
import { Button } from './Button'
import { Field } from './Field'

/** x i y od 0 do 1 mówią, gdzie leży kwadrat w wolnym miejscu, a size to jego bok jako część krótszego boku zdjęcia. */
export interface Cut {
  x: number
  y: number
  size: number
}

const pixels = 384
const closest = 5
const limit = (value: number) => Math.min(1, Math.max(0, value))

/** Kwadratowy wycinek zdjęcia z podglądem. Suwaki działają z klawiatury, a zdjęcie można też przeciągnąć. */
export function AvatarCrop({ picture, busy, save, onSave, onCancel }: { picture: ImageBitmap; busy: boolean; save?: string; onSave: (cut: Cut) => void; onCancel: () => void }) {
  const { t } = useTranslation()
  const [{ x, y, zoom }, setView] = useState({ x: 0.5, y: 0.5, zoom: 1 })
  const views = useRef<(HTMLCanvasElement | null)[]>([])
  const size = 1 / zoom
  const side = Math.min(picture.width, picture.height) * size
  const free = { x: picture.width - side, y: picture.height - side }

  useEffect(() => {
    for (const view of views.current) {
      const pen = view?.getContext('2d')
      pen?.clearRect(0, 0, pixels, pixels)
      pen?.drawImage(picture, free.x * x, free.y * y, side, side, 0, 0, pixels, pixels)
    }
  }, [picture, x, y, zoom])

  const slider = (name: 'x' | 'y', label: string) =>
    free[name] >= 1 && <Field label={label} type="range" min={0} max={1} step={0.01} value={name === 'x' ? x : y} onChange={(event) => setView({ x, y, zoom, [name]: Number(event.target.value) })} />

  return (
    <div className={styles.crop}>
      <div className={styles.views}>
        <canvas
          ref={(view) => void (views.current[0] = view)}
          width={pixels}
          height={pixels}
          role="img"
          aria-label={t('avatar.preview')}
          className={styles.view}
          onPointerDown={(event) => event.currentTarget.setPointerCapture(event.pointerId)}
          onPointerMove={(event) => {
            if (!event.currentTarget.hasPointerCapture(event.pointerId)) return
            const scale = side / event.currentTarget.clientWidth
            const move = (value: number, by: number, room: number) => (room < 1 ? value : limit(value - (by * scale) / room))
            const { movementX, movementY } = event
            setView((view) => ({ ...view, x: move(view.x, movementX, free.x), y: move(view.y, movementY, free.y) }))
          }}
        />
        <canvas ref={(view) => void (views.current[1] = view)} width={pixels} height={pixels} aria-hidden="true" className={styles.small} />
      </div>
      <Field label={t('avatar.zoom')} type="range" min={1} max={closest} step={0.05} value={zoom} onChange={(event) => setView({ x, y, zoom: Number(event.target.value) })} />
      {slider('x', t('avatar.moveX'))}
      {slider('y', t('avatar.moveY'))}
      <Actions>
        <Button disabled={busy} onClick={() => onSave({ x, y, size })}>
          {save ?? t('avatar.save')}
        </Button>
        <Button kind="link" disabled={busy} onClick={onCancel}>
          {t('avatar.cancel')}
        </Button>
      </Actions>
    </div>
  )
}
