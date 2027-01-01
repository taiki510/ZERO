// 重なる画面（ダイアログ）と、確かめのダイアログの組み立て（UI-5-1・5-3・5-4・5-7・7-6、visual-design.md 5.9節）。
// Dialog は web/src/patients/ui.tsx から移したもの（#664）。フォーカスの扱いはそのまま。見た目は ZeroLook の中でだけ見た目の決まりの形になる。
import { useEffect, useId, useRef, type ReactNode, type Ref, type RefObject } from 'react'
import { useZeroLook } from './lookContext'
import styles from './Dialog.module.css'

type DialogProps = {
  title: string
  /** Esc で閉じるとき（＝やめる）。省略すると Esc では閉じない。 */
  onCancel?: () => void
  /** 最初にフォーカスを置く要素（UI-5-4・7-4）。 */
  initialFocus?: RefObject<HTMLElement | null>
  /** 最初のフォーカスを見出しに置く（中身を読ませてから操作させる重い確かめ。initialFocus より後に見る）。 */
  focusTitle?: boolean
  /**
   * 開いたまま見出しが変わったら（同じ窓が次の段に変わる）、フォーカスを見出しに移す（押したボタンは次の段で消える。UI-7-6。
   * docs/specs/lab-result-followups.md 13.7 の2）。
   */
  focusTitleOnChange?: boolean
  /** 中身の枠（.confirm-content）を縮めて、見出しから操作のボタンまでを1画面に収める（本文が長ければ枠の中だけスクロール）。今の見た目だけ：ZeroLook の中では DialogBody を使う（fit は効かない）。 */
  fit?: boolean
  /** 2つの面を並べて見比べる窓だけ、幅を 960px までにする（visual-design.md 5.9節の幅の例外。#546 の結び付ける窓・移す窓・［問診票を見る］の窓）。 */
  wide?: boolean
  children: ReactNode
}

/** 重なる画面（UI-7-6）：Esc で閉じ、開いている間フォーカスを外に出さず、閉じたら開く前の場所に戻す。 */
export function Dialog({ title, onCancel, initialFocus, focusTitle, focusTitleOnChange = false, fit, wide = false, children }: DialogProps) {
  const zero = useZeroLook()
  const id = useId()
  const ref = useRef<HTMLDivElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  // 開いたときに1回だけ（initialFocus は開いた時点のものを使う）。
  const firstFocus = useRef(initialFocus)
  const firstFocusTitle = useRef(focusTitle === true)
  useEffect(() => {
    const before = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const target = firstFocus.current?.current ?? (firstFocusTitle.current ? titleRef.current : null) ?? ref.current
    target?.focus()
    // 見出しやダイアログ全体に置くときは、中のスクロールを一番上にする（見出し・対象の患者が見える位置で開く。UI-5-1）。
    if (target === titleRef.current || target === ref.current) ref.current?.scrollTo?.({ top: 0 })
    return () => before?.focus()
  }, [])
  const shownTitle = useRef(title)
  useEffect(() => {
    if (shownTitle.current === title) return
    shownTitle.current = title
    if (focusTitleOnChange) titleRef.current?.focus()
  }, [title, focusTitleOnChange])
  // 開いている間、中のフォーカスが失われたら（押したボタンが押せなくなった・消えた。ブラウザは body に落とす）ダイアログに戻す。
  // 戻さないと、Tab が後ろの画面へ移り、Esc もダイアログに届かない（UI-7-6）。描画のたびに確かめ、遅れて落ちる分は focusout で拾う。
  // body に落ちているように見えても、欄を移る途中（前の欄の blur の中で描画が走った）のことがあるので、次の番に移り終えた後を見て決める。
  // ここですぐ戻すと、Tab やマウスで移る先からフォーカスを奪い、次に打った値が入らない。
  useEffect(() => {
    const el = ref.current
    if (el === null || !focusLost(el)) return
    if (el.contains(document.activeElement)) {
      el.focus()
      return
    }
    const timer = window.setTimeout(() => {
      if (el.isConnected && focusLost(el)) el.focus()
    }, 0)
    return () => window.clearTimeout(timer)
  })
  return (
    <div
      className={zero ? styles.backdrop : 'dialog-backdrop'}
      // 窓の外（背景）を押しても、フォーカスを動かさない（窓を開くボタンの2度押しの2回目もここに当たる）。背景は後ろの画面の枠
      // （タブの中身など、フォーカスを受ける要素）の中にあり、止めないとフォーカスがその枠へ移って、後ろの操作へ Tab で移れる（#821、HZ-006・HZ-104）。
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) e.preventDefault()
      }}
    >
      <div
        ref={ref}
        role="dialog"
        aria-modal="true"
        aria-labelledby={id}
        tabIndex={-1}
        // 見た目の決まりの形では、いつも見出しから操作の列までを1画面に収め、DialogBody だけをスクロールさせる（5.9節）。
        className={zero ? `${styles.dialog} ${wide ? styles.wide : ''}` : fit === true ? 'dialog dialog-fit' : 'dialog'}
        onBlur={() => {
          // 押せなくなったボタンからフォーカスが外れたとき（focusout の先がない）。外れた後の状態を見てから戻す。
          window.setTimeout(() => {
            const el = ref.current
            if (el !== null && el.isConnected && focusLost(el)) el.focus()
          }, 0)
        }}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && onCancel) {
            e.stopPropagation()
            onCancel()
            return
          }
          if (e.key !== 'Tab' || ref.current === null) return
          const items = tabStops(ref.current)
          // 押せる操作がない間（送信中など）は、フォーカスをダイアログの中に留める。
          if (items.length === 0) {
            e.preventDefault()
            return
          }
          const active = document.activeElement
          const at = items.findIndex((item) => item === active || sameRadioGroup(item, active))
          // ダイアログそのもの・文（tabIndex=-1）にフォーカスがあるときも、外へ出さず中の操作へ移す。
          const wrap = at === -1 || (e.shiftKey ? at === 0 : at === items.length - 1)
          if (!wrap) return
          e.preventDefault()
          items[e.shiftKey ? items.length - 1 : 0].focus()
        }}
      >
        <h2 id={id} ref={titleRef} tabIndex={focusTitle === true || focusTitleOnChange ? -1 : undefined} className={zero ? styles.title : undefined}>
          {title}
        </h2>
        {children}
      </div>
    </div>
  )
}

