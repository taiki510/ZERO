// 処方箋の画面（PS）の、受入テスト（prescriptionSlips.issue996.test.tsx）が見ていない細部。偽の API で、画面だけを出して確かめる（値はすべて架空）。
// 応答の形は受入テストの偽の API と同じ（src/Modules/Zero.Modules.Orders/PrescriptionSlipReader.cs の 8.1）。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { CountsBoard } from '../documents/documentCounts'
import type { PatientDetail } from '../patients/api'
import { PatientSlipsScreen } from './SlipLists'
import { SlipPaper } from './SlipPaper'
import { SlipsScreen } from './SlipsScreen'

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const other = { staffId: 'd-2', displayName: '試験 二郎' }
const clerk = { staffId: 'c-1', displayName: '試験 事務子' }
const patient = {
  patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, identityLinks: [],
} as unknown as PatientDetail

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: object = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

const preview = {
  patient: { patientNumber: '0012340', name: '試験　太郎', birthDateText: '架空の和暦', ageText: '満46歳', sex: 'male', relationship: null },
  insurance: { main: null, publicExpenses: [] },
  facility: { name: '架空内科クリニック', address: '架空県架空市1-1', phone: null, prefectureCode: '13', scoreTableCode: '1', institutionCode: '0000000' },
  prescriber: { name: '試験 一郎', signatureMode: 'seal' },
  slipDate: '2026-12-15', slipDateText: '令和8年12月15日',
  pages: [{ pageNumber: 1, pageCount: 1, lines: [{ lineNo: 1, drugName: '架空甲薬錠', quantityLabel: '1日分量', quantityText: '3錠', directionsText: '1日3回', noteText: null }] }],
  remarks: [], reissue: null,
}
const slip = (over: object = {}) => ({
  slipId: 'slip-1', issueNumber: 1, slipLabel: '3F9A21C0-1', versionNumber: 1, isCurrentVersion: true, status: 'current', issuedAt: '2026-12-15T01:20:00Z', issuedBy: clerk,
  reissueCause: null, reissueReason: null, slipDate: '2026-12-15', handover: null, settlement: null, insuranceChangedSincePrint: false, ...over,
})
const rx = (over: object = {}) => ({
  prescriptionId: 'rx-1', versionId: 'v-1', versionNumber: 1, state: 'current', correctionInProgress: null, slipStatus: 'not-printed', printable: true, blockers: [], preview,
  previewDigest: 'a'.repeat(64), usePeriodElapsed: false, usePeriodLastDate: '2026-12-18', firstSlipAfterServiceDate: false, insuranceOutOfPeriod: false,
  finalized: { finalizedAt: '2026-12-15T00:40:00Z', finalizedBy: doctor }, outdatedBy: null, slips: [], settlementRequired: false, newVersionPending: false, slipWaiver: null, ...over,
})
const body = (prescriptions: object[], over: object = {}) => ({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-15', serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok', prescriptions, ...over })
const encounter = () =>
  json({
    encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor,
    visitKind: 'return', status: 'examination_finished', statusSequence: 4, revert: null, manualRevertCount: 0, everExaminationFinished: true, openWork: [], insuranceSelection: null, eligibilityChecks: [], eligibility: 'none',
  })

type Fake = { slips: () => Response; encounter: () => Response; post: (path: string, body: Record<string, unknown>) => Response | Promise<Response> }

function show(fake: Partial<Fake> = {}, props: Partial<Parameters<typeof SlipsScreen>[0]> = {}) {
  const server: Fake = { slips: () => json(body([rx()])), encounter, post: () => problem(500, 'unexpected'), ...fake }
  const posts: { path: string; body: Record<string, unknown> }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = new URL(String(input), 'http://localhost').pathname
      if (init?.method === 'POST') {
        const sent = JSON.parse(String(init.body)) as Record<string, unknown>
        posts.push({ path, body: sent })
        return server.post(path, sent)
      }
      if (path === '/api/encounters/e-1/prescription-slips') return server.slips()
      if (path === '/api/encounters/e-1') return server.encounter()
      return new Response('', { status: 404 })
    }),
  )
  const late = vi.fn()
  const view = render(
    <SlipsScreen
      patient={patient} encounterId="e-1" accessReason={null} initialPrescriptionId={null} myName="試験 事務子" canPrint canWaive={false} canInsurance={false} back={null} onReception={null}
      askReason={() => Promise.resolve(null)} onLateIssue={late} onChanged={() => undefined} {...props}
    />,
  )
  return { server, posts, late, view }
}

