// 画面G（訂正の確かめ待ち。patients-ui.md 4.9節）と画面H（同一人物の疑いの一覧。4.10節）。
// どちらも読むたびに監査に patient.searched が1件残るので、開いたときと［読み直す］のときだけ読む。
// 器（#820 の画面の設計7節）：見出しの行と下の帯は動かさず、表の区画だけを送る。G は選んだ行の帯から開く。
// H は1組に患者が2人いて「選んだ患者」が決まらないので、帯を置かず、行の患者IDのボタンで開く。
// 一覧から直接「確かめた」にする操作・統合の操作は置かない。
import { useEffect, useRef, useState } from 'react'
import { fetchActiveLinks, fetchReviews, fieldLabels, staffName, type IdentityRow, type LinkListItem, type ReviewItem } from './api'
import { formatBirth, formatDateTime, formatPatientNumber, sexLabels } from './format'
import { identityText, useFailureText } from './env'
import { Button, Notice, PatientNumber, StateLabel, Table, ZeroLook, type Column } from '../ui'
import { BandIdentity, BandNotChosen } from './BandIdentity'
import frame from './PatientFrame.module.css'
import styles from './ListScreens.module.css'
import { fieldLabel } from './insurance/text'

type Open = (row: IdentityRow) => void

function OpenNumber({ row, onOpen }: { row: IdentityRow; onOpen: Open }) {
  return (
    <Button variant="quiet" aria-label={`開く：${identityText(row)}`} onClick={() => onOpen(row)}>
      {formatPatientNumber(row.patientNumber)}
    </Button>
  )
}

type Load<T> = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'done'; value: T; at: Date }

/** 行の「対象」（insurance.md 13.9節）。表にない kind は落とさず「不明な種類（符号）」と出す。 */
function targetText(i: ReviewItem): string {
  if (i.kind === 'demographics') return '基本情報'
  if (i.kind === 'insurance') return i.insuranceKind === 'medical' ? '保険（主保険）' : i.insuranceKind === 'public_expense' ? '保険（公費）' : '保険'
  return `不明な種類（${i.kind}）`
}

/** 行の「訂正した項目」。保険の訂正は 13.8節の項目名、取消は「取消」のラベル（UI-4-1）。番号は出さない（一覧は番号を返さない。5.7節）。 */
function changedCell(i: ReviewItem) {
  if (i.kind === 'insurance') {
    if (i.changeKind === 'retracted') return <StateLabel kind="voided" />
    return i.changedFields.map(fieldLabel).join('・')
  }
  if (i.kind === 'demographics') return i.changedFields.map((f) => fieldLabels[f] ?? f).join('・')
  return i.changedFields.join('・')
}

const reviewColumns: Column<ReviewItem>[] = [
  { key: 'at', header: '訂正した日時', noWrap: true, cell: (i) => formatDateTime(i.recordedAt) },
  { key: 'patientNumber', header: '患者ID', noWrap: true, cell: (i) => <PatientNumber value={i.patient.patientNumber} /> },
  // 基本情報の行の氏名は訂正後の氏名、保険の行は今の氏名（13.9節）。
  {
    key: 'name',
    header: '氏名',
    cell: (i) => (
      <>
        {i.patient.name}
        {i.kind === 'demographics' && '（訂正後）'}
      </>
    ),
  },
  { key: 'kana', header: 'カナ', cell: (i) => i.patient.nameKana },
  { key: 'birth', header: '生年月日', noWrap: true, cell: (i) => formatBirth(i.patient.birthDate, i.patient.age) },
  { key: 'target', header: '対象', noWrap: true, cell: targetText },
  { key: 'fields', header: '訂正した項目', cell: changedCell },
  { key: 'by', header: '訂正した職員', cell: (i) => staffName(i.recordedBy) },
]

