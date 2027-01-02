// #1169 同じ検体かもしれない別の結果の取消の印と文のうち、受入テスト（specimenDoubt・lf1List・patientSide・specimenDoubtNotice の各 acceptance）が通らない道。架空の患者・架空の検査だけを使う。
// - FS-14：指示を取り下げる窓の注意（false・true・null）
// - 確認し直す窓の対応の表の印（画面の設計の4節）
// - FS-11：患者ごとの指示の並び（7.2）の応答に項目がない
// - ［読み直す］が、記録の後の読み直しに追い越された
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { LabReportDetail } from '../labResults/api'
import { ConfirmDialog } from '../labResults/LabReport'
import type { PatientDetail } from '../patients/api'
import type { FollowUpSummary } from './api'
import { LabFollowUpDetail } from './LabFollowUpDetail'
import { LabFollowUpsScreen } from './LabFollowUpsScreen'
import { WithdrawDialog } from './WithdrawDialog'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const patient = { patientId: 'p-1', patientNumber: '0000215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1961-07-02', sex: 'male', age: 65, hasSameKana: false } as unknown as PatientDetail
const nurse: Session = { userId: 'dev-nurse', displayName: '架空 看子', roles: ['nurse'], permissions: ['patient.basic.read', 'record_history.read', 'lab_result.respond'], idleTimeoutSeconds: 600, environment: null }
const target = { followUpId: 'f-1', name: '電話で連絡', memo: '架空のメモ', state: 'pending', instructedBy: { staffId: 'd-1', displayName: '架空 一郎' }, instructedAt: '2026-12-16T06:05:00Z', collectedOn: '2026-12-14' }
const WAITING = '検体の確かめ待ち（医師）'
const UNDONE = '同じ検体かもしれない結果の取消あり'
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

describe('FS-14・HZ-572 指示を取り下げる窓：取り下げは、結果を患者から外す操作でも、判断を待つための操作でもない', () => {
  const STAYS = '取り下げても、この結果はこの患者の結果のまま残ります。この患者のものでなければ、取り下げではなく、検査結果の画面の［結び付けを確かめる］から取り消してください。'
  const WHEN = '取り下げるのは、連絡の試みも止めたいときか、別の医師が指示し直すときです。この患者のものと分かったら、あらためて対応を指示してください。'
  const WAIT = '判断を待つだけなら、取り下げは要りません（対応済みにはできないままです）。'
  it.each([
    ['医師がまだ確かめていない', { confirmedByPhysician: false }, [STAYS, WHEN, WAIT]],
    ['医師が確かめた', { confirmedByPhysician: true }, [STAYS, WHEN]],
    ['疑いなし', null, []],
  ] as const)('%s', (_name, specimenDoubt, expected) => {
    render(<WithdrawDialog patient={patient} target={{ ...target, specimenDoubt }} onClose={() => undefined} />)
    const region = screen.getByRole('region', { name: '取り下げる内容' })
    const text = region.textContent
    expect([STAYS, WHEN, WAIT].filter((t) => text.includes(t))).toEqual(expected)
    if (specimenDoubt === null) expect(within(region).queryByRole('status')).toBeNull()
    // 理由を書く前に読ませる：区画の先頭（指示のメモより前）
    else expect(within(region).getByRole('status').compareDocumentPosition(screen.getByText(/架空のメモ/)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })
})

describe('HZ-572・HZ-573 確認し直す窓の「この報告への対応」の表の印', () => {
  const report = {
    patientId: 'p-1', reportId: 'r-1', accessionNo: 'K-1', collectedOn: '2026-12-14', reportedOn: '2026-12-15', sourceId: 'src-1', sourceName: '架空検査センター', reviewState: 'pending-corrected', corrected: true, blockedCorrections: [], orderedTests: ['HbA1c'],
    items: [{ resultId: 'res-1', versionNumber: 2, itemCode: 'HBA1C', itemName: 'HbA1c', valueText: '7.40', valueNumeric: 7.4, unit: '%', referenceLow: '4.6', referenceHigh: '6.2', referenceText: null, referenceComparison: 'above', labFlag: 'H', correctionState: 'none' }],
    liveLink: { linkNo: 1, method: 'auto', differingFields: [], reason: null, linkedBy: null, linkedAt: null, reviewer: null, reviews: [] },
  } as unknown as LabReportDetail
  it('状態の列に、その指示の印だけが出る（ほかの指示の印を出さない。疑いのない指示には出さない）', () => {
    const of = (memo: string, specimenDoubt: FollowUpSummary['specimenDoubt']) => ({ ...target, followUpId: memo, memo, handling: 'contact', toldPatient: false, linkUnlinked: false, specimenDoubt }) as unknown as FollowUpSummary
    const items = [of('架空の甲', { confirmedByPhysician: false }), of('架空の乙', { confirmedByPhysician: true }), of('架空の丙', null)]
    render(<ConfirmDialog patient={patient} detail={report} followUp={{ items, visit: null, staffName: '架空 一郎', onFinish: () => undefined }} onCancel={() => undefined} onDone={() => undefined} />)
    const marks = (memo: string) => {
      const row = screen.getByText(new RegExp(memo)).closest('tr')!.textContent
      return [WAITING, UNDONE].filter((m) => row.includes(m))
    }
    expect([marks('架空の甲'), marks('架空の乙'), marks('架空の丙')]).toEqual([[WAITING], [UNDONE], []])
  })
})

describe('FS-11・HZ-572 患者ごとの指示の並び（7.2）の応答', () => {
  it.each([
    ['項目がない', undefined],
    ['形が違う', { confirmedByPhysician: 'いいえ' }],
  ])('specimenDoubt の%sときは「読み込めませんでした」にし、どの指示も出さず、詳細も読まない', async (_name, specimenDoubt) => {
    const urls: string[] = []
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      urls.push(String(input))
      return json({ patientId: 'p-1', openCount: 1, reports: [{ reportId: 'r-1', followUps: [{ ...target, linkUnlinked: null, specimenDoubt }] }] })
    }))
    render(<LabFollowUpsScreen patient={patient} session={nurse} />)
    expect((await screen.findByRole('alert')).textContent).toContain('結果への対応を読み込めませんでした。')
    expect(screen.queryByText(/電話で連絡/)).toBeNull()
    expect(urls).toEqual(['/api/patients/p-1/lab-followups'])
  })
})

