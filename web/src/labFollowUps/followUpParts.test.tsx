// #1026 の実装で足した部品の画面の試験。受入テスト（patientSide.acceptance.test.tsx）が通らない道だけを置く。架空の患者・架空の検査だけを使う。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { Dialog } from '../ui'
import type { FollowUpSummary } from './api'
import { FollowUpLines } from './FollowUpLines'
import { WithdrawDialog, type WithdrawOutcome } from './WithdrawDialog'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const patient = { patientId: 'p-1', patientNumber: '0000215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1961-07-02', sex: 'male', age: 65, hasSameKana: true } as unknown as PatientDetail
const target = { followUpId: 'f-1', name: '電話で連絡', memo: '架空のメモ', state: 'pending', instructedBy: { staffId: 'd-1', displayName: '架空 一郎' }, instructedAt: '2026-12-16T06:05:00Z', collectedOn: '2026-12-14' }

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
