// #534 の LP（未確認の結果の一覧）・左の列の件数・LR（検査結果の画面）の入口を、枠（Workspace）を通して偽の API で確かめる（lab-results-review.md 13.2・13.7・13.8 の LS-4）。
// 実装者が書いた試験。架空の患者・架空の検査だけを使う。P1 と P1′ は同じ読み（カナ）で生年月日の違う別の患者（HZ-010）で、HbA1c は P1 が 7.40 %、P1′ が 8.30 %。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const base = { nameKana: 'シケン　ハルコ', sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
const p1 = { ...base, patientId: 'p-1', patientNumber: '101', name: '試験　春子', birthDate: '1958-03-14', age: 68, hba1c: '7.40' }
const p2 = { ...base, patientId: 'p-2', patientNumber: '102', name: '試験　春子', birthDate: '1961-07-02', age: 65, hba1c: '8.30' }
const patients = { 'p-1': p1, 'p-2': p2 } as const

function detail(p: typeof p1) {
  return {
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    sex: p.sex,
    age: p.age,
    hasSameKana: true,
    hasActiveIdentityLink: false,
    demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
    postalCode: null,
    address: null,
    phone: null,
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: doctor,
    identityLinks: [],
    pendingCorrectionReview: false,
    versions: [],
    identityLinkHistory: [],
  }
}

const pendingRow = (p: typeof p1) => ({
  patientId: p.patientId,
  patientNumber: p.patientNumber,
  name: p.name,
  nameKana: p.nameKana,
  birthDate: p.birthDate,
  age: p.age,
  sex: p.sex,
  hasSameKana: true,
  hasActiveIdentityLink: false,
  reportId: `r-${p.patientId}`,
  linkNo: 1,
  itemNames: 'HbA1c',
  collectedOn: '2026-12-10',
  reportedOn: '2026-12-11',
  sourceName: '架空検査センター',
  hasOutOfReference: true,
  hasUrgentFlag: false,
  reviewState: 'pending',
  correctionState: 'none',
  blockedCorrection: null,
  pendingSince: '2026-12-11T00:30:00+00:00',
  pendingDays: 1,
  overdue: false,
  reviewer: doctor,
  reviewedByMe: false,
})

const item = (p: typeof p1) => ({
  resultId: `res-${p.patientId}`,
  versionNumber: 1,
  itemCode: 'HBA1C',
  itemName: 'HbA1c',
  valueText: p.hba1c,
  valueNumeric: Number(p.hba1c),
  unit: '%',
  referenceLow: '4.6',
  referenceHigh: '6.2',
  referenceText: null,
  referenceComparison: 'above',
  labFlag: 'H',
  correctionState: 'none',
})

const source = { sourceId: 'src-a', code: 'LABA', name: '架空検査センター' }

/** 患者の結果の表（7.1）：報告は2つ（指定の報告と、採取日のいちばん新しい別の報告）。開く報告が「いちばん新しい」で選ばれないようにする。 */
function table(p: typeof p1) {
  const reports = [
    { reportId: `r-${p.patientId}`, collectedOn: '2026-12-10' },
    { reportId: `r-${p.patientId}-newer`, collectedOn: '2026-12-15' },
  ]
  return {
    patientId: p.patientId,
    pendingCount: 1,
    series: [{ sourceId: 'src-a', itemCode: 'HBA1C', itemName: 'HbA1c', unit: '%', otherUnitSeries: [], points: reports.map((r) => ({ ...item(p), resultId: `res-${r.reportId}`, reportId: r.reportId, collectedOn: r.collectedOn, blockedCorrection: null })) }],
    reports: reports.map((r) => ({ ...r, reportedOn: r.collectedOn, source, link: { linkNo: 1 }, reviewState: r.reportId.endsWith('newer') ? 'reviewed' : 'pending', correctionState: 'none', blockedCorrection: null, hasUrgentFlag: false, hasOutOfReference: true })),
  }
}

function reportDetail(p: typeof p1, reportId: string) {
  return {
    patientId: p.patientId,
    reportId,
    accessionNo: `K-${reportId}`,
    collectedOn: reportId.endsWith('newer') ? '2026-12-15' : '2026-12-10',
    reportedOn: '2026-12-11',
    source,
    reviewState: 'pending',
    correctionState: 'none',
    blockedCorrections: [],
    orderedTests: ['HbA1c'],
    items: [{ ...item(p), resultId: `res-${reportId}` }],
    links: [{ linkNo: 1, patientId: p.patientId, method: 'auto', differingFields: [], reviewer: doctor, reviews: [] }],
  }
}