beforeEach(() => {
  const area = document.createElement('div')
  area.id = 'slip-print'
  document.body.append(area)
  vi.stubGlobal('print', vi.fn())
})
afterEach(() => {
  cleanup()
  document.getElementById('slip-print')?.remove()
  vi.unstubAllGlobals()
})

describe('REQ-511 #996 PS を開いたとき（17.14・17.18）', () => {
  it('受付の時刻・診療科・担当医だけが読めなくても、処方箋の中身は出し、読めなかったことを見出しと窓に出す', async () => {
    show({ encounter: () => new Response('', { status: 500 }) })
    expect(await screen.findByText(/発行した紙|刷れない理由：なし/)).toBeTruthy()
    expect(screen.getAllByText(/受付の時刻・診療科・担当医を読み込めませんでした。/)).toHaveLength(1)
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて印刷する' }))
    const dialog = await screen.findByRole('dialog', { name: '処方箋を印刷する' })
    await within(dialog).findByText(/令和8年12月15日/)
    expect(dialog.textContent).toContain('受付の時刻・診療科・担当医を読み込めませんでした。')
  })

  it('保険なしで受け付けた受付（サーバーの insurance は null）でも、保険の欄が空の紙を見せて刷れる', async () => {
    show({ slips: () => json(body([rx({ preview: { ...preview, insurance: null } })], { insurance: { state: 'no-insurance' } })) })
    const button = await screen.findByRole<HTMLButtonElement>('button', { name: '内容を確かめて印刷する' })
    expect(button.disabled).toBe(false)
    expect(document.body.textContent).toContain('架空甲薬錠')
  })

  it('医療機関の情報が未登録（サーバーの見本の facility は null）でも、処方の中身と刷れない理由を出す', async () => {
    show({ slips: () => json(body([rx({ printable: false, previewDigest: null, preview: { ...preview, facility: null }, blockers: [{ code: 'facility-profile-missing', lineNo: null }] })], { facilityProfile: 'missing' })) })
    expect(await screen.findByText(/医療機関の情報（名称・所在地・医療機関コードなど）が登録されていません。/)).toBeTruthy()
    expect(document.body.textContent).toContain('架空甲薬錠')
    expect(screen.getByRole<HTMLButtonElement>('button', { name: '内容を確かめて印刷する' }).disabled).toBe(true)
  })

  it('別の患者の受付が返ってきたら、処方箋の中身も出さない（HZ-006）', async () => {
    show({ encounter: () => json({ encounterId: 'e-1', patientId: 'p-2', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'd', code: '01', name: '内科' }, attendingPhysician: other, visitKind: 'return', status: 'examination_finished', statusSequence: 4, revert: null, manualRevertCount: 0, everExaminationFinished: true, openWork: [], insuranceSelection: null, eligibilityChecks: [], eligibility: 'none' }) })
    expect(await screen.findByText(/処方箋の一覧を読み込めませんでした。/)).toBeTruthy()
    expect(document.body.textContent).not.toContain('試験 二郎')
    expect(document.body.textContent).not.toContain('架空甲薬錠')
  })

  it('刷れるときは操作の帯の印刷のボタンに、刷れないときは「刷れない理由」にフォーカスを置く', async () => {
    show()
    await waitFor(() => expect(document.activeElement?.textContent).toBe('内容を確かめて印刷する'))
    cleanup()
    show({ slips: () => json(body([rx({ printable: false, previewDigest: null, blockers: [{ code: 'facility-profile-missing', lineNo: null }] })])) })
    await screen.findByText(/医療機関の情報（名称・所在地・医療機関コードなど）が登録されていません。/)
    await waitFor(() => expect(document.activeElement?.textContent).toContain('刷れない理由：'))
  })
})

