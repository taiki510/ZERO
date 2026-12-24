// 問診の画像を見るところ：画像の選び（1枚目・2枚目…）・大きさ・画像の枠（questionnaire-intake.md 17.4）。画面Q、［問診票を見る］の窓、結び付ける窓・移す窓で使う。
import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { staffName } from '../patients/api'
import { Button } from '../ui'
import { formatTime } from '../ui/format'
import type { QuestionnaireImage } from './api'
import styles from './questionnaire.module.css'
import { imageKindText, imageName, nthText } from './text'
import { useImage, type LoadedImage } from './useImage'

/** 画像の枠：読み込み中・読めない・画像。読み込み終えて出したら onSeen（見た画像の覚え。17.7）。 */
export function ImageFrame({ loaded, alt, actual, onSeen, tall = false }: { loaded: LoadedImage; alt: string; actual: boolean; onSeen?: () => void; tall?: boolean }) {
  return (
    <div className={`${styles.viewer} ${tall ? styles.viewerTall : ''}`} tabIndex={0} role="group" aria-label="画像の枠">
      {loaded.status === 'loading' && <p className={styles.viewerNote}>画像を読み込んでいます…</p>}
      {loaded.status === 'failed' && (
        <div className={styles.viewerNote}>
          <p>この画像を読み込めませんでした。［画像を読み直す］を押してください。</p>
          <Button onClick={loaded.retry}>画像を読み直す</Button>
        </div>
      )}
      {loaded.src !== null && <img src={loaded.src} alt={alt} className={actual ? styles.actual : styles.fitWidth} onLoad={onSeen} onError={loaded.broken} />}
    </div>
  )
}

export function SizeToggle({ actual, onChange }: { actual: boolean; onChange: (actual: boolean) => void }) {
  return (
    <div role="group" aria-label="大きさ" className={styles.segment}>
      <Button aria-pressed={!actual} onClick={() => onChange(false)}>幅に合わせる</Button>
      <Button aria-pressed={actual} onClick={() => onChange(true)}>等倍</Button>
    </div>
  )
}

type PickerProps = { images: readonly QuestionnaireImage[]; current: string; seen?: ReadonlySet<string>; onSelect: (imageId: string) => void }
/** 画像の選び。←→ でも選べる（17.12）。seen があれば、まだ出していない画像に「まだ見ていない」を添える。 */
function ImagePicker({ images, current, seen, onSelect }: PickerProps) {
  const ref = useRef<HTMLDivElement>(null)
  const move = (e: KeyboardEvent) => {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (step === 0) return
    e.preventDefault()
    const next = images.findIndex((i) => i.imageId === current) + step
    if (next < 0 || next >= images.length) return
    onSelect(images[next]!.imageId)
    ref.current?.querySelectorAll('button')[next]?.focus()
  }
  return (
    <div ref={ref} role="group" aria-label="画像の選び" className={styles.picker} onKeyDown={move}>
      {images.map((i, n) => (
        <Button key={i.imageId} aria-pressed={i.imageId === current} className={styles.pick} onClick={() => onSelect(i.imageId)}>
          <span>{imageKindText[i.kind]}　{nthText(n + 1)}</span>
          <span className={styles.pickMeta}>{formatTime(i.attachedAt)} {staffName(i.attachedBy)}</span>
          {seen !== undefined && !seen.has(i.imageId) && <span className={styles.pickUnseen}>まだ見ていない</span>}
        </Button>
      ))}
    </div>
  )
}

/** 選ぶところと枠の組。見えている1枚だけを取る（ほかの画像を先に取らない：見ていない画像の閲覧の記録を残さない）。 */
export function ImageViewer({
  images, urlOf, selected, onSelect, seen, onSeen, onReasonRequired, tools, tall, onShown,
}: {
  images: readonly QuestionnaireImage[]
  urlOf: (imageId: string) => string
  selected: string | null
  onSelect: (imageId: string) => void
  seen?: ReadonlySet<string>
  onSeen?: (imageId: string) => void
  onReasonRequired?: () => void
  /** 選びの右に置く操作。 */
  tools?: ReactNode
  tall?: boolean
  /** 今出している画像の blob: の URL（取り除く窓の小さな図に使う）。 */
  onShown?: (src: string | null) => void
}) {
  const [actual, setActual] = useState(false)
  const at = Math.max(0, images.findIndex((i) => i.imageId === selected))
  const image = images[at]
  const loaded = useImage(image === undefined ? null : urlOf(image.imageId), onReasonRequired)
  const shown = loaded.src
  useEffect(() => onShown?.(shown), [onShown, shown])
  if (image === undefined) return null
  return (
    <>
      <div className={styles.viewerBar}>
        <ImagePicker images={images} current={image.imageId} seen={seen} onSelect={onSelect} />
        <span className={styles.spacer} />
        <SizeToggle actual={actual} onChange={setActual} />
        {tools}
      </div>
      <ImageFrame loaded={loaded} alt={imageName(image, at + 1)} actual={actual} onSeen={() => onSeen?.(image.imageId)} tall={tall} />
    </>
  )
}