/** 対応の指示（7.1・7.2・7.4）。患者ごとに1つ：電話で連絡、開いている。 */
const followUp = (p: typeof p1) => ({
  patientId: p.patientId, followUpId: `f-${p.patientId}`, reportId: `r-${p.patientId}`, linkNo: 1, reviewId: `rv-${p.patientId}`, kindId: 'k-phone', code: 'phone', name: '電話で連絡', handling: 'contact', assigneeRole: 'nurse',
  memo: `${p.patientId} への架空のメモ`, instructedBy: doctor, instructedAt: '2026-12-16T06:05:00Z', collectedOn: '2026-12-10', sourceName: '架空検査センター', itemNames: 'HbA1c', state: 'pending', attemptCount: 0, lastAttempt: null,
  completion: null, withdrawal: null, linkUnlinked: null, correctionMark: null, blockedCorrection: null, specimenDoubt: null, reportReviewState: 'reviewed', contactedPatient: null, unlinkAcked: null, hasCorrectionMark: false, hasBlockedCorrection: false,
  toldPatient: false, toldAt: null, toldMethod: null, actions: [], correctionValuesWithheld: false, correctionValues: null,
})

const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

/**
 * reasonRequired：医療機関が開く理由を求める設定で、予約・受付のない患者を読む場合。患者の読み（3.x）・7.1・7.2 は、
 * accessReason がないと 403 access-reason-required を返す（サーバーの PatientAccessAudit と同じ）。
 */
/**
 * responds：医師が結果への対応を使う場合。報告はどれも確認済み。P1′ の報告への指示は 409（同じ種類の指示が、欄を読んだ後に出ていた）。holdFollowUps があれば、
 * P1′ の指示の並びの応答を、それが終わるまで止める。
 */
/** wrongPatient：患者の基本情報の読みに、頼んだ患者でなく P1 の中身を返す（FS-1 の確かめ）。 */
function fakeServer(opts: { countFails?: boolean; reasonRequired?: boolean; wrongPatient?: boolean; responds?: { holdFollowUps?: Promise<void> } } = {}) {
  const urls: string[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const full = String(input)
      const method = init?.method ?? 'GET'
      urls.push(`${method} ${full}`)
      const [url = '', queryText = ''] = full.split('?')
      const params = new URLSearchParams(queryText)
      const readsPatient = /^\/api\/patients\/p-[12](\/lab-results)?$/.test(url) || url.startsWith('/api/lab-reports/')
      if (opts.reasonRequired === true && method === 'GET' && readsPatient && !params.has('accessReason')) return problem(403, 'access-reason-required')
      if (full === '/api/lab-reviews/pending/count')
        return opts.countFails === true ? json({ status: 500 }, 500) : json({ mine: 2, all: 3, reviewerInactive: 1, unlinkNotices: 1, blockedCorrectionNotices: 0 })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url.startsWith('/api/lab-reviews/pending'))
        return json({ totalCount: 2, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', unlinkNotices: [], blockedCorrectionNotices: [], items: [pendingRow(p1), pendingRow(p2)] })
      if (opts.responds !== undefined) {
        if (url === '/api/lab-followup-kinds') return json({ items: [{ kindId: 'k-phone', code: 'phone', name: '電話で連絡', handling: 'contact', assigneeRole: 'nurse' }] })
        if (url === '/api/lab-reports/r-p-2/follow-ups' && method === 'POST') return problem(409, 'lab-followup-already-open')
        const own = /^\/api\/patients\/(p-[12])\/lab-followups(\/f-p-[12])?$/.exec(url)
        if (own !== null) {
          const f = followUp(patients[own[1] as 'p-1' | 'p-2'])
          if (own[2] !== undefined) return json(f)
          if (own[1] === 'p-2') await opts.responds.holdFollowUps
          return json({ patientId: f.patientId, openCount: 1, openExplainAtVisitCount: 0, reports: [{ reportId: f.reportId, collectedOn: f.collectedOn, sourceName: f.sourceName, itemNames: f.itemNames, followUps: [f] }] })
        }
      }
      const lab = /^\/api\/patients\/(p-[12])\/lab-results$/.exec(url)
      if (lab) {
        const t = table(patients[lab[1] as 'p-1' | 'p-2'])
        return json(opts.responds === undefined ? t : { ...t, pendingCount: 0, reports: t.reports.map((r) => ({ ...r, reviewState: 'reviewed', followUps: [] })) })
      }
      const rep = /^\/api\/lab-reports\/(r-(p-[12])[^/]*)$/.exec(url)
      if (rep) {
        const d = reportDetail(patients[rep[2] as 'p-1' | 'p-2'], rep[1]!)
        const reviews = [{ reviewId: 'rv-1', reviewedBy: doctor, reviewedAt: '2026-12-16T06:00:00Z', byMe: true, items: [] }]
        return json(opts.responds === undefined ? d : { ...d, reviewState: 'reviewed', links: [{ ...d.links[0], linkedBy: null, linkedAt: '2026-12-11T00:00:00Z', reason: null, unlink: null, reviews }] })
      }
      const pat = /^\/api\/patients\/(p-[12])$/.exec(url)
      if (pat && method === 'GET') return json(detail(opts.wrongPatient === true ? p1 : patients[pat[1] as 'p-1' | 'p-2']))
      return new Response('', { status: 404 })
    }),
  )
  return urls
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'record.history.read.view', 'lab_result.confirm', 'lab_result.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}

