// #1451（受付の担当医の候補で、同じ氏名の医師を利用者ID で見分ける。リスクA）の実装前の受入テスト。受付を作る段（AcceptPanel）の側。
// 危険事象の一覧 HZ-805 の残り（登録し直した医師と古い職員が同じ氏名で並び、取り違えて選ぶ）。docs/specs/staff-administration.md 21.8。
// 候補の応答の利用者ID の項目は userId と置いた（ほかの口と同じ名前。サーバーの側は Issue1451NamesakePhysicianAcceptanceTests.cs）。
// 利用者ID の置き方（括弧など）は決めず、「その医師の利用者ID が読めて、もう1人の利用者ID と取り違えないこと」を照らす。
// 名前の頭の【回帰】は、実装の前から通る試験（同じ氏名がないときの見え方を変えないこと）。架空の職員・患者だけを使う。
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AppointmentRow } from '../appointments/api'
import type { PatientId } from '../patients/patientId'
import { AcceptPanel, type AcceptTarget } from './AcceptPanel'

type Physician = { staffId: string; displayName: string; userId: string }

/** 登録し直した医師と、古い職員。利用者ID は、一方がもう一方の一部にならない値。 */
const older: Physician = { staffId: 'd-old', displayName: '架空 一郎', userId: 'dr-ichiro' }
const newer: Physician = { staffId: 'd-new', displayName: '架空 一郎', userId: 'ichiro-2026' }
const other: Physician = { staffId: 'd-2', displayName: '架空 二郎', userId: 'dr-jiro' }
const pairs: [string, Physician, Physician][] = [
  ['古い職員', older, newer],
  ['登録し直した医師', newer, older],
]

const internal = { id: 'dep-1', code: '01', name: '内科' }
const target: AcceptTarget = { patientId: 'p-1' as PatientId, patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', linkedPatients: [] }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** 候補の応答と、受付の作成の答え（先頭から使い、なくなれば 201）だけを返す偽のサーバー。送った受付の本文を返す。 */
function serve(physicians: readonly Physician[], creates: (() => Promise<Response>)[] = []) {
  const sent: Record<string, unknown>[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/reception/options') return json({ departments: [internal], physicians })
      if (url === '/api/encounters' && init?.method === 'POST') {
        sent.push(JSON.parse(String(init.body)) as Record<string, unknown>)
        const next = creates.shift()
        return next === undefined ? json({ encounterId: 'e-new', status: 'accepted' }, 201) : next()
      }
      if (url === '/api/encounters/e-new') {
        const chosen = physicians.find((p) => p.staffId === sent.at(-1)?.attendingPhysician)
        return json({
          encounterId: 'e-new',
          patientId: 'p-1',
          serviceDate: '2026-12-04',
          acceptedAt: '2026-12-04T01:42:00Z',
          department: internal,
          attendingPhysician: { staffId: chosen?.staffId, displayName: chosen?.displayName },
          visitKind: 'return',
          status: 'accepted',
        })
      }
      return new Response('', { status: 404 })
    }),
  )
  return sent
}

async function openPanel(fromAppointment: AppointmentRow | null = null) {
  const onAccepted = vi.fn<(text: string) => void>()
  render(<AcceptPanel target={target} onCancel={() => undefined} onAccepted={onAccepted} onOpenOther={() => undefined} onDirtyChange={() => undefined} fromAppointment={fromAppointment} today="2026-12-04" />)
  const panel = await screen.findByRole('region', { name: /受付を作る/ })
  return { panel, onAccepted, select: within(panel).getByLabelText('担当医*') as HTMLSelectElement }
}

const optionOf = (select: HTMLSelectElement, p: Physician) => {
  const found = Array.from(select.options).filter((o) => o.value === p.staffId)
  expect(found, `${p.userId} の候補がちょうど1つでない`).toHaveLength(1)
  return found[0] as HTMLOptionElement
}
const chosenText = (select: HTMLSelectElement) => {
  expect(select.selectedOptions).toHaveLength(1)
  return select.selectedOptions[0]?.textContent ?? ''
}

function fillRest(panel: HTMLElement) {
  fireEvent.click(within(panel).getByRole('radio', { name: '内科' }))
  fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
}