describe('REQ-511 #996 交付・始末・出さないの記録が断られたとき（17.5 の表。どれも、記録していないか先に記録があったことを言う）', () => {
  const printed = (over: object = {}) => json(body([rx({ slipStatus: 'printed', slips: [slip()], ...over })]))

  it.each([
    ['別の職員', { staffId: 'd-2', displayName: '試験 二郎' }, 'この紙は別の職員（試験 二郎）が先に渡したと記録しました（10:30）。'],
    ['自分', clerk, 'あなたが先に記録しています（10:30）。'],
  ])('交付：%sが先に記録していたら、氏名と時刻を出し、紙の行は記録ありになる', async (_, by, text) => {
    let recorded = false
    show({
      slips: () => printed(recorded ? { slips: [slip({ handover: { handedAt: '2026-12-15T01:30:00Z', handedBy: by } })] } : {}),
      post: () => {
        recorded = true
        return problem(409, 'slip-already-handed-over', { handedAt: '2026-12-15T01:30:00Z', handedBy: by.staffId })
      },
    })
    fireEvent.click(await screen.findByRole('button', { name: '渡したと記録する' }))
    expect(await screen.findByText(text)).toBeTruthy()
    await waitFor(() => expect(screen.queryByRole('button', { name: '渡したと記録する' })).toBeNull())
    expect(document.activeElement).not.toBe(document.body)
  })

  it('交付：結果が分からなければ、同じ要求の ID で送り直す', async () => {
    const answers = [problem(503, 'commit-outcome-unknown'), json({ slipId: 'slip-1', handedAt: '2026-12-15T01:30:00Z' })]
    const { posts } = show({ slips: () => printed(), post: () => answers.shift() ?? problem(500, 'unexpected') })
    fireEvent.click(await screen.findByRole('button', { name: '渡したと記録する' }))
    await screen.findByText(/渡したと記録できたかどうか確かめられませんでした。/)
    fireEvent.click(screen.getByRole('button', { name: '渡したと記録する' }))
    await waitFor(() => expect(posts).toHaveLength(2))
    expect(posts[1].body).toEqual(posts[0].body)
    await screen.findByText('渡したと記録しました。')
  })

  it('始末：別の職員が先に記録していたら、窓を閉じて氏名と時刻を出す', async () => {
    let recorded = false
    show({
      slips: () => printed(recorded ? { slips: [slip({ status: 'settled', settlement: { outcome: 'retrieved', note: null, settledAt: '2026-12-15T01:40:00Z', settledBy: other } })] } : {}),
      post: () => {
        recorded = true
        return problem(409, 'slip-already-settled', { settledAt: '2026-12-15T01:40:00Z', settledBy: other.staffId })
      },
    })
    fireEvent.click(await screen.findByRole('button', { name: '始末を記録する' }))
    const dialog = await screen.findByRole('dialog', { name: '今の紙の始末を記録する' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /回収した/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: '始末を記録する' }))
    const text = await screen.findByText('この紙は別の職員（試験 二郎）が先に始末を記録しました（10:40）。')
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(document.activeElement?.contains(text)).toBe(true))
  })

  it.each([
    ['correction-in-progress', { author: 'd-2' }, { correctionInProgress: { author: other, startedAt: '2026-12-15T01:00:00Z' } }, '医師（試験 二郎）が処方を訂正中です。訂正を確定するか破棄してから記録してください。'],
    ['version-not-latest', { latestVersionNumber: 3 }, { versionNumber: 3 }, '処方が訂正されました（第3版）。新しい内容を確かめてください。'],
    ['prescription-cancelled', {}, { state: 'cancelled', blockers: [{ code: 'prescription-cancelled', lineNo: null }] }, 'この処方は取消されています。出さないの記録は要りません。'],
    ['not-outside-dispensing', {}, { blockers: [{ code: 'not-outside-dispensing', lineNo: null }] }, 'この処方は院内処方に訂正されています。出さないの記録は要りません。'],
    ['slip-waiver-not-applicable', {}, {}, 'この版の処方箋はもう印刷されています。紙を患者に渡さないときは、紙の行の［始末を記録する］で記録してください。'],
  ])('出さないの記録：%s なら、窓を閉じ「記録していません。」で始まる文を先頭に出し、フォーカスを移す', async (type, extra, after, text) => {
    let sent = false
    const pending = { versionNumber: 2, newVersionPending: true, slips: [slip({ status: 'outdated', isCurrentVersion: false })], settlementRequired: true }
    show(
      {
        slips: () => json(body([rx({ ...pending, ...(sent ? { ...after } : {}) })])),
        post: () => {
          sent = true
          return problem(409, type, extra)
        },
      },
      { canWaive: true, myName: '試験 一郎' },
    )
    fireEvent.click(await screen.findByRole('button', { name: 'この版の処方箋を出さないと記録する' }))
    const dialog = await screen.findByRole('dialog', { name: 'この版の処方箋を出さないと記録する' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /薬局の問い合わせで変更に同意し/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: '出さないと記録する' }))
    const shown = await screen.findByText(`記録していません。${text}`)
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(document.activeElement?.contains(shown)).toBe(true))
  })
})

