// 両方の画面で変わった欄を、職員が選ぶところ（#1598。docs/specs/visit-flow.md 14.6.1 の3）。診察の記録と栄養指導の記録で使う。
// 違う文が終わりまで一度は画面に出てから、選ぶのを受ける（書いてある文を見ないまま捨てない）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type MouseEvent, type RefObject } from 'react'
import { Button, Notice } from '../ui'
import { comparesSentences, differenceOf, missingText, type Choice, type Picks, type Side } from './draftMerge'
import styles from './DraftMergeChooser.module.css'
import { guardMs } from './pressGuard'

/** 別の画面の内容に替えた欄の印（欄の見出しの後ろ。欄の高さを変えない）。at は「10:35」。 */
export const TakenMark = ({ at }: { at: string | undefined }) => (at === undefined ? null : <span className={styles.mark}>別の画面の内容（{at}）</span>)

/** 測る誤差（ピクセル）。拡大率によって、終わりまで送っても1ピクセル足りないことがある。 */
const slackPx = 2
/** 知らせを留めたままにするときに、その下に残す文の行数。 */
const minLines = 2

/** 要素が見える縦の範囲：送る区画（祖先のすべて）と窓の中で、上に留めたもの（欄の見出し・知らせ）の下。 */
function visibleRange(el: HTMLElement, covers: readonly (HTMLElement | null)[]): { top: number; bottom: number } {
  let top = 0
  let bottom = window.innerHeight
  for (let box = el.parentElement; box !== null; box = box.parentElement) {
    if (!/auto|scroll|hidden|clip/.test(getComputedStyle(box).overflowY)) continue
    const r = box.getBoundingClientRect()
    top = Math.max(top, r.top)
    bottom = Math.min(bottom, r.bottom)
  }
  return { top: Math.max(top, ...covers.map((c) => c?.getBoundingClientRect().bottom ?? 0)), bottom }
}

/** 上から y ピクセルまでのうち、行の全部が入っている高さ（下の端で途中まで出ている行は、読めたと数えない）。 */
function wholeLines(el: HTMLElement, y: number): number {
  const line = Number.parseFloat(getComputedStyle(el).lineHeight)
  return line > 0 ? Math.floor((y + slackPx) / line) * line : y
}

const px = (value: string): number => Number.parseFloat(value) || 0

/** 縦に送れる、いちばん近い祖先。 */
function scrollerOf(el: HTMLElement): HTMLElement | null {
  for (let box = el.parentElement; box !== null; box = box.parentElement) if (/auto|scroll/.test(getComputedStyle(box).overflowY) && box.scrollHeight > box.clientHeight) return box
  return null
}

/**
 * 欄の見出しが上に留まったときの、見出しの下端（画面の上からのピクセル）。
 * まだ留まっていない見出しの今の下端で送る量を決めると、見出しも文と一緒に動くので、文との差がいつまでも縮まらない（U1。12px ずつしか送られなかった）。
 */
function stuckBottom(scroller: HTMLElement, head: HTMLElement): number {
  return scroller.getBoundingClientRect().top + scroller.clientTop + px(getComputedStyle(scroller).paddingTop) + px(getComputedStyle(head).top) + head.offsetHeight
}

/** 受けなかった押し（場所と時刻。キーボードは場所がない）。送った後の同じ所に来たボタンを、続けての押しで選ばせない。 */
type Refused = { readonly at: number; readonly point: { readonly x: number; readonly y: number } | null }
/** 「同じ所」とみなす、ポインターのずれ（ui/holdRepress.ts と同じ）。 */
const nearPx = 8
const isRepeat = (last: Refused | null, e: MouseEvent, now: number): boolean => {
  if (last === null || now - last.at >= guardMs) return false
  if (e.detail === 0 || last.point === null) return e.detail === 0 && last.point === null
  return Math.hypot(e.clientX - last.point.x, e.clientY - last.point.y) <= nearPx
}

function ChoiceField({ of, at, maybeMine, picked, onPick, refusedRef }: { of: Choice; at: string; maybeMine: boolean; picked: Side | undefined; onPick: (side: Side) => void; refusedRef: RefObject<Refused | null> }) {
  const head = useRef<HTMLDivElement>(null)
  const notice = useRef<HTMLDivElement>(null)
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
      const range = visibleRange(el, [head.current, notice.current])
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

  // まだ見ていない文の先頭まで送る（知らせを描いて、文の位置が決まってから）。知らせは欄の見出しのすぐ下に留め、文の先頭と一緒に見せる
  useLayoutEffect(() => {
    if (unseen === 0) return
    const left = ([['server', serverDiff], ['mine', mineDiff]] as const).filter(([side]) => seen.current[side] < 1).flatMap(([side, ref]) => (ref.current === null ? [] : [{ el: ref.current, from: seen.current[side] }]))
    const [headEl, told] = [head.current, notice.current]
    const scroller = headEl === null ? null : scrollerOf(headEl)
    if (left.length === 0 || headEl === null || told === null || scroller === null) return
    const placeOf = ({ el, from }: { el: HTMLElement; from: number }) => el.getBoundingClientRect().top + from * el.getBoundingClientRect().height
    const first = left.reduce((a, b) => (placeOf(b) < placeOf(a) ? b : a))
    const line = px(getComputedStyle(first.el).lineHeight)
    const below = stuckBottom(scroller, headEl)
    const range = visibleRange(first.el, [])
    // 知らせを留めると文の行が入らない低さ（ほかの知らせで面が縮んだときなど）では、留めずに文のほうを見せる：どう送っても終わりまで見られず、選べなくなる（Q1）
    const sticks = range.bottom - below - told.offsetHeight >= minLines * line
    told.style.position = sticks ? 'sticky' : 'static'
    told.style.top = `${px(getComputedStyle(headEl).top) + headEl.offsetHeight}px`
    scroller.scrollTop += placeOf(first) - below - (sticks ? told.offsetHeight : 0)
  }, [unseen, serverDiff, mineDiff])

  const press = (side: Side, e: MouseEvent) => {
    const now = performance.now()
    if (isRepeat(refusedRef.current, e, now)) {
      refusedRef.current = { at: now, point: refusedRef.current?.point ?? null }
      return
    }
    look()
    if (seen.current.server < 1 || seen.current.mine < 1) {
      refusedRef.current = { at: now, point: e.detail === 0 ? null : { x: e.clientX, y: e.clientY } }
      setUnseen((n) => n + 1)
      return
    }
    refusedRef.current = null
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
      onClick={(e) => press(side, e)}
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
      </div>
      {/* 欄の見出しの外に置く：見出しの中だと、低い面では見出しだけで面が埋まる（Q1） */}
      {unseen > 0 && (
        <div ref={notice} className={styles.unseen}>
          <Notice kind="warning">まだ選んでいません。{of.label}の違うところに、まだ見ていない文があります。終わりまで見てから、もう一度押してください。</Notice>
        </div>
      )}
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
  /** 送ると、同じ所に隣の欄のボタンが来ることがあるので、欄の間で1つを持つ。 */
  const refusedRef = useRef<Refused | null>(null)
  return choices.map((c) => <ChoiceField key={`${set}:${c.key}`} of={c} at={at} maybeMine={maybeMine} picked={picks[c.key]} onPick={(side) => onPick(c.key, side)} refusedRef={refusedRef} />)
}
