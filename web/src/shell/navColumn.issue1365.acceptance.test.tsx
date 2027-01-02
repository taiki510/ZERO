// #1365（左の行き先の列を、「業務」と「開いている患者」の2つの区画に分けて別々に送る。リスクA：患者の組の見出し（氏名・患者ID）の置き方を変える）の受入テスト。
// 【実装前の受入テスト】テスト担当が実装より先に、実装者とは独立に書いた。実装がないので、今は失敗する。
//
// 根拠：docs/specs/experience-design.md 3.3.1 の「業務の項目の順」「区画の決まり」の3・5・6 と、確かめの表の
//       「出る項目と順が、職種ごとに決めたとおり（抜けも、権限のない余分な項目もない）」の行。#1365 のコメント（PR #1393 のセキュリティ R1）。
// 確かめないこと：見えるか・送る位置（jsdom は配置を計算しない。web/e2e/nav-columns.e2e.ts）、受付の画面（予診・診察など）の項目（同じ通し試験）、
//       職員が送った位置を戻さないこと（設計の表で実装者の担当）。管理者の［職員の管理］［申請］［管理者権限の一覧］は #84 の実装G1、
//       ［安全設定の確かめ］は実装G3 で画面ができたので足した（見本 nl-roles.html の並びのとおり。staff-administration.md 20.2）。
//       ［記録の下書き］［全職員の記録の下書き］は #1599 で足した（unfinalized-records.md 12.2）。
//
// 権限は REQ-701 の表（src/Modules/Zero.Modules.Access/PermissionTable.cs）の行を全部写し、サーバーがセッションに入れるもの
// （OperationPolicy.StaticPermissions：書く操作は○、見る操作は○と閲）を職種ごとに組み立てる。左の列に関わる権限だけを選んで渡すと、
// 「持っている権限から余分な項目が出る」誤りを見つけられないため。
import { cleanup, configure, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Role = 'physician' | 'nurse' | 'dietitian' | 'clerk' | 'admin'
const roles: readonly Role[] = ['physician', 'nurse', 'dietitian', 'clerk', 'admin']
/** O＝できる、V＝見るだけ、D＝設定で許したときだけ（セッションには入らない）、X＝できない。並びは roles と同じ。 */
const table: readonly (readonly [write: string, view: string | null, cells: string])[] = [
  ['patient.register', 'patient.register.view', 'ODXOX'],
  ['patient.duplicate_flag', 'patient.duplicate_flag.view', 'OOXOX'],
  ['patient.basic.read', 'patient.basic.read.view', 'OOOOX'],
  ['insurance.record', 'insurance.record.view', 'VVXOX'],
  ['allergy.record', 'allergy.record.view', 'OOXVX'],
  ['allergy.record.food', 'allergy.record.food.view', 'OOOXX'],
  ['appointment.manage', 'appointment.manage.view', 'OOXOX'],
  ['appointment.manage.nutrition', 'appointment.manage.nutrition.view', 'OOOOX'],
  ['questionnaire.import', 'questionnaire.import.view', 'OOVOX'],
  ['preinterview.record', 'preinterview.record.view', 'OOXXX'],
  ['preinterview.record.height_weight', 'preinterview.record.height_weight.view', 'OOOXX'],
  ['record.physician.write', 'record.physician.write.view', 'OXXXX'],
  ['record.history.read', 'record.history.read.view', 'OOOXX'],
  ['record.version.print', 'record.version.print.view', 'OXXXX'],
  ['record.nursing.write', 'record.nursing.write.view', 'VOVXX'],
  ['record.nutrition.write', 'record.nutrition.write.view', 'VVOXX'],
  ['delegated_entry.record', 'delegated_entry.record.view', 'XDXDX'],
  ['delegated_entry.prescription', 'delegated_entry.prescription.view', 'XDXDX'],
  ['delegated_entry.lab_order', 'delegated_entry.lab_order.view', 'XDXDX'],
  ['delegated_entry.procedure', 'delegated_entry.procedure.view', 'XDXDX'],
  ['order.confirm', 'order.confirm.view', 'OXXXX'],
  ['disease.read', 'disease.read.view', 'OVVXX'],
  ['order.nutrition_request.confirm', 'order.nutrition_request.confirm.view', 'OXXXX'],
  ['procedure.execution.record', 'procedure.execution.record.view', 'OOXXX'],
  ['verbal_order.execution.record', 'verbal_order.execution.record.view', 'OOXXX'],
  ['verbal_order.confirm', 'verbal_order.confirm.view', 'OXXXX'],
  ['specimen.collect', 'specimen.collect.view', 'OOXXX'],
  ['specimen.submit', 'specimen.submit.view', 'OOXOX'],
  ['billing.operate', 'billing.operate.view', 'VVXOX'],
  ['prescription.print', 'prescription.print.view', 'ODXOX'],
  ['document.write', 'document.write.view', 'OXXXX'],
  ['document.print', 'document.print.view', 'OOXOX'],
  ['lab_result.import', 'lab_result.import.view', 'OOXOX'],
  ['lab_result.confirm', 'lab_result.confirm.view', 'OXXXX'],
  ['lab_result.respond', 'lab_result.respond.view', 'OOOOX'],
  ['care.task.read', 'care.task.read.view', 'OOOOX'],
  ['care.extraction.run', 'care.extraction.run.view', 'OOOOX'],
  ['care.task.handle', 'care.task.handle.view', 'OOOOX'],
  ['care.enrollment.manage', 'care.enrollment.manage.view', 'OOXXX'],
  ['staff.roles.update', 'staff.roles.read', 'XXXXO'],
  ['staff.manage', 'staff.read', 'XXXXO'],
  ['staff.approve', null, 'XXXXO'],
  ['settings.update', 'settings.read', 'XXXXO'],
  ['user.credentials.update', null, 'XXXXO'],
  ['audit.verify', 'audit.read', 'XXXXO'],
  ['billing.mapping.manage', null, 'XXXXO'],
  ['record.unfinalized.read_all', null, 'XXXXO'],
]
const permissionsOf = (role: Role, granted: readonly string[] = []): string[] => [
  ...table.flatMap(([write, view, cells]) => {
    const cell = cells[roles.indexOf(role)]
    return [...(cell === 'O' ? [write] : []), ...(view !== null && (cell === 'O' || cell === 'V') ? [view] : [])]
  }),
  ...granted,
]
/** 設定（staff.prescription_print_roles・staff.patient_registration_roles）で、看護師に処方箋と患者の登録を許したとき。 */
const nurseGrants = ['prescription.print', 'prescription.print.view', 'patient.register', 'patient.register.view']

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const staff = { staffId: 's-1', displayName: '試験 事務' }
const patient = {
  patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: staff, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
}

type Server = { owner?: 'zero' | 'receipt_system'; countsFail?: boolean }
/** 件数は口ごとに違う数にし、別の口の数が入れ替わったら並びの比べで落ちるようにする。項目の名前は web/src の読み取り（parse…）と同じ。 */
function fakeServer({ owner = 'zero', countsFail = false }: Server): void {
  const counts: Record<string, unknown> = {
    '/api/lab-reviews/pending/count': { mine: 3, all: 14, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 1 },
    '/api/lab-reports/unmatched/count': { totalCount: 5, urgentCount: 1 },
    '/api/lab-followups/count': { role: 6, instructed: 60, unlinkNotices: 7 },
    '/api/nutrition-records/unread/count': { count: 8 },
    '/api/prescription-slips/attention/count': { count: 9 },
    '/api/patients/correction-reviews/count': { count: 10 },
    '/api/unfinalized-records/count': { count: 12 },
    '/api/auth/notices/count': { unacknowledged: 0, pendingApprovals: 11 },
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url in counts) return countsFail ? new Response('', { status: 500 }) : json(counts[url])
      if (url === '/api/billing/settings') return json({ receiptVisitOwner: owner, receiptVisitOwnerRevision: 1 })
      if (url.startsWith('/api/patients/p-1/document-counts')) {
        return json({ patientId: 'p-1', counts: { undelivered: 2, undeliveredPreviousEncounters: 0, inProgress: 0, needsAttention: 0, draftsByEncounter: [] }, carePlanReview: null })
      }
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(patient)
      return new Response('', { status: 404 })
    }),
  )
}