describe('REQ-511 #996 紙と一覧に出す値', () => {
  it.each([
    ['recorded', '記録あり'],
    ['not-recorded', '記録がありません'],
  ])('この患者の処方箋：サーバーの符号 %s を「%s」と出す（8.4）', async (handover, text) => {
    const lastSlip = { issueNumber: 1, slipLabel: '3F9A21C0-1', issuedAt: '2026-12-15T01:20:00Z', slipDate: '2026-12-15', status: 'current', handover }
    const prescriptions = [{ prescriptionId: 'rx-1', versionNumber: 1, state: 'current', dispensing: 'outside', slipCount: 1, lastSlip, settlementRequired: false, newVersionPending: false }]
    const encounters = [{ encounterId: 'e-1', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', departmentName: '内科', attendingPhysician: doctor, prescriptions }]
    vi.stubGlobal('fetch', vi.fn(async () => json({ patientId: 'p-1', encounters, truncated: false })))
    render(<PatientSlipsScreen patient={patient} accessReason={null} askReason={() => Promise.resolve(null)} today="2026-12-15" onOpen={() => undefined} />)
    expect((await screen.findAllByText(text)).length).toBeGreaterThan(0)
    expect(document.body.textContent).not.toContain('不明')
  })

  it('紙の患者番号は、サーバーの写し（桁をそろえない番号）を、ほかの画面と同じ7桁で並べる（17.7、HZ-562）', () => {
    const content = { ...preview, patient: { ...preview.patient, patientNumber: '397' } } as unknown as Parameters<typeof SlipPaper>[0]['content']
    const { container } = render(<SlipPaper content={content} slipLabel="3F9A21C0-1" />)
    expect(container.textContent).toContain('患者番号 0000397')
  })

  it('受付の時刻と診療科の間を詰めない', async () => {
    show()
    await screen.findByRole('button', { name: '内容を確かめて印刷する' })
    expect(document.body.textContent).toContain('受付　内科　担当 試験 一郎')
  })
})

describe('REQ-511 #996 HZ-007：画面を離れた後に届いた発行の応答（17.3 の2）', () => {
  it.each([
    ['201', () => json({ prescriptionId: 'rx-1', patientId: 'p-1', encounterId: 'e-1', slipId: 'slip-1', issueNumber: 1, slipDate: '2026-12-15', usePeriodElapsed: false, insuranceOutOfPeriod: false, document: { schema: 1, formEdition: '2026-06-01', slipLabel: '3F9A21C0-1', issueNumber: 1, ...preview } }, 201), 'issued'],
    ['503', () => problem(503, 'commit-outcome-unknown'), 'unknown'],
  ])('%s が届いても紙の中身を置かず、印刷の画面を開かず、枠に知らせる', async (_, answer, expected) => {
    let release: (r: Response) => void = () => undefined
    const { late, view, posts } = show({ post: () => new Promise<Response>((resolve) => (release = resolve)) })
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて印刷する' }))
    const dialog = await screen.findByRole('dialog', { name: '処方箋を印刷する' })
    await within(dialog).findByText(/令和8年12月15日/)
    fireEvent.click(within(dialog).getByRole('button', { name: '印刷する' }))
    await waitFor(() => expect(posts).toHaveLength(1))
    view.unmount()
    await act(async () => release(answer()))
    await waitFor(() => expect(late).toHaveBeenCalledWith(expected))
    expect(document.getElementById('slip-print')?.textContent).toBe('')
    expect(window.print).not.toHaveBeenCalled()
  })
})

describe('REQ-511 #996 17.6・17.13：開いた後に今日の受付が取消された・日付が変わった（403 access-reason-required。HZ-561）', () => {
  const lastSlip = { issueNumber: 1, slipLabel: '3F9A21C0-1', issuedAt: '2026-12-15T01:20:00Z', slipDate: '2026-12-15', status: 'current', handover: 'recorded' }
  const encounters = [
    {
      encounterId: 'e-1', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', departmentName: '内科', attendingPhysician: doctor,
      prescriptions: [{ prescriptionId: 'rx-1', versionNumber: 1, state: 'current', dispensing: 'outside', slipCount: 1, lastSlip, settlementRequired: false, newVersionPending: false }],
    },
  ]
  /** 理由を付けない読みを 403 で断る API。呼ばれた URL を返す。 */
  function reasonServer() {
    const urls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = new URL(String(input), 'http://localhost')
        urls.push(url.pathname + url.search)
        return url.searchParams.has('accessReason') ? json({ patientId: 'p-1', encounters, truncated: false }) : problem(403, 'access-reason-required')
      }),
    )
    return urls
  }

  it('この患者の処方箋：理由の窓を出し、選んだ理由で1回だけ読み直して行を出す。枠が理由を持ち替えても、もう一度は読まない', async () => {
    const urls = reasonServer()
    const ask = vi.fn(() => Promise.resolve('result_followup' as const))
    const screenOf = (accessReason: 'result_followup' | null) => <PatientSlipsScreen patient={patient} accessReason={accessReason} askReason={ask} today="2026-12-16" onOpen={() => undefined} />
    const { rerender } = render(screenOf(null))
    expect((await screen.findAllByText(/3F9A21C0-1/)).length).toBeGreaterThan(0)
    expect(ask).toHaveBeenCalledTimes(1)
    expect(document.body.textContent).not.toContain('この画面を使う権限がありません')
    rerender(screenOf('result_followup'))
    await act(async () => undefined)
    expect(urls).toEqual(['/api/patients/p-1/prescription-slips', '/api/patients/p-1/prescription-slips?accessReason=result_followup'])
    // 続く読み直しも、選んだ理由のまま（二度聞かない）
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(urls).toHaveLength(3))
    expect(urls[2]).toContain('accessReason=result_followup')
    expect(ask).toHaveBeenCalledTimes(1)
  })

  it('この患者の処方箋：理由を選ばずに閉じたら、行を出さず、権限がないとは言わず、［読み直す］でもう一度選べる', async () => {
    reasonServer()
    const ask = vi.fn(() => Promise.resolve(null))
    render(<PatientSlipsScreen patient={patient} accessReason={null} askReason={ask} today="2026-12-16" onOpen={() => undefined} />)
    expect(await screen.findByText('この患者を開く理由を選んでいないため、処方箋を出していません。［読み直す］を押すと、理由を選べます。')).toBeTruthy()
    expect(document.body.textContent).not.toContain('3F9A21C0-1')
    expect(document.body.textContent).not.toContain('権限がありません')
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(ask).toHaveBeenCalledTimes(2))
  })
})