const nurse: Session = { ...physician, userId: 'dev-nurse', roles: ['nurse'], permissions: ['patient.basic.read', 'record.history.read.view'] }

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })

function show(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-604-1 左の列の未確認の結果と LP からの入口（13.7・13.8 の LS-4）', () => {
  it('医師の左の列に件数を出し、LP の P1′ の行から開くと、P1′ を開いて LR がその報告（P1′ の値）を開く', async () => {
    const urls = fakeServer()
    show(physician)
    // 左の列の件数（7.4）：自分・全部（使っていない医師）・知らせ
    expect(await within(nav()).findByRole('button', { name: '未確認の結果（2件）' })).toBeTruthy()
    expect(within(nav()).getByRole('button', { name: '全部の未確認（3件。うち使っていない医師 1件）' })).toBeTruthy()
    expect(within(nav()).getByRole('button', { name: '知らせ（1件）' })).toBeTruthy()

    fireEvent.click(within(nav()).getByRole('button', { name: '未確認の結果（2件）' }))
    const row = await screen.findByRole('row', { name: /患者ID 0000102/ })
    fireEvent.click(row)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '結果を開く' }))

    // 帯2が P1′ になり、LR の見出しも P1′
    expect(await screen.findByRole('heading', { name: /検査結果　対象：患者ID 0000102/ })).toBeTruthy()
    // 開いた報告は行の報告（いちばん新しい報告ではない）で、値は P1′ のもの
    expect(await screen.findByRole('article', { name: '検査結果 採取 2026/12/10' })).toBeTruthy()
    expect(screen.getByRole('article', { name: '検査結果 採取 2026/12/10' }).textContent).toContain('8.30 %')
    expect(document.body.textContent).not.toContain('7.40')
    // 7.1・7.2 は開いた患者（P1′）とその報告で読む（行の報告 ID だけで報告を出さない）
    expect(urls).toContain('GET /api/patients/p-2/lab-results')
    expect(urls).toContain('GET /api/lab-reports/r-p-2')
    expect(urls.some((u) => u.startsWith('GET /api/patients/p-1/lab-results'))).toBe(false)
    // 左の列の「開いている患者」の組に［検査結果］が出て、選ばれている
    expect(within(nav()).getByRole('button', { name: '検査結果' }).getAttribute('aria-current')).toBe('page')
  })

  it('開く理由を求める設定：LP の行から理由を選んで開くと、LR は 7.1・7.2 にその理由を付けて読み、値を出す（理由なしの読みで 403 にしない）', async () => {
    const urls = fakeServer({ reasonRequired: true })
    show(physician)
    fireEvent.click(await within(nav()).findByRole('button', { name: '未確認の結果（2件）' }))
    fireEvent.click(await screen.findByRole('row', { name: /患者ID 0000102/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '結果を開く' }))

    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))

    expect(await screen.findByRole('heading', { name: /検査結果　対象：患者ID 0000102/ })).toBeTruthy()
    expect(await screen.findByRole('article', { name: '検査結果 採取 2026/12/10' })).toBeTruthy()
    expect(screen.getByRole('article', { name: '検査結果 採取 2026/12/10' }).textContent).toContain('8.30 %')
    // 7.1・7.2 は、患者を開いたときに選んだ理由を付けて読む
    expect(urls).toContain('GET /api/patients/p-2/lab-results?accessReason=other')
    expect(urls).toContain('GET /api/lab-reports/r-p-2?accessReason=other')
    // 理由なしの 7.1・7.2 は送っていない（送れば 403 で権限なしの扱いになる）
    expect(urls.some((u) => u === 'GET /api/patients/p-2/lab-results' || u === 'GET /api/lab-reports/r-p-2')).toBe(false)
    expect(screen.queryByText(/権限がありません/)).toBeNull()
  })

  it('HZ-570・FS-1（#1026）：患者の基本情報の応答が、頼んだ患者（P1′）でなく P1 のものなら、P1 を開いたことにせず、開けなかったと知らせる', async () => {
    const urls = fakeServer({ wrongPatient: true })
    show(physician)
    fireEvent.click(await within(nav()).findByRole('button', { name: '未確認の結果（2件）' }))
    fireEvent.click(await screen.findByRole('row', { name: /患者ID 0000102/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '結果を開く' }))
    expect(await screen.findByText(/患者の基本情報を正しく読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByRole('heading', { name: /対象：患者ID/ })).toBeNull()
    expect(within(nav()).queryByRole('button', { name: '検査結果' })).toBeNull()
    expect(urls.some((u) => u.includes('/lab-results') || u.includes('/api/lab-reports/'))).toBe(false)
  })

  it('UI-6-10：件数を読めないときは「未確認の結果（件数を読み込めません）」', async () => {
    fakeServer({ countFails: true })
    show(physician)
    expect(await within(nav()).findByRole('button', { name: '未確認の結果（件数を読み込めません）' })).toBeTruthy()
  })

  it('7節：未確認の結果を確認できない職種（看護師）の左の列には LP を出さない', async () => {
    fakeServer()
    show(nurse)
    await within(nav()).findByRole('button', { name: /患者を探す/ })
    expect(within(nav()).queryByRole('button', { name: /未確認の結果/ })).toBeNull()
  })
})

