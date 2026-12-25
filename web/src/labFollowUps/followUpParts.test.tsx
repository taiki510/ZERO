// #1026 の実装で足した部品の画面の試験。受入テスト（patientSide.acceptance.test.tsx）が通らない道だけを置く。架空の患者・架空の検査だけを使う。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import type { LabReportDetail } from '../labResults/api'
import { ConfirmDialog, ReportView } from '../labResults/LabReport'
import { followUpsAboveText } from '../labResults/labText'
import type { DetailState, TableState } from '../labResults/useLabResults'
import { useReportWindows } from '../labResults/useReportWindows'
import { QuoteContext } from '../records/quotationContext'
import { Dialog } from '../ui'
import type { FollowUpSummary } from './api'
import { FollowUpLines } from './FollowUpLines'
import { WithdrawDialog, type WithdrawOutcome } from './WithdrawDialog'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const patient = { patientId: 'p-1', patientNumber: '0000215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1961-07-02', sex: 'male', age: 65, hasSameKana: true } as unknown as PatientDetail
const target = { followUpId: 'f-1', name: '電話で連絡', memo: '架空のメモ', state: 'pending', instructedBy: { staffId: 'd-1', displayName: '架空 一郎' }, instructedAt: '2026-12-16T06:05:00Z', collectedOn: '2026-12-14', specimenDoubt: null }

/** 送った本文を貯め、答えを順に返す。'cut' は通信が切れた。 */
function answers(...list: (number | 'cut')[]) {
  const sent: Record<string, unknown>[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (_url: RequestInfo | URL, init?: RequestInit) => {
      sent.push(JSON.parse(String(init?.body)) as Record<string, unknown>)
      const next = list.shift()
      if (next === undefined || next === 'cut') throw new TypeError('network')
      return new Response(JSON.stringify(next < 400 ? { followUpId: 'f-1' } : { type: next === 409 ? 'urn:zero:problem:lab-followup-completed' : 'about:blank', status: next }), {
        status: next,
        headers: { 'Content-Type': 'application/json' },
      })
    }),
  )
  return sent
}