describe('REQ-511 #996 紙を渡してよいかの知らせを落とさない', () => {
  it('HZ-560：交付が訂正中で断られ、読み直しにも失敗して紙の行が消えても、「渡さずに医師に確かめて」を出してフォーカスを移す', async () => {
    let sent = false
    show({
      slips: () => (sent ? new Response('', { status: 500 }) : json(body([rx({ slipStatus: 'printed', slips: [slip()] })]))),
      post: () => {
        sent = true
        return problem(409, 'correction-in-progress', { author: 'd-2' })
      },
    })
    fireEvent.click(await screen.findByRole('button', { name: '渡したと記録する' }))
    const text = await screen.findByText(/記録していません。.*処方を訂正中です。この紙を渡さずに医師に確かめてください。/)
    expect(screen.queryByRole('button', { name: '渡したと記録する' })).toBeNull()
    await waitFor(() => expect(document.activeElement?.contains(text)).toBe(true))
  })

  it.each([
    [true, 1],
    [false, 0],
  ])('HZ-564：刷った後に紙の保険が直された印が %s なら、見比べるよう知らせる文は %d 件', async (insuranceChangedSincePrint, count) => {
    show({ slips: () => json(body([rx({ slipStatus: 'printed', slips: [slip({ insuranceChangedSincePrint })] })])) })
    await screen.findByRole('button', { name: '渡したと記録する' })
    expect(screen.queryAllByText('第1回の紙を刷った後に、紙の保険が直されたか取り消されています。紙の保険を、今の保険と見比べてください。')).toHaveLength(count)
  })
})

