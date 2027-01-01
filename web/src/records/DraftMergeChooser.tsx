// 両方の画面で変わった欄を、職員が選ぶところ（#1598。docs/specs/visit-flow.md 14.6.1 の3）。診察の記録と栄養指導の記録で使う。
// 違う文が終わりまで一度は画面に出てから、選ぶのを受ける（書いてある文を見ないまま捨てない）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Button, Notice } from '../ui'
import { comparesSentences, differenceOf, missingText, type Choice, type Picks, type Side } from './draftMerge'
import styles from './DraftMergeChooser.module.css'

/** 別の画面の内容に替えた欄の印（欄の見出しの後ろ。欄の高さを変えない）。at は「10:35」。 */
export const TakenMark = ({ at }: { at: string | undefined }) => (at === undefined ? null : <span className={styles.mark}>別の画面の内容（{at}）</span>)

/** 測る誤差（ピクセル）。拡大率によって、終わりまで送っても1ピクセル足りないことがある。 */
const slackPx = 2

/** 要素が見える縦の範囲：送る区画（祖先のすべて）と窓の中で、留めた見出しの下。 */
function visibleRange(el: HTMLElement, head: HTMLElement | null): { top: number; bottom: number } {
  let top = 0
  let bottom = window.innerHeight
  for (let box = el.parentElement; box !== null; box = box.parentElement) {
    if (!/auto|scroll|hidden|clip/.test(getComputedStyle(box).overflowY)) continue
    const r = box.getBoundingClientRect()
    top = Math.max(top, r.top)
    bottom = Math.min(bottom, r.bottom)
  }
  return { top: Math.max(top, head?.getBoundingClientRect().bottom ?? 0), bottom }
}

/** 上から y ピクセルまでのうち、行の全部が入っている高さ（下の端で途中まで出ている行は、読めたと数えない）。 */
function wholeLines(el: HTMLElement, y: number): number {
  const line = Number.parseFloat(getComputedStyle(el).lineHeight)
  return line > 0 ? Math.floor((y + slackPx) / line) * line : y
}

/** 縦に送れる、いちばん近い祖先。 */
function scrollerOf(el: HTMLElement): HTMLElement | null {
  for (let box = el.parentElement; box !== null; box = box.parentElement) if (/auto|scroll/.test(getComputedStyle(box).overflowY) && box.scrollHeight > box.clientHeight) return box
  return null
}