describe('UI-7-6・HZ-572 ［読み直す］が、記録の後の読み直しに追い越された', () => {
  it('追い越されただけの読みを失敗と言わず、後の読みの内容（注意が残る）を出す', async () => {
    const detail = {
      ...target, patientId: 'p-1', code: 'phone', assigneeRole: 'nurse', itemNames: 'HbA1c', attemptCount: 0, completion: null, withdrawal: null, linkUnlinked: null, correctionMark: null, specimenDoubt: { confirmedByPhysician: false },
      toldPatient: false, toldAt: null, toldMethod: null, reportReviewState: 'reviewed', contactedPatient: null, unlinkAcked: null, correctionValuesWithheld: false, actions: [],
      blockedCorrection: { rejectionId: 'x-1', rejectedAt: '2026-12-16T08:30:00Z', reason: 'link-would-change', identitySuspect: false, acknowledged: false, acks: [] },
    }
    const reads: ((r: Response) => void)[] = []
    let hold = false
    vi.stubGlobal('fetch', vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === 'POST') return json({ followUpId: 'f-1' }, 201)
      return hold ? new Promise<Response>((resolve) => reads.push(resolve)) : json(detail)
    }))
    render(<LabFollowUpDetail patient={patient} session={nurse} followUpId="f-1" />)
    const reread = await screen.findByRole('button', { name: '読み直す' })
    hold = true
    fireEvent.click(reread)
    await waitFor(() => expect(reads).toHaveLength(1))
    expect(screen.getByText(/読み込んでいます…/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '見たと記録する' }))
    await waitFor(() => expect(reads).toHaveLength(2))
    // 先の読みは「通信が切れた」に当たる答えで終わる。後の読みが当たるので、失敗と出さない
    await act(async () => reads[0]!(json({}, 500)))
    expect(screen.queryByText(/最新の内容を読み込めませんでした/)).toBeNull()
    await act(async () => reads[1]!(json({ ...detail, blockedCorrection: { ...detail.blockedCorrection, acknowledged: true } })))
    await waitFor(() => expect(screen.queryByRole('button', { name: '見たと記録する' })).toBeNull())
    expect(screen.queryByText(/最新の内容を読み込めませんでした/)).toBeNull()
    expect(screen.queryByText(/読み込んでいます…/)).toBeNull()
    expect(screen.getByText(/この結果がこの患者のものかを、医師がまだ確かめていません。/)).toBeTruthy()
    expect(document.activeElement).not.toBe(document.body)
  })
})