describe('REQ-332 HZ-599 処方箋を印刷した後の窓に、渡していない文書の件数の1行を出す（documents.md 20.6 の2）', () => {
  const issued = () => json({ prescriptionId: 'rx-1', patientId: 'p-1', encounterId: 'e-1', slipId: 'slip-1', issueNumber: 1, slipDate: '2026-12-15', usePeriodElapsed: false, insuranceOutOfPeriod: false, document: { schema: 1, formEdition: '2026-06-01', slipLabel: '3F9A21C0-1', issueNumber: 1, ...preview } }, 201)
  /** 印刷の後の窓を出す。 */
  const afterPrint = async (counts: CountsBoard, onOpen = vi.fn()) => {
    show({ post: issued }, { documents: { counts, onOpen } })
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて印刷する' }))
    const dialog = await screen.findByRole('dialog', { name: '処方箋を印刷する' })
    await within(dialog).findByText(/令和8年12月15日/)
    fireEvent.click(within(dialog).getByRole('button', { name: '印刷する' }))
    await waitFor(() => expect(window.print).toHaveBeenCalledTimes(1))
    fireEvent(window, new Event('afterprint'))
    return { done: await screen.findByRole('dialog', { name: '処方箋を印刷しました' }), onOpen }
  }
  it('渡していない文書があれば、件数と［文書を開く］を出す', async () => {
    const counts = new CountsBoard('p-1', null, false)
    counts.settle(counts.begin(), { counts: { undelivered: 2, undeliveredPreviousEncounters: 1, inProgress: 0, needsAttention: undefined, draftsByEncounter: [], review: null } })
    const { done, onOpen } = await afterPrint(counts)
    expect(done.textContent).toContain('この患者に、渡していない文書が2件あります（うち前の受付 1件）。')
    fireEvent.click(within(done).getByRole('button', { name: '文書を開く' }))
    expect(onOpen).toHaveBeenCalledTimes(1)
  })
  it('件数を読めなければ「ありません」と書かず、［読み直す］を出す', async () => {
    const counts = new CountsBoard('p-1', null, false)
    counts.settle(counts.begin(), 'failed')
    const { done } = await afterPrint(counts)
    expect(done.textContent).toContain('渡す文書：読み込めませんでした。ないとは限りません。')
    expect(done.textContent).not.toContain('ありません（')
    expect(within(done).getByRole('button', { name: '読み直す' })).toBeTruthy()
  })
})