const appointmentWith = (p: Physician): AppointmentRow => ({
  appointmentId: 'a-1',
  patientId: 'p-1' as PatientId,
  serviceDate: '2026-12-04',
  startTime: '10:00',
  durationMinutes: 15,
  department: internal,
  attendingPhysician: { staffId: p.staffId, displayName: p.displayName },
  kind: 'consultation',
  status: 'booked',
  overdue: false,
  encounterId: null,
  cancelReasonKind: null,
  hasMemo: false,
  lastSequence: 1,
  encounterMismatch: false,
  mismatchEncounterId: null,
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1451・HZ-805（受付を作る段だけ）：同じ氏名の医師が候補に2人いる', () => {
  it('候補の1つ1つに、その医師の氏名と利用者ID が出る。もう1人の利用者ID は混ざらない。氏名の違う医師の候補も選べる', async () => {
    serve([older, other, newer])
    const { select } = await openPanel()

    for (const [, self, twin] of pairs) {
      const text = optionOf(select, self).textContent
      expect(text).toContain(self.displayName)
      expect(text).toContain(self.userId)
      expect(text).not.toContain(twin.userId)
    }
    const jiro = optionOf(select, other).textContent
    expect(jiro).toContain('架空 二郎')
    expect(jiro).not.toContain(older.userId)
    expect(jiro).not.toContain(newer.userId)
    expect(select.value).toBe('') // 見分ける手がかりを足しても、既定の値は入れない（visit-flow.md 14.4）
  })

  it.each([
    ['空白が全角と半角', '架空　一郎', '架空 一郎'],
    ['空白の有無', '架空一郎', '架空 一郎'],
    ['英字の全角と半角', 'ＴＥＳＴ 一郎', 'TEST 一郎'],
  ])('同じ氏名かは、職員の管理の画面と同じ決まり（空白を除き、全角と半角をそろえる。staff-administration.md 20.5）で比べる：%s', async (_, a, b) => {
    serve([{ ...older, displayName: a }, { ...newer, displayName: b }])
    const { select } = await openPanel()

    expect(optionOf(select, older).textContent).toContain(older.userId)
    expect(optionOf(select, newer).textContent).toContain(newer.userId)
  })

  it.each(pairs)('%sを選ぶ：選んだ後の欄と、受け付けた後の知らせに、選んだ人の利用者ID だけが出て、その人の職員ID を送る', async (_, self, twin) => {
    const sent = serve([older, other, newer])
    const { panel, onAccepted, select } = await openPanel()
    fillRest(panel)
    fireEvent.change(select, { target: { value: self.staffId } })

    expect(chosenText(select)).toContain(self.userId)
    expect(chosenText(select)).not.toContain(twin.userId)

    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))
    await vi.waitFor(() => expect(onAccepted).toHaveBeenCalledTimes(1))
    expect(sent.map((b) => b.attendingPhysician)).toEqual([self.staffId])
    const done = onAccepted.mock.calls[0]?.[0] ?? ''
    expect(done).toMatch(/^受付しました：患者ID 0012340 架空　太郎　内科　担当 架空 一郎/)
    expect(done).toContain(self.userId)
    expect(done).not.toContain(twin.userId)
  })

  it('選び直す：先に選んだ人の利用者ID は残らず、後に選んだ人を送る', async () => {
    const sent = serve([older, newer])
    const { panel, onAccepted, select } = await openPanel()
    fillRest(panel)
    fireEvent.change(select, { target: { value: older.staffId } })
    fireEvent.change(select, { target: { value: newer.staffId } })
    expect(chosenText(select)).toContain(newer.userId)
    expect(chosenText(select)).not.toContain(older.userId)

    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))
    await vi.waitFor(() => expect(onAccepted).toHaveBeenCalledTimes(1))
    expect(sent.map((b) => b.attendingPhysician)).toEqual([newer.staffId])
    expect(onAccepted.mock.calls[0]?.[0]).toContain(newer.userId)
    expect(onAccepted.mock.calls[0]?.[0]).not.toContain(older.userId)
  })

  it.each(pairs)('途中で止まった（応答がない）・二重に送る：%sを選んだことが分からない間も見え、確かめ直しは同じ人・同じ requestId で送り、知らせもその人', async (_, self, twin) => {
    const sent = serve([older, newer], [() => Promise.reject(new TypeError('offline')), async () => json({ encounterId: 'e-new', status: 'accepted' })])
    const { panel, onAccepted, select } = await openPanel()
    fillRest(panel)
    fireEvent.change(select, { target: { value: self.staffId } })
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))

    const again = await within(panel).findByRole('button', { name: '受付されたか確かめる' })
    expect(chosenText(select)).toContain(self.userId)
    expect(chosenText(select)).not.toContain(twin.userId)
    expect(select.disabled).toBe(true)
    fireEvent.click(again)

    await vi.waitFor(() => expect(onAccepted).toHaveBeenCalledTimes(1))
    expect(sent).toHaveLength(2)
    expect(sent[1]).toEqual(sent[0])
    expect(sent[0]?.attendingPhysician).toBe(self.staffId)
    expect(onAccepted.mock.calls[0]?.[0]).toContain(self.userId)
    expect(onAccepted.mock.calls[0]?.[0]).not.toContain(twin.userId)
  })

  it.each(pairs)('予約から受け付ける：予約の担当医（%s）が初めの値に入ったとき、どちらかが選ばずに読める', async (_, self, twin) => {
    serve([older, newer])
    const { select } = await openPanel(appointmentWith(self))

    await vi.waitFor(() => expect(select.value).toBe(self.staffId))
    expect(chosenText(select)).toContain(self.userId)
    expect(chosenText(select)).not.toContain(twin.userId)
  })
})

describe('#1451（受付を作る段だけ）：同じ氏名の医師がいない', () => {
  it('【回帰】候補も、選んだ後の欄も、受け付けた後の知らせも、今と同じ（氏名だけ）。応答に利用者ID があっても、段のどこにも出さない', async () => {
    serve([older, other])
    const { panel, onAccepted, select } = await openPanel()
    expect(Array.from(select.options).map((o) => o.textContent)).toEqual(['選んでください', '架空 一郎', '架空 二郎'])
    fillRest(panel)
    fireEvent.change(select, { target: { value: older.staffId } })
    expect(chosenText(select)).toBe('架空 一郎')
    for (const p of [older, other]) expect(panel.textContent).not.toContain(p.userId)

    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))
    await vi.waitFor(() => expect(onAccepted).toHaveBeenCalledTimes(1))
    expect(onAccepted.mock.calls[0]?.[0]).toBe('受付しました：患者ID 0012340 架空　太郎　内科　担当 架空 一郎　再診　10:42')
  })
})