const session = (role: Role, granted?: readonly string[]): Session => ({ userId: 'dev-x', displayName: '試験 職員', roles: [role], permissions: permissionsOf(role, granted), idleTimeoutSeconds: 600, environment: null })
function open(s: Session, ref: { patientId: string; accessReason: null } | null): void {
  render(<Workspace session={s} patient={ref as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const business = () => within(nav()).getByRole('group', { name: '業務' })
const patientGroup = () => within(nav()).getByRole('group', { name: /^開いている患者/ })
const itemsIn = (root: HTMLElement) => within(root).getAllByRole('button').map((b) => (b.textContent ?? '').trim())

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const doctorItems = [
  '受付一覧',
  '未確認の結果（3件）', '全部の未確認（14件）', '知らせ（2件）',
  '照合できなかった結果（5件。緊急の印 1件）',
  '対応待ち（6件）', '知らせ（7件）',
  '予約一覧', '検査結果の取り込み', '栄養指導の記録・未読（8件）', '記録の下書き（12件）', '次回の目安・予約なし', '患者を探す（F2）', '新しい患者を登録する',
  '処方の訂正の下書き（件数を読み込めません）', // この口（患者の情報を返す）だけは、偽のサーバーで 404 にしてある
  '処方箋の対応待ち（9件）', '訂正の確かめ待ち（10件）', '同一人物の疑いの一覧', '継続管理（対応候補）', '集計', '記録のテンプレート',
]
const nurseItems = [
  '受付一覧', '照合できなかった結果（5件。緊急の印 1件）', '対応待ち（6件）', '知らせ（7件）', '予約一覧', '検査結果の取り込み', '次回の目安・予約なし', '患者を探す（F2）',
  '同一人物の疑いの一覧', '継続管理（対応候補）', '集計', '記録のテンプレート',
]
const clerkRest = [
  '照合できなかった結果（5件。緊急の印 1件）', '対応待ち（6件）', '知らせ（7件）', '予約一覧', '検査結果の取り込み', '次回の目安・予約なし', '患者を探す（F2）', '新しい患者を登録する',
  '処方箋の対応待ち（9件）', '訂正の確かめ待ち（10件）', '同一人物の疑いの一覧', '継続管理（対応候補）', '集計',
]

type Case = { title: string; role: Role; granted?: readonly string[]; owner?: Server['owner']; business: string[]; patient: string[] }
const cases: Case[] = [
  { title: '医師', role: 'physician', business: doctorItems, patient: ['基本情報', '過去の記録', '文書（未交付 2）', 'この患者の処方箋', '検査結果', '結果への対応'] },
  // 会計連携の設定が receipt_system でも、［レセコンの受付］は医事職員にだけ出る
  { title: '医師（受付の持ち主がレセコン）', role: 'physician', owner: 'receipt_system', business: doctorItems, patient: ['基本情報', '過去の記録', '文書（未交付 2）', 'この患者の処方箋', '検査結果', '結果への対応'] },
  { title: '看護師', role: 'nurse', business: nurseItems, patient: ['基本情報', '過去の記録', '文書（未交付 2）', '検査結果', '結果への対応'] },
  {
    title: '看護師（処方箋と患者の登録を許した設定）', role: 'nurse', granted: nurseGrants,
    business: [
      '受付一覧', '照合できなかった結果（5件。緊急の印 1件）', '対応待ち（6件）', '知らせ（7件）', '予約一覧', '検査結果の取り込み', '次回の目安・予約なし', '患者を探す（F2）', '新しい患者を登録する',
      '処方箋の対応待ち（9件）', '訂正の確かめ待ち（10件）', '同一人物の疑いの一覧', '継続管理（対応候補）', '集計', '記録のテンプレート',
    ],
    patient: ['基本情報', '過去の記録', '文書（未交付 2）', 'この患者の処方箋', '検査結果', '結果への対応'],
  },
  { title: '医事職員（受付の持ち主が ZERO）', role: 'clerk', business: ['受付一覧', ...clerkRest], patient: ['基本情報', '文書（未交付 2）', 'この患者の処方箋', '結果への対応'] },
  { title: '医事職員（受付の持ち主がレセコン）', role: 'clerk', owner: 'receipt_system', business: ['受付一覧', 'レセコンの受付', ...clerkRest], patient: ['基本情報', '文書（未交付 2）', 'この患者の処方箋', '結果への対応'] },
  {
    title: '管理栄養士', role: 'dietitian',
    business: ['栄養指導の一覧', '予約一覧', '記録の下書き（12件）', '患者を探す（F2）', '継続管理（対応候補）', '集計', '記録のテンプレート'],
    patient: ['基本情報', '栄養指導', '過去の記録', '検査結果', '結果への対応'],
  },
]

describe('#1365 3.3.1：左の列に出る項目と順が、職種ごとに決めたとおり（抜けも、権限のない余分な項目もない。受付の画面の項目は通し試験）', () => {
  for (const c of cases) {
    it(`${c.title}：患者を開いた状態で、業務の組と患者の組の項目の並びの全部`, async () => {
      fakeServer({ owner: c.owner })
      open(session(c.role, c.granted), { patientId: 'p-1', accessReason: null })
      await waitFor(() => expect(itemsIn(business())).toEqual(c.business))
      await waitFor(() => expect(itemsIn(patientGroup())).toEqual(c.patient))
      // どちらの区画にも入らない項目が、列に残っていない。Tab の順（文書の順）は、業務 → 患者
      expect(itemsIn(nav())).toEqual([...c.business, ...c.patient])
    })
  }

  it('管理者：設定の項目だけが出て、患者の組は出ない', async () => {
    fakeServer({})
    open(session('admin'), null)
    await waitFor(() =>
      expect(itemsIn(business())).toEqual(['会計連携の設定', '受付の状態の名前の設定', '医療機関の情報の設定', '継続管理の設定', '検査会社', '医療機関のテンプレート', '問診の項目の設定', '測定の項目の設定', '文書の設定', '診療科の設定', '検査結果への対応の設定', '職員の管理', '申請（承認待ち 11件）', '管理者権限の一覧', '全職員の記録の下書き', '安全設定の確かめ']),
    )
    expect(itemsIn(nav())).toHaveLength(16)
    expect(within(nav()).queryByRole('group', { name: /開いている患者/ })).toBeNull()
  })

  it('UI-6-10：件数を読み込めないときも、項目は消えず順も同じで、「（件数を読み込めません）」と出る（0件と書かない。医師）', async () => {
    fakeServer({ countsFail: true })
    open(session('physician'), { patientId: 'p-1', accessReason: null })
    const unread = '（件数を読み込めません）'
    await waitFor(() =>
      expect(itemsIn(business())).toEqual([
        '受付一覧', `未確認の結果${unread}`, `照合できなかった結果${unread}`, `対応待ち${unread}`, `知らせ${unread}`, '予約一覧', '検査結果の取り込み', `栄養指導の記録・未読${unread}`, `記録の下書き${unread}`,
        '次回の目安・予約なし', '患者を探す（F2）', '新しい患者を登録する', `処方の訂正の下書き${unread}`, `処方箋の対応待ち${unread}`, `訂正の確かめ待ち${unread}`,
        '同一人物の疑いの一覧', '継続管理（対応候補）', '集計', '記録のテンプレート',
      ]),
    )
  })
})

describe('#1365 3.3.1 の区画の決まり4・5：2つの区画は、それぞれ見出しを名前に持つ', () => {
  it('UI-3-7：患者の組の名前に、開いている患者の氏名と患者ID（7桁）が入る。「業務」の見出しは読み上げに残る', async () => {
    fakeServer({})
    open(session('nurse'), { patientId: 'p-1', accessReason: null })
    await waitFor(() => expect(within(nav()).getByRole('group', { name: /^開いている患者\s*試験\s*太郎\s*（\s*0012340\s*）$/ })).toBeTruthy())
    expect(within(patientGroup()).getByRole('heading', { name: /試験\s*太郎\s*（\s*0012340\s*）/ })).toBeTruthy()
    expect(within(business()).getByRole('heading', { name: '業務' })).toBeTruthy()
  })

  it('患者を開いていないときは、患者の組を出さない（看護師）', async () => {
    fakeServer({})
    open(session('nurse'), null)
    await waitFor(() => expect(itemsIn(business())).toEqual(nurseItems))
    expect(itemsIn(nav())).toEqual(nurseItems)
    expect(within(nav()).queryByRole('group', { name: /開いている患者/ })).toBeNull()
  })
})