describe('HZ-570・HZ-577 指示を取り下げる窓：記録できたか分からない間の送り直しと閉じ方', () => {
  const open = () => {
    const closed: WithdrawOutcome[] = []
    render(<WithdrawDialog patient={patient} target={target} onClose={(o) => closed.push(o)} />)
    fireEvent.change(screen.getByLabelText(/取り下げる理由/), { target: { value: '架空の理由' } })
    return closed
  }
  const press = () => fireEvent.click(screen.getByRole('button', { name: '取り下げる' }))

  it('通信が切れた後の送り直しが 403 でも、最初の操作を捨てない（その次も同じ requestId・同じ理由で送り、欄は変えられず、その理由が見える）', async () => {
    const sent = answers('cut', 403, 201)
    const closed = open()
    press()
    expect(await screen.findByText(/記録できたか分かりません/)).toBeTruthy()
    const reason = screen.getByLabelText(/取り下げる理由/) as HTMLTextAreaElement
    expect(reason.readOnly).toBe(true)
    expect(screen.getByText(/送り直すまで変えられません/)).toBeTruthy()
    press()
    await waitFor(() => expect(sent).toHaveLength(2))
    expect(await screen.findByText(/この操作の権限がありません/)).toBeTruthy()
    expect(reason.readOnly).toBe(true)
    press()
    await waitFor(() => expect(closed).toEqual([{ kind: 'done' }]))
    expect(sent.map((b) => [b.requestId, b.reason, b.patientId])).toEqual(Array.from({ length: 3 }, () => [sent[0]!.requestId, '架空の理由', 'p-1']))
  })

  it('分からないまま閉じたら「やめた」と扱わず、呼んだ画面に分からないと伝える', async () => {
    answers('cut')
    const closed = open()
    press()
    await screen.findByText(/記録できたか分かりません/)
    fireEvent.click(screen.getByRole('button', { name: 'やめる' }))
    expect(closed).toEqual([{ kind: 'unknown' }])
  })

  it('先に対応済みになっていた（409）ときは窓の中で知らせ、閉じるとその文を呼んだ画面に渡す。次に押したら新しい操作として送る', async () => {
    const sent = answers(409, 409)
    const closed = open()
    press()
    expect(await screen.findByText(/すでに対応済みになっています/)).toBeTruthy()
    press()
    await waitFor(() => expect(sent).toHaveLength(2))
    expect(sent[1]!.requestId).not.toBe(sent[0]!.requestId)
    await waitFor(() => expect((screen.getByRole('button', { name: 'やめる' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'やめる' }))
    expect(closed).toEqual([{ kind: 'refused', text: expect.stringContaining('すでに対応済みになっています') as string }])
  })
})

describe('HZ-575・V-12 報告の対応の欄', () => {
  it('指示を読めていないときは「対応の指示なし」と言い切らず、［対応を指示する］も出さない', () => {
    render(<FollowUpLines items={null} explainHere onInstruct={() => undefined} />)
    expect(screen.getByText(/読み込めていません/)).toBeTruthy()
    expect(screen.queryByText(/対応の指示なし/)).toBeNull()
    expect(screen.queryByRole('button')).toBeNull()
  })

  it('［受診時に説明したと記録する］は、長くなりうるメモより前に置く（メモがボタンを画面の外へ押し出さない）', () => {
    const f = { ...target, state: 'pending', handling: 'explain_at_visit', linkUnlinked: null, name: '受診時に説明', memo: '長いメモ' } as unknown as FollowUpSummary
    render(<FollowUpLines items={[f]} explainHere onExplain={() => undefined} />)
    const button = screen.getByRole('button', { name: '受診時に説明したと記録する' })
    expect(button.compareDocumentPosition(screen.getByText(/長いメモ/)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it('この場で説明を記録できる「受診時に説明」は、先に出された指示が3件あっても先頭に置く（ボタンが「ほか N件」やほかのメモの下に隠れない）。記録できない場所では、開いている指示を先にするだけ', () => {
    const of = (name: string, handling: string, state = 'pending') => ({ ...target, followUpId: name, name, handling, state, linkUnlinked: null }) as unknown as FollowUpSummary
    const items = [of('済んだ連絡', 'contact', 'completed'), of('電話で連絡', 'contact'), of('受診の案内', 'contact'), of('受診時に説明', 'explain_at_visit')]
    const names = () => screen.getAllByText(/^(済んだ連絡|電話で連絡|受診の案内|受診時に説明)$/).map((x) => x.textContent)
    render(<FollowUpLines items={items} explainHere onExplain={() => undefined} />)
    expect(names()).toEqual(['受診時に説明', '電話で連絡', '受診の案内'])
    expect(screen.getByRole('button', { name: '受診時に説明したと記録する' })).toBeTruthy()
    cleanup()
    render(<FollowUpLines items={items} explainHere={false} onExplain={() => undefined} />)
    expect(names()).toEqual(['電話で連絡', '受診の案内', '受診時に説明'])
  })
})

/** 架空の報告（1項目。取り込めていない訂正あり）。 */
const reportOf = (reviewState: LabReportDetail['reviewState']): LabReportDetail => ({
  patientId: 'p-1',
  reportId: 'r-1',
  accessionNo: 'K-1',
  collectedOn: '2026-12-14',
  reportedOn: '2026-12-15',
  sourceId: 'src-1',
  sourceName: '架空検査センター',
  reviewState,
  corrected: false,
  blockedCorrections: [{ rejectionId: 'x-1', rejectedAt: '2026-12-16T01:00:00Z', reason: 'identity-changed' }],
  orderedTests: ['HbA1c'],
  items: [{ resultId: 'res-1', versionNumber: 1, itemCode: 'HBA1C', itemName: 'HbA1c', valueText: '7.40', valueNumeric: 7.4, unit: '%', referenceLow: '4.6', referenceHigh: '6.2', referenceText: null, referenceComparison: 'above', labFlag: 'H', correctionState: 'none' }],
  liveLink: { linkNo: 1, method: 'auto', differingFields: [], reason: null, linkedBy: null, linkedAt: null, reviewer: null, reviews: [] },
}) as unknown as LabReportDetail

describe('HZ-573・HZ-579 報告の対応の欄の置き場（PR #1090 の臨床安全 S1・画面 U3）', () => {
  it('対応の欄は、上に留まる見出しに入れず、取り込めていない訂正の囲みの後・値の前に置く（長いメモが値と囲みを覆わない）', () => {
    const f = { ...target, handling: 'contact', linkUnlinked: false, memo: '長いメモ' } as unknown as FollowUpSummary
    render(<ReportView place="exam" detail={reportOf('reviewed')} canConfirm onConfirm={() => undefined} followUp={{ items: [f], explainHere: true, onInstruct: () => undefined }} notice={{ kind: 'done', text: '指示しました（10:11）。' }} />)
    const memo = screen.getByText(/長いメモ/)
    expect(memo.closest('header')).toBeNull()
    expect(memo.compareDocumentPosition(screen.getByText(/訂正が届きましたが、取り込めていません/)) & Node.DOCUMENT_POSITION_PRECEDING).toBeTruthy()
    expect(memo.compareDocumentPosition(screen.getByText('HbA1c')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    // 操作の結果の知らせは、留める見出しの中に残す（UI-6-9）
    expect(screen.getByText('指示しました（10:11）。').closest('header')).not.toBeNull()
  })
})

describe('V-12・UI-7-6 引用の案内の置き場と、［採取 …］から対応の欄への移り方（PR #1090 の画面 U4・動作確認 M3）', () => {
  const f = { ...target, handling: 'explain_at_visit', linkUnlinked: null } as unknown as FollowUpSummary

  it('引用の案内は、対応の欄の後・値の前に出す（［受診時に説明したと記録する］を押し下げない）', () => {
    render(
      <QuoteContext value={{ candidates: { kind: 'off' } } as never}>
        <ReportView place="exam" detail={reportOf('reviewed')} canConfirm onConfirm={() => undefined} followUp={{ items: [f], explainHere: true, onExplain: () => undefined }} quotable />
      </QuoteContext>,
    )
    const hint = screen.getByText(/下書きを保存すると使えます/)
    expect(hint.compareDocumentPosition(screen.getByRole('button', { name: '受診時に説明したと記録する' })) & Node.DOCUMENT_POSITION_PRECEDING).toBeTruthy()
    expect(hint.compareDocumentPosition(screen.getByText('HbA1c')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  const scrolled = vi.fn()
  const table = { kind: 'ok', at: new Date(), table: { reports: ['r-1', 'r-2'].map((reportId) => ({ reportId, followUps: [f] })) } } as unknown as TableState
  const ok: DetailState = { kind: 'ok', detail: reportOf('reviewed') }
  function Jump({ detail, openReportId }: { detail: DetailState; openReportId: string }) {
    const { followUp, showFollowUps } = useReportWindows({ patient, accessReason: null, table, detail, openReportId, reload: async () => 'kept', canConfirm: true, followUps: { staffName: '架空 一郎' }, visit: null })
    return (
      <>
        <button onClick={() => showFollowUps('r-1')}>採取 12/14</button>
        <textarea aria-label="S" />
        {detail.kind === 'ok' && followUp !== undefined && <div data-testid="report"><FollowUpLines {...followUp} /></div>}
      </>
    )
  }
  const press = () => {
    const go = screen.getByRole('button', { name: '採取 12/14' })
    go.focus()
    fireEvent.click(go)
  }
  const inLines = () => screen.getByTestId('report').contains(document.activeElement)
  const start = (detail: DetailState, openReportId = 'r-1') => {
    scrolled.mockClear()
    Element.prototype.scrollIntoView = scrolled
    return render(<Jump detail={detail} openReportId={openReportId} />)
  }
  afterEach(() => {
    delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView
  })

  it('報告がもう開いていても、押せば対応の欄へ送り、フォーカスを移す。もう一度押しても同じ', () => {
    start(ok)
    for (const times of [1, 2]) {
      press()
      expect(scrolled).toHaveBeenCalledTimes(times)
      expect(inLines()).toBe(true)
    }
  })

  it('別の報告から開くときは、読み終わってから1回だけ送る。その後の描き直しでは動かさない', () => {
    const view = start({ kind: 'loading' })
    press()
    expect(scrolled).not.toHaveBeenCalled()
    view.rerender(<Jump detail={ok} openReportId="r-1" />)
    expect(scrolled).toHaveBeenCalledTimes(1)
    expect(inLines()).toBe(true)
    screen.getByLabelText('S').focus()
    view.rerender(<Jump detail={{ ...ok }} openReportId="r-1" />)
    expect(scrolled).toHaveBeenCalledTimes(1)
    expect(document.activeElement).toBe(screen.getByLabelText('S'))
  })

  it('読み込みの間に記録の欄へ移っていたら、フォーカスを奪わない（打っている文字が欄に入らなくなるのを防ぐ）', () => {
    const view = start({ kind: 'loading' })
    press()
    screen.getByLabelText('S').focus()
    view.rerender(<Jump detail={ok} openReportId="r-1" />)
    expect(document.activeElement).toBe(screen.getByLabelText('S'))
  })

  it('読み込みの間に別の報告を選んだら、前の求めを捨てる', () => {
    const view = start({ kind: 'loading' })
    press()
    view.rerender(<Jump detail={{ kind: 'loading' }} openReportId="r-2" />)
    view.rerender(<Jump detail={ok} openReportId="r-2" />)
    view.rerender(<Jump detail={ok} openReportId="r-1" />)
    expect(scrolled).not.toHaveBeenCalled()
    expect(inLines()).toBe(false)
  })
})

describe('HZ-573 確認し直す窓の、隠れない1行（PR #1090 の画面 U1・コード R4）', () => {
  const told = (toldPatient: boolean | null) => ({ ...target, toldPatient }) as unknown as FollowUpSummary
  it('件数と、患者に伝えた件数・伝えたか読み込めない件数を書く。対応がなければ出さず、読めていなければ読めていないと書く', () => {
    expect(followUpsAboveText([told(true), told(false)])).toBe('この報告への対応：2件（患者に伝えた 1件）。値の表の下にあります。')
    expect(followUpsAboveText([told(null), told(false)])).toBe('この報告への対応：2件（患者に伝えた 0件、伝えたか読み込めない 1件）。値の表の下にあります。')
    expect(followUpsAboveText([])).toBeNull()
    expect(followUpsAboveText(null)).toMatch(/この報告への対応を読み込めていません。/)
  })

  it.each([
    ['対応がある', [told(true)], /この報告への対応：1件（患者に伝えた 1件）/],
    ['指示を読めていない', null, /この報告への対応を読み込めていません/],
  ])('%s とき、その1行は、窓の中でスクロールする内容の区画の外にある', (_name, items, text) => {
    render(<ConfirmDialog patient={patient} detail={reportOf('pending-corrected')} followUp={{ items, visit: null, staffName: '架空 一郎', onFinish: () => undefined }} onCancel={() => undefined} onDone={() => undefined} />)
    expect(screen.getByRole('region', { name: '確認する値' }).contains(screen.getByText(text))).toBe(false)
  })
})

describe('UI-7-6 Dialog の focusTitleOnChange：同じ窓が次の段に変わったら、フォーカスを見出しに移す', () => {
  function Steps() {
    const [next, setNext] = useState(false)
    return (
      <Dialog title={next ? '次の段' : '最初の段'} focusTitleOnChange>
        {next ? <p>中身</p> : <button onClick={() => setNext(true)}>進む</button>}
      </Dialog>
    )
  }
  it('押したボタンが次の段で消えても、フォーカスは見出しにある', async () => {
    render(<Steps />)
    fireEvent.click(screen.getByRole('button', { name: '進む' }))
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: '次の段' })))
  })
})