/** 1つの選択肢の組（同じ名前のラジオボタン）は、Tab では1か所にしか止まらない（中は矢印で移る）。 */
function sameRadioGroup(a: Element | null, b: Element | null): boolean {
  return a instanceof HTMLInputElement && b instanceof HTMLInputElement && a.type === 'radio' && b.type === 'radio' && a.name !== '' && a.name === b.name && a.form === b.form
}

/**
 * Tab で止まる所（画面の順）。端で折り返すのに使う。選択肢の組は、選んでいる1つ（なければ最初の1つ）だけを数える：全部を数えると、
 * 2つ目を選んでいるとき Shift+Tab で組の先頭とみなされず、窓の後ろへ出る（検査の取消の窓。#821）。
 */
function tabStops(dialog: HTMLElement): HTMLElement[] {
  const all = Array.from(dialog.querySelectorAll<HTMLElement>('button, input, textarea, select, a[href], summary, [tabindex="0"]')).filter(
    (el) => el.tabIndex >= 0 && !el.matches(':disabled') && el.closest('[hidden]') === null,
  )
  return all.filter((el) => {
    if (!(el instanceof HTMLInputElement) || el.type !== 'radio') return true
    const group = all.filter((other) => other === el || sameRadioGroup(other, el)) as HTMLInputElement[]
    return el === (group.find((r) => r.checked) ?? group[0])
  })
}

/**
 * 開いている窓からフォーカスが失われたか：どこにもない・body に落ちた、中の押せなくなった要素に残っている、窓を包む後ろの枠（タブの中身など）へ出た。
 * 別の重なる画面など、外の別の要素にあるフォーカスは奪わない。
 */
function focusLost(dialog: HTMLElement): boolean {
  const active = document.activeElement
  if (active === null || active === document.body) return true
  if (dialog.contains(active)) return (active as HTMLButtonElement | HTMLInputElement).disabled === true
  return active.contains(dialog)
}

