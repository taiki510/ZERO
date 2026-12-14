// 画面G（訂正の確かめ待ち。patients-ui.md 4.9節）と画面H（同一人物の疑いの一覧。4.10節）。
// どちらも読むたびに監査に patient.searched が1件残るので、開いたときと［読み直す］のときだけ読む。
// 一覧から直接「確かめた」にする操作・統合の操作は置かない。
import { useEffect, useState } from 'react'
import { fetchActiveLinks, fetchReviews, fieldLabels, staffName, type IdentityRow, type LinkListItem, type ReviewItem } from './api'
import { formatBirth, formatDateTime, formatPatientNumber, sexLabels } from './format'
import { identityText, useFailureText } from './env'
import { Notice } from '../ui'

type Open = (row: IdentityRow) => void

function OpenNumber({ row, onOpen }: { row: IdentityRow; onOpen: Open }) {
  return (
    <button type="button" className="link-button" aria-label={`開く：${identityText(row)}`} onClick={() => onOpen(row)}>
      {formatPatientNumber(row.patientNumber)}
    </button>
  )
}

type Load<T> = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'done'; value: T; at: Date }

export function ReviewsScreen({ onOpen }: { onOpen: Open }) {
  const [state, setState] = useState<Load<{ items: ReviewItem[]; truncated: boolean }>>({ kind: 'loading' })
  const [round, setRound] = useState(0)
  const failure = useFailureText()
  useEffect(() => {
    let live = true
    fetchReviews()
      .then((r) => {
        if (live) setState(r.ok ? { kind: 'done', value: r.value, at: new Date() } : { kind: 'failed', message: '一覧を読み込めませんでした。［読み直す］を押してください。' })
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
  return (
    <section aria-labelledby="reviews-title">
      <h1 id="reviews-title">訂正の確かめ待ち{count}</h1>
      <p>
        <button type="button" onClick={load}>
          読み直す
        </button>
        {state.kind === 'done' && ` ${formatDateTime(state.at.toISOString()).slice(11)} の時点`}
      </p>
      {state.kind === 'loading' && <p role="status">読み込んでいます…</p>}
      {state.kind === 'failed' && <Notice kind="error">{state.message}</Notice>}
      {state.kind === 'done' && state.value.truncated && <p>古い順に200件を出しています。</p>}
      {state.kind === 'done' && state.value.items.length === 0 && <p role="status">確かめ待ちの訂正はありません。</p>}
      {state.kind === 'done' && state.value.items.length > 0 && (
        <table className="patient-table">
          <caption>行の患者IDを選ぶと、その患者を開きます。確かめの記録は、患者を開いてから行います。</caption>
          <thead>
            <tr>
              <th scope="col">訂正した日時</th>
              <th scope="col">患者ID</th>
              <th scope="col">氏名（訂正後）</th>
              <th scope="col">カナ</th>
              <th scope="col">生年月日</th>
              <th scope="col">訂正した項目</th>
              <th scope="col">訂正した職員</th>
            </tr>
          </thead>
          <tbody>
            {state.value.items.map((i) => (
              <tr key={i.versionId}>
                <td>{formatDateTime(i.recordedAt)}</td>
                <td>
                  <OpenNumber row={i.patient} onOpen={onOpen} />
                </td>
                <td>{i.patient.name}</td>
                <td>{i.patient.nameKana}</td>
                <td>{formatBirth(i.patient.birthDate, i.patient.age)}</td>
                <td>{i.changedFields.map((f) => fieldLabels[f] ?? f).join('・')}</td>
                <td>{staffName(i.recordedBy)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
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
      <td>{formatBirth(row.birthDate, row.age)}</td>
      <td>{sexLabels[row.sex]}</td>
    </>
  )
}

export function LinksScreen({ onOpen }: { onOpen: Open }) {
  const [offset, setOffsetValue] = useState(0)
  const [state, setState] = useState<Load<{ items: LinkListItem[]; total: number }>>({ kind: 'loading' })
  const failure = useFailureText()
  const setOffset = (next: number) => {
    setState({ kind: 'loading' })
    setOffsetValue(next)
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
  return (
    <section aria-labelledby="links-list-title">
      <h1 id="links-list-title">同一人物の疑いの一覧</h1>
      <p>印を付けた理由は、患者を開くと見られます。</p>
      {state.kind === 'loading' && <p role="status">読み込んでいます…</p>}
      {state.kind === 'failed' && <Notice kind="error">{state.message}</Notice>}
      {state.kind === 'done' && state.value.total === 0 && <p role="status">同一人物の疑いの印が付いた患者はいません。</p>}
      {state.kind === 'done' && state.value.total > 0 && (
        <>
          <p>
            全 {state.value.total} 組のうち {offset + 1}〜{offset + state.value.items.length} 組目
          </p>
          <table className="patient-table">
            <thead>
              <tr>
                <th scope="col" colSpan={5}>
                  一方の患者（患者ID・氏名・カナ・生年月日・性別）
                </th>
                <th scope="col" colSpan={5}>
                  もう一方の患者
                </th>
                <th scope="col">付けた日時</th>
                <th scope="col">付けた職員</th>
              </tr>
            </thead>
            <tbody>
              {state.value.items.map((i) => (
                <tr key={i.linkId}>
                  <PersonCells row={i.patients[0]} onOpen={onOpen} />
                  <PersonCells row={i.patients[1]} onOpen={onOpen} />
                  <td>{formatDateTime(i.createdAt)}</td>
                  <td>{staffName(i.createdBy)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p>
            {offset > 0 && (
              <button type="button" onClick={() => setOffset(Math.max(0, offset - 100))}>
                前の100組
              </button>
            )}
            {offset + 100 < state.value.total && (
              <button type="button" onClick={() => setOffset(offset + 100)}>
                次の100組
              </button>
            )}
          </p>
        </>
      )}
    </section>
  )
}