function ChoiceField({ of, at, maybeMine, picked, onPick }: { of: Choice; at: string; maybeMine: boolean; picked: Side | undefined; onPick: (side: Side) => void }) {
  const head = useRef<HTMLDivElement>(null)
  const diffs = { server: useRef<HTMLDivElement>(null), mine: useRef<HTMLDivElement>(null) }
  /** 違う文の、上から続けて画面に出たところ（割合。折り返しが変わっても続きから数える）。 */
  const seen = useRef<Record<Side, number>>({ server: 0, mine: 0 })
  const [all, setAll] = useState(false)
  /** まだ見ていない文があって、選ぶのを受けなかった回数（0は、まだない）。 */
  const [unseen, setUnseen] = useState(0)
  const { server: serverDiff, mine: mineDiff } = diffs

  const look = useCallback(() => {
    for (const [side, ref] of [['server', serverDiff], ['mine', mineDiff]] as const) {
      const el = ref.current
      if (el === null) continue
      const r = el.getBoundingClientRect()
      const range = visibleRange(el, head.current)
      const reached = r.top + seen.current[side] * r.height
      // 間を飛ばして送ったところは、見たと数えない
      if (range.top > reached + slackPx) continue
      if (range.bottom >= r.bottom - slackPx) seen.current[side] = 1
      else if (range.bottom > reached) seen.current[side] = Math.max(seen.current[side], wholeLines(el, range.bottom - r.top) / r.height)
    }
  }, [serverDiff, mineDiff])

  useEffect(look)
  useEffect(() => {
    document.addEventListener('scroll', look, true)
    window.addEventListener('resize', look)
    return () => {
      document.removeEventListener('scroll', look, true)
      window.removeEventListener('resize', look)
    }
  }, [look])

  // まだ見ていない文の先頭まで送る（知らせを描いて、見出しの高さが決まってから）
  useLayoutEffect(() => {
    if (unseen === 0) return
    const left = ([['server', serverDiff], ['mine', mineDiff]] as const).filter(([side]) => seen.current[side] < 1).flatMap(([side, ref]) => (ref.current === null ? [] : [{ el: ref.current, from: seen.current[side] }]))
    if (left.length === 0) return
    const placeOf = ({ el, from }: { el: HTMLElement; from: number }) => el.getBoundingClientRect().top + from * el.getBoundingClientRect().height
    const first = left.reduce((a, b) => (placeOf(b) < placeOf(a) ? b : a))
    const scroller = scrollerOf(first.el)
    // 送ると見出しが上に留まり、文の見え始める位置が変わるので、そろうまで測り直す
    for (let i = 0; scroller !== null && i < 3; i++) {
      const rest = placeOf(first) - visibleRange(first.el, head.current).top
      if (Math.abs(rest) < 1) break
      scroller.scrollTop += rest
    }
  }, [unseen, serverDiff, mineDiff])

  const press = (side: Side) => {
    look()
    if (seen.current.server < 1 || seen.current.mine < 1) {
      setUnseen((n) => n + 1)
      return
    }
    setUnseen(0)
    onPick(side)
  }

  const prose = comparesSentences(of.noun)
  const d = prose ? differenceOf(of.server, of.mine) : { head: [], tail: [], server: of.server === '' ? [] : [of.server], mine: of.mine === '' ? [] : [of.mine] }
  const from = maybeMine ? '保存されている' : '別の画面の'
  const button = (side: Side) => (
    <Button
      className={picked === side ? `${styles.pick} ${styles.picked}` : styles.pick}
      aria-pressed={picked === side}
      aria-label={`${of.label}を、${side === 'server' ? from : 'この画面の'}${of.noun}にする`}
      onClick={() => press(side)}
    >
      {picked === side ? `選んだ${of.noun}` : `この${of.noun}にする`}
    </Button>
  )
  const same = (texts: readonly string[], where: string) =>
    texts.length === 0 ? null : all ? texts.map((t, i) => <span key={`${where}${i}`}>{t}</span>) : <span className={styles.same}>（同じ文 {texts.length}つを略しています）</span>
  const text = (side: Side) => {
    const own = d[side]
    return (
      <div className={styles.text}>
        {same(d.head, 'head')}
        <div ref={diffs[side]} className={own.length === 0 ? `${styles.diff} ${styles.none}` : styles.diff}>
          {own.length === 0 ? <span>{prose ? missingText(side, of[side], d[side === 'server' ? 'mine' : 'server'], of.base) : '（未入力）'}</span> : own.map((t, i) => <span key={i}>{t}</span>)}
        </div>
        {same(d.tail, 'tail')}
      </div>
    )
  }
  return (
    <div className={styles.field} role="group" aria-label={`${of.label}：両方で変わった欄`}>
      <div ref={head} className={styles.head}>
        <h3 className={styles.name}>
          {of.label}
          <span className={styles.tag}>両方で変わった</span>
        </h3>
        <div className={styles.side}>
          <span>
            {from}
            {of.noun}（{at}）
          </span>
          {button('server')}
        </div>
        <div className={styles.side}>
          <span>この画面の{of.noun}</span>
          {button('mine')}
        </div>
        {unseen > 0 && (
          <div className={styles.unseen}>
            <Notice kind="warning">まだ選んでいません。{of.label}の違うところに、まだ見ていない文があります。終わりまで見てから、もう一度押してください。</Notice>
          </div>
        )}
      </div>
      <div className={styles.texts}>
        {text('server')}
        {text('mine')}
      </div>
      {d.head.length + d.tail.length > 0 && (
        <div className={styles.more}>
          <Button variant="quiet" aria-expanded={all} onClick={() => setAll(!all)}>
            {all ? '同じ文を略す' : '同じ文も出す'}
          </Button>
        </div>
      )}
    </div>
  )
}

/** 両方で変わった欄を並べる。set は、読み直すたびに変わる番号（前の回の「見た」を次の回に持ち越さない）。 */
export function DraftMergeChooser({ choices, set, at, maybeMine, picks, onPick }: { choices: readonly Choice[]; set: number; at: string; maybeMine: boolean; picks: Picks; onPick: (key: string, side: Side) => void }) {
  return choices.map((c) => <ChoiceField key={`${set}:${c.key}`} of={c} at={at} maybeMine={maybeMine} picked={picks[c.key]} onPick={(side) => onPick(c.key, side)} />)
}