/** 確かめのダイアログの、対象の患者の枠（5.9節の2。UI-5-1）。氏名は見出しと同じ大きさの太字にし、見出しより小さくしない（VD-3-3）。 */
export function DialogPatient({
  name,
  nameKana,
  patientNumber,
  birth,
  sex,
  label = '対象の患者',
  marks,
  strongIdentity = false,
}: {
  name: ReactNode
  nameKana?: ReactNode
  patientNumber: ReactNode
  birth: ReactNode
  sex: ReactNode
  /** 枠の頭の言葉。画面の設計が「対象の患者：」の型（UW の 3.4）を決めた窓は、その形を渡す（#545 の戻す窓）。 */
  label?: string
  /** 帯2と同じ患者の印（同じ読みの患者ありなど。Mark で渡す）。窓のために患者を別に読まない（#848 の窓D5。DU-5）。 */
  marks?: ReactNode
  /**
   * 生年月日と患者IDも、氏名と同じ大きさ・太さで出す（同姓同名を見分けてから行う登録の窓。REQ-801 の2、care-enrollment.md 11.4）。
   * 値の前に「生年月日」「患者ID」の言葉を小さく添え、2行に分ける。
   */
  strongIdentity?: boolean
}) {
  if (strongIdentity)
    return (
      <div className={`${styles.patient} ${styles.strong}`} data-part="dialog-patient">
        <span className={styles.patientLabel}>{label}</span>
        <div className={styles.strongLine}>
          <span className={styles.patientName}>{name}</span>
          {nameKana !== undefined && <span>{nameKana}</span>}
          <span>
            <span className={styles.strongKey}>性別</span>
            {sex}
          </span>
        </div>
        <div className={styles.strongLine}>
          <span>
            <span className={styles.strongKey}>生年月日</span>
            <span className={styles.strongValue}>{birth}</span>
          </span>
          <span>
            <span className={styles.strongKey}>患者ID</span>
            <span className={styles.strongValue}>{patientNumber}</span>
          </span>
        </div>
        {marks}
      </div>
    )
  return (
    <div className={styles.patient} data-part="dialog-patient">
      <span className={styles.patientLabel}>{label}</span>
      <span className={styles.patientName}>{name}</span>
      {nameKana !== undefined && <span>（{nameKana}）</span>}
      <span>
        患者ID {patientNumber}
      </span>
      <span>{birth}</span>
      <span>{sex}</span>
      {marks}
    </div>
  )
}

/** 患者の枠のすぐ下に置く、確かめに要る行（受付の行など。5.9節の3）。アレルギーの行は Mark を中に置く。 */
export function DialogContext({ children }: { children: ReactNode }) {
  return <div className={styles.context}>{children}</div>
}

/** 内容の全体（5.9節の5）。ダイアログの中でここだけがスクロールし、見出し・患者・操作の列は見えたままにする。 */
export function DialogBody({ label, children, bodyRef }: { label: string; children: ReactNode; /** 開いた後に区画を送る窓だけが渡す（記録の確定の窓。#821）。 */ bodyRef?: Ref<HTMLElement> }) {
  return (
    <section ref={bodyRef} className={styles.body} aria-label={label} tabIndex={0}>
      {children}
    </section>
  )
}

/**
 * 見比べるための内容（同じ受付の他の処方など）。内容の全体（DialogBody）の中、確かめる内容の後ろに置き、
 * 見出しで「確定するものではない」ことを文字で分ける（#664 で決めた置き場。visual-design.md 5.9節）。
 */
export function DialogCompare({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className={styles.compare} aria-label={title}>
      <h3 className={styles.compareTitle}>{title}</h3>
      {children}
    </section>
  )
}

/** 確定できない理由（5.9節の7。UI-5-7）。押せないときだけ、操作の列のすぐ上に文字で出す。 */
export function DialogCannot({ children }: { children: ReactNode }) {
  return (
    <p className={styles.cannot} role="status">
      {children}
    </p>
  )
}

/** 操作の列（5.9節の8）：左に「やめる」、伸びる空きを挟んで右に実行のボタン（UI-5-3・VD-4-2）。 */
export function DialogActions({ cancel, action }: { cancel: ReactNode; action: ReactNode }) {
  return (
    <div className={styles.actions}>
      {cancel}
      <span className={styles.spacer} />
      {action}
    </div>
  )
}