describe('HZ-577・HZ-570 ［その指示を開く］（同じ種類の指示がすでにある 409 の後。PR #1090 のセキュリティ R1）', () => {
  const responder: Session = { ...physician, permissions: [...physician.permissions, 'lab_result.respond', 'lab_result.respond.view'] }
  const openResults = async (number: string) => {
    fireEvent.click(await within(nav()).findByRole('button', { name: '未確認の結果（2件）' }))
    fireEvent.click(await screen.findByRole('row', { name: new RegExp(`患者ID ${number}`) }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '結果を開く' }))
    await screen.findByRole('heading', { name: new RegExp(`検査結果　対象：患者ID ${number}`) })
  }
  /** P1′ の報告で［対応を指示する］→ 409 → ［その指示を開く］を押す。 */
  const pressExisting = async () => {
    await openResults('0000102')
    fireEvent.click(await screen.findByRole('button', { name: '対応を指示する' }))
    const dialog = await screen.findByRole('dialog', { name: '対応を指示する' })
    await within(dialog).findByRole('option', { name: '電話で連絡' })
    fireEvent.change(within(dialog).getByRole('combobox', { name: /対応の種類/ }), { target: { value: 'k-phone' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '指示する' }))
    fireEvent.click(await within(dialog).findByRole('button', { name: 'その指示を開く' }))
  }

  it('その患者の、その指示の詳細を開く', async () => {
    fakeServer({ responds: {} })
    show(responder)
    await pressExisting()
    expect(await screen.findByRole('heading', { name: /^結果への対応\s*対象：患者ID 0000102/ })).toBeTruthy()
    expect(await screen.findByText('p-2 への架空のメモ')).toBeTruthy()
  })

  it('指示の並びの応答を待つ間に別の患者を開いて連絡の試みを書き始めたら、後から届いた応答で画面を切り替えず、書きかけを消さない', async () => {
    let release: () => void = () => undefined
    const urls = fakeServer({ responds: { holdFollowUps: new Promise<void>((r) => (release = r)) } })
    show(responder)
    await pressExisting()
    await waitFor(() => expect(urls).toContain('GET /api/patients/p-2/lab-followups'))
    await openResults('0000101')
    fireEvent.click(within(nav()).getByRole('button', { name: '結果への対応' }))
    const memo = (await screen.findByLabelText('メモ')) as HTMLTextAreaElement
    fireEvent.change(memo, { target: { value: '夕方にかけ直す' } })
    await act(async () => {
      release()
      await new Promise((r) => setTimeout(r, 50))
    })
    expect(screen.getByRole('heading', { name: /^結果への対応\s*対象：患者ID 0000101/ })).toBeTruthy()
    expect((screen.getByLabelText('メモ') as HTMLTextAreaElement).value).toBe('夕方にかけ直す')
  })
})