export function ReviewsScreen({ onOpen }: { onOpen: (row: IdentityRow, item: ReviewItem) => void }) {
  const [state, setState] = useState<Load<{ items: ReviewItem[]; truncated: boolean }>>({ kind: 'loading' })
  const [round, setRound] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const failure = useFailureText()
  useEffect(() => {
    let live = true
    fetchReviews()
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setState({ kind: 'failed', message: '一覧を読み込めませんでした。［読み直す］を押してください。' })
          return
        }
        setState({ kind: 'done', value: r.value, at: new Date() })
        // 選んでいた訂正が一覧から消えたら、選びを外す
        setSelectedId((id) => (r.value.items.some((i) => i.versionId === id) ? id : null))
      })
      .catch((e: unknown) => {
        if (live) setState({ kind: 'failed', message: failure(e, '一覧を読み込めませんでした') })
      })
    return () => {
      live = false
    }
  }, [round, failure])
  const load = () => {
    setState({ kind: 'loading' })
    setRound((n) => n + 1)
  }
  const count = state.kind === 'done' ? `（${state.value.items.length}件）` : ''
  const items = state.kind === 'done' ? state.value.items : []
  // 画面の側から行を選ばない（#1409、HZ-015・HZ-001）：選ばれるのは、職員が選んだ訂正だけ
  const selected = items.find((i) => i.versionId === selectedId) ?? null
  return (
    <section aria-labelledby="reviews-title" className={frame.screen}>
      <ZeroLook>
        <div className={frame.head}>
          <h1 id="reviews-title" className={frame.title}>
            訂正の確かめ待ち{count}
          </h1>
          {state.kind === 'done' && <span className={frame.muted}>{formatDateTime(state.at.toISOString()).slice(11)} の時点</span>}
          <Button onClick={load}>読み直す</Button>
          {state.kind === 'done' && state.value.truncated && <span>古い順に200件を出しています。</span>}
        </div>
        {items.length > 0 && (
          <div className={frame.fixed}>
            <p>行を選んで［患者を開く］を押すと、その患者を開きます。確かめの記録は、患者を開いてから行います。保険の番号は、患者を開くと見られます。</p>
          </div>
        )}
        <div className={`${frame.area} ${frame.list}`}>
          {state.kind === 'loading' && (
            <p role="status" className={frame.message}>
              読み込んでいます…
            </p>
          )}
          {state.kind === 'failed' && (
            <div className={frame.padded}>
              <Notice kind="error">{state.message}</Notice>
            </div>
          )}
          {state.kind === 'done' && items.length === 0 && (
            <p role="status" className={frame.message}>
              確かめ待ちの訂正はありません。
            </p>
          )}
          {items.length > 0 && (
            <Table
              caption="訂正の確かめ待ち。↑↓ で行を選び、Enter で患者を開きます"
              captionHidden
              columns={reviewColumns}
              rows={items}
              rowKey={(i) => i.versionId}
              rowLabel={(i) => `${formatDateTime(i.recordedAt)}  ${identityText(i.patient)}  ${targetText(i)}`}
              emptyText=""
              selectedKey={selected?.versionId ?? null}
              onSelect={(i) => setSelectedId(i.versionId)}
              onRowFocus={(i) => setSelectedId(i.versionId)}
              onOpen={(i) => onOpen(i.patient, i)}
            />
          )}
        </div>
        {selected === null && items.length > 0 && <BandNotChosen text="訂正を選んでいません。一覧の行を選んでください。" />}
        {selected !== null && (
          <section aria-label="選んだ行の操作" className={frame.band}>
            <BandIdentity row={selected.patient}>
              <div>
                対象：{targetText(selected)}　訂正した項目：{changedCell(selected)}
              </div>
            </BandIdentity>
            <div className={frame.bandActions}>
              <Button variant="primary" onClick={() => onOpen(selected.patient, selected)}>
                患者を開く
              </Button>
            </div>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}

function PersonCells({ row, onOpen }: { row: IdentityRow | undefined; onOpen: Open }) {
  if (row === undefined) return <td colSpan={5}>（表示できない患者）</td>
  return (
    <>
      <td>
        <OpenNumber row={row} onOpen={onOpen} />
      </td>
      <td>{row.name}</td>
      <td>{row.nameKana}</td>
      <td className={styles.nowrap}>{formatBirth(row.birthDate, row.age)}</td>
      <td>{sexLabels[row.sex]}</td>
    </>
  )
}

export function LinksScreen({ onOpen }: { onOpen: Open }) {
  const [offset, setOffsetValue] = useState(0)
  const [state, setState] = useState<Load<{ items: LinkListItem[]; total: number }>>({ kind: 'loading' })
  const failure = useFailureText()
  const headingRef = useRef<HTMLHeadingElement>(null)
  const areaRef = useRef<HTMLDivElement>(null)
  /** 100組ずつ送る。押したボタンは読み込みの間なくなるので、フォーカスを見出しへ移す（UI-7-6）。 */
  const setOffset = (next: number) => {
    setState({ kind: 'loading' })
    setOffsetValue(next)
    areaRef.current?.scrollTo?.({ top: 0 })
    headingRef.current?.focus()
  }
  useEffect(() => {
    let live = true
    fetchActiveLinks(offset)
      .then((r) => {
        if (live) setState(r.ok ? { kind: 'done', value: r.value, at: new Date() } : { kind: 'failed', message: '一覧を読み込めませんでした。時間をおいてもう一度開いてください。' })
      })
      .catch((e: unknown) => {
        if (live) setState({ kind: 'failed', message: failure(e, '一覧を読み込めませんでした') })
      })
    return () => {
      live = false
    }
  }, [offset, failure])
  const paged = state.kind === 'done' && state.value.total > 0 && (offset > 0 || offset + 100 < state.value.total)
  return (
    <section aria-labelledby="links-list-title" className={frame.screen}>
      <ZeroLook>
        <div className={frame.head}>
          <h1 id="links-list-title" ref={headingRef} tabIndex={-1} className={frame.title}>
            同一人物の疑いの一覧
          </h1>
          {state.kind === 'done' && state.value.total > 0 && (
            <span>
              全 {state.value.total} 組のうち {offset + 1}〜{offset + state.value.items.length} 組目
            </span>
          )}
          <span className={frame.muted}>印を付けた理由は、患者を開くと見られます。</span>
        </div>
        <div className={frame.area} ref={areaRef}>
          {state.kind === 'loading' && (
            <p role="status" className={frame.message}>
              読み込んでいます…
            </p>
          )}
          {state.kind === 'failed' && (
            <div className={frame.padded}>
              <Notice kind="error">{state.message}</Notice>
            </div>
          )}
          {state.kind === 'done' && state.value.total === 0 && (
            <p role="status" className={frame.message}>
              同一人物の疑いの印が付いた患者はいません。
            </p>
          )}
          {state.kind === 'done' && state.value.total > 0 && (
            <table className={styles.pairs}>
              <caption className="visually-hidden">同一人物の疑いの組。1組の2人を上下に並べています。患者IDを押すと、その患者を開きます</caption>
              <thead>
                <tr>
                  <th scope="col">患者ID</th>
                  <th scope="col">氏名</th>
                  <th scope="col">カナ</th>
                  <th scope="col">生年月日（年齢）</th>
                  <th scope="col">性別</th>
                  <th scope="col">付けた日時</th>
                  <th scope="col">付けた職員</th>
                </tr>
              </thead>
              {state.value.items.map((i) => (
                <tbody key={i.linkId}>
                  <tr>
                    <PersonCells row={i.patients[0]} onOpen={onOpen} />
                    <td rowSpan={2} className={styles.nowrap}>
                      {formatDateTime(i.createdAt)}
                    </td>
                    <td rowSpan={2}>{staffName(i.createdBy)}</td>
                  </tr>
                  <tr>
                    <PersonCells row={i.patients[1]} onOpen={onOpen} />
                  </tr>
                </tbody>
              ))}
            </table>
          )}
        </div>
        {paged && (
          <div className={frame.band}>
            <div className={frame.bandActions}>
              {offset > 0 && <Button onClick={() => setOffset(Math.max(0, offset - 100))}>前の100組</Button>}
              {offset + 100 < state.value.total && <Button onClick={() => setOffset(offset + 100)}>次の100組</Button>}
            </div>
          </div>
        )}
      </ZeroLook>
    </section>
  )
}
