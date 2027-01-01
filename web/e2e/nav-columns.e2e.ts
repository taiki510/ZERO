// #1365（左の行き先の列を、「業務」と「開いている患者」の2つの区画に分けて別々に送る。リスクA：患者の組の見出し（氏名・患者ID）の置き方を変える）の通し試験。
// 【実装前の受入テスト】テスト担当が実装より先に、実装者とは独立に書いた。実装がないので、今は失敗する。
//
// 根拠：docs/specs/experience-design.md 3.3.1（区画の決まり、業務の項目の順、現在の項目を見せる処理、確かめの表）・7節の V-59・V-01、
//       #1365 の受入条件とコメント（PR #1393 のレビューの推奨。#822 への申し送りの、高さを縮めた後に現在の項目が隠れる件）。
//
// 「見える」は、文字の全部の行とボタンの枠が、画面とスクロールする区画の見える範囲に入り、上に何も重なっていないこと（support/visible.ts。端数のため 1px までのずれは許す）。
// 職員が列を送らずに見えるかを確かめるので、測る前に試験の側から列を送らない。列の項目を押すときは、Playwright が区画を送って押すことがある（職員が送って押すのと同じ）。
//
// 応答を差し替えるもの（ほかは本物のサーバー）：
//   - 看護師に処方箋を許した設定：セッションの権限に足す。今のサーバーは、設定で許した権限をセッションの応答に入れない（OperationPolicy.StaticPermissions）ので、本物では項目が出ない
//   - 受付の持ち主がレセコン（会計連携の設定）：医療機関全体の設定なので、ほかの試験の受付を止めないように、応答だけを変える
//   - 文書の件数：3つの印を同時に出すため、本物の応答の数だけを変える
// 確かめないこと：出る項目と順の全部（web/src/shell/navColumn.issue1365.acceptance.test.tsx）、職員が送った位置を件数の読み直しで戻さないこと・1920×1080・境目の見え方（設計の表で実装者と画面の確認の担当）、
//   縦のスクロールバーが幅を取る場合（ヘッドレスの Chromium は描かない）。
// 架空の患者・架空の検査会社だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nav-columns
import type { Browser, Locator, Page, Route } from '@playwright/test'
import { apiHeaders, appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import {
  addAllergy, apiOk, band, button, daysAgo, finalizedRecord, finalizeRequest, main, nav, openPatient, openRequest, own, prepareVisit, rowOf, sameDay, short, soap, startExamination, suffix, uniqueKana,
  type Json, type Staff, type Visit,
} from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const STANDARD = { width: 1366, height: 768 } as const
const SMALL = { width: 1366, height: 660 } as const

// ---- 職員 ----

type Setup = (page: Page) => Promise<void>
/** 職員ごとに別のブラウザの枠。setups の差し替えは、ログインの後に置いて読み込み直す（セッションの応答から効かせるため）。 */
async function staff(browser: Browser, userId: DevUserId, ...setups: Setup[]): Promise<Staff> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: STANDARD, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  context.setDefaultTimeout(20_000)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId)
  for (const s of setups) await s(page)
  if (setups.length > 0) {
    await page.reload()
    await page.getByRole('banner').waitFor()
  }
  // 途中の差し替えを残して閉じない（理由は support/test.ts の settledRoutes。#1567）
  return { page, close: () => page.unrouteAll({ behavior: 'ignoreErrors' }).then(() => context.close()) }
}
/** 本物の応答の JSON を change で変えて返す。 */
const changed = (change: (body: Json) => Json) => async (route: Route): Promise<void> => {
  if (route.request().method() !== 'GET') return route.fallback()
  const response = await route.fetch()
  if (!response.ok()) return route.fulfill({ response })
  return route.fulfill({ response, json: change((await response.json()) as Json) })
}
/** 看護師に処方箋を許した設定。件数の口は、サーバーが断る（設定は変えていない）ので 1件と答える。 */
const slipsAllowed: Setup = async (page) => {
  await page.route('**/api/auth/session', changed((s) => ({ ...s, permissions: [...(s.permissions as string[]), 'prescription.print', 'prescription.print.view'] })))
  await page.route('**/api/prescription-slips/attention/count', (route) => route.fulfill({ json: { count: 1 } }))
}
const receiptOwner: Setup = async (page) => {
  await page.route('**/api/billing/settings', changed((s) => ({ ...s, receiptVisitOwner: 'receipt_system' })))
}
const documentCountsPath = (patientId: string) => new RegExp(`/api/patients/${patientId}/document-counts`)
/** 文書の3つの印（対応が要る・未交付・下書き）を同時に出す。対応が要るは、サーバーが返す職種（医師）だけ。 */
const documentMarks = (n: number) => (body: Json): Json => {
  const counts = body.counts as Json
  return { ...body, counts: { ...counts, undelivered: n, inProgress: n, ...('needsAttention' in counts ? { needsAttention: n } : {}) } }
}

// ---- 患者（API で準備する） ----

/**
 * 帯2が3段になる患者（exam-frame.e2e.ts の #966 の「識別の段が2段に折り返す患者」と同じ値）：氏名15字・カナ25字（空白を除く）、同じ読みの患者・薬のアレルギー・同一人物の疑い3人。
 * 設計の表は「氏名14字・カナ22字で帯2が3段」と書くが、その値は 1366 の幅で識別の段が折り返さず、帯1と帯2は普通の患者と同じ 118px だった（2026-12-29 に手元で測った）。3段の方に合わせ、字数を増やした。
 */
const TALL_NAME = '試験　長い名前の太郎左衛門之助輔'
const tallKana = () => `${uniqueKana(5)}ナガイナマエノタロウザエモンノスケ`
async function tallVisit(clerk: Page, recorder: Page, kana = tallKana(), birthDate = '1958-03-14'): Promise<Visit> {
  expect([TALL_NAME, kana].map((t) => t.replace(/\s/g, '').length), '氏名15字・カナ25字').toEqual([15, 25])
  const v = await prepareVisit(clerk, TALL_NAME, birthDate, kana)
  await prepareVisit(clerk, '試験 花子', '1961-05-06', kana) // 同じ読みの患者
  for (const [i, name] of ['試験 一郎', '試験 二郎', '試験 三郎'].entries()) {
    const other = await prepareVisit(clerk, name, `1960-01-0${i + 1}`, uniqueKana())
    await apiOk(clerk, 'POST', `/api/patients/${v.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由' })
  }
  await addAllergy(recorder, v)
  return v
}
/**
 * 帯1と帯2が、帯2が2段の患者（118px）より高い。設計の「帯2が3段」の患者で測っていることの前提。
 * 帯2の高さは、アレルギーを読み込んでいる間は 127.98px、読み終わると 129.58px なので、読み終わった文（tallVisit が足した薬のアレルギー。どの職種にも出る）を待ってから測る。
 */
async function expectTallBand(page: Page): Promise<void> {
  const allergy = page.getByRole('region', { name: '開いている患者', exact: true }).getByText(/^アレルギー：あり（薬/)
  await expect(allergy, '前提：帯2のアレルギーを読み終わっていない').toBeVisible()
  await layoutSettled(page)
  expect((await page.getByRole('banner').boundingBox())!.height, '前提：帯2が3段になっていない').toBeGreaterThanOrEqual(128)
}
/** 看護師が確認済みにした後で、医事職員が書き写しを直した問診（「未確認（変更あり）」）。 */
async function changedQuestionnaire(admin: Page, clerk: Page, nurse: Page, v: Visit): Promise<void> {
  await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
  const items = (await apiOk(clerk, 'GET', '/api/questionnaire-items')).items as { itemId: string; standardKind: string | null }[]
  const itemId = items.find((i) => i.standardKind === 'allergies')!.itemId
  const created = await apiOk(clerk, 'POST', `/api/encounters/${v.encounterId}/questionnaires`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const path = `/api/questionnaires/${String(created.questionnaireId)}`
  const entry = (n: unknown, answer: Json, more: Json = {}) =>
    apiOk(clerk, 'POST', `${path}/entries`, { requestId: crypto.randomUUID(), ...own(v), expectedChangeNumber: n, freeText: '', answers: [{ itemId, ...answer }], ...more })
  const first = await entry(1, { presence: 'yes', text: '架空薬A（発疹）' })
  const confirmed = await apiOk(nurse, 'POST', `${path}/confirmations`, { requestId: crypto.randomUUID(), ...own(v), expectedChangeNumber: first.changeNumber })
  await entry(confirmed.changeNumber ?? first.changeNumber, { presence: 'no', text: null }, { correctionReason: '架空の聞き直し' })
}
/** 緊急の印のある報告を、どの患者にも結び付かない形で1件取り込む（HZ-524。0件の文で通さない）。 */
async function importUrgentUnmatched(admin: Page, clerk: Page): Promise<void> {
  const source = `V${suffix()}`
  await apiOk(admin, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  const day = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(daysAgo(2))
  const file = [
    `H,ZLR,1,${source},B-${suffix()},${day}T09:00:00+09:00`,
    ['R', `A${suffix()}`, '', '', '架空 未登録', uniqueKana(), '1949-11-30', 'M', day, day, 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'HH'].join(','),
    'T,1',
    '',
  ].join('\n')
  const r = await clerk.request.fetch('/api/lab-result-imports', {
    method: 'POST', headers: await apiHeaders(clerk), multipart: { requestId: crypto.randomUUID(), file: { name: `${source}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(r.status(), '架空の検査結果の取り込み').toBeLessThan(400)
}

// ---- 左の列 ----

const business = (page: Page) => nav(page).getByRole('group', { name: '業務', exact: true })
const patientGroup = (page: Page) => nav(page).getByRole('group', { name: /^開いている患者/ })
const current = (page: Page) => nav(page).locator('[aria-current="page"]')
const PENDING = /^未確認の結果（\d+件）$/
const PENDING_UNREAD = '未確認の結果（件数を読み込めません）'
const URGENT = /^照合できなかった結果（\d+件。緊急の印 [1-9]\d*件）$/
const exactly = (item: string | RegExp) => (typeof item === 'string' ? new RegExp(`^${item.replace(/[（）()・]/g, '\\$&')}$`) : item)

/** 1つの項目の全部が、列を送らずに見える。 */
async function expectItemSeen(page: Page, item: Locator, at: string): Promise<void> {
  await expect(item, `${at}：項目がない`).toHaveCount(1)
  await layoutSettled(page)
  expect.soft(await hiddenBecause(item), `${at}：項目の全部が見えない`).toBeNull()
}
/** V-01 の「左の列の現在の項目」。name の項目が今の場所で、全部見える。ページは送られていない。 */
async function expectCurrentSeen(page: Page, name: string | RegExp, at: string): Promise<void> {
  await expect(current(page), `${at}：現在の項目`).toHaveText(exactly(name))
  await expectItemSeen(page, current(page), `${at}：現在の項目 ${String(name)}`)
  expect(await page.evaluate(() => window.scrollY), `${at}：ページが送られた`).toBe(0)
}
/** V-59 の患者の組：見出しの氏名と患者IDの全部と、items のとおりの項目（抜けも余分もない）の1つずつが、列を送らずに見える。 */
async function expectPatientGroupSeen(page: Page, v: Visit, items: readonly (string | RegExp)[], at: string): Promise<void> {
  const group = patientGroup(page)
  await expect(group.getByRole('button'), `${at}：患者の組の項目`).toHaveText(items.map(exactly))
  await layoutSettled(page)
  const heading = group.getByRole('heading')
  for (const words of ['開いている患者', v.name, v.number]) expect.soft(await unseen(heading, words), `${at}：患者の組の見出しの「${words}」の全部が見えない`).toBeNull()
  const lines = await heading.getByText(v.number, { exact: true }).evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    return new Set([...range.getClientRects()].map((r) => Math.round(r.top))).size
  })
  expect.soft(lines, `${at}：見出しの患者IDが途中で折れている`).toBe(1)
  for (const [i, item] of (await group.getByRole('button').all()).entries()) expect.soft(await hiddenBecause(item), `${at}：患者の組の「${String(items[i])}」の全部が見えない`).toBeNull()
}

type Action = '診察画面を開く' | '予診を開く' | '会計連携を開く' | '問診を開く'
const opens: Record<Action, string> = { 診察画面を開く: '診察', 予診を開く: '予診', 会計連携を開く: '会計連携', 問診を開く: '問診' }
/** 受付一覧の行の帯から、同じ受付の画面を順に開く（開いた画面が、患者の組の「本日 … の受付」の下に並ぶ）。 */
async function openEncounter(page: Page, v: Visit, actions: readonly Action[]): Promise<void> {
  for (const action of actions) {
    await button(nav(page), '受付一覧').click()
    await rowOf(page, v).click()
    await expect(band(page)).toContainText(v.number)
    await button(band(page), action).click()
    await expect(current(page), `［${action}］の後の現在の項目`).toHaveText(new RegExp(`^${opens[action]}(（.*）)?$`))
  }
}

// ---- 職種 ----

type Role = {
  title: string
  user: DevUserId
  setups: Setup[]
  /** 開く画面。最後が、その職種がふだん使う患者の画面。管理栄養士は受付一覧を持たないので、依頼の一覧から開く。 */
  actions: Action[] | 'nutrition'
  here: string
  patient: string[]
  /** 業務の一番下の項目。 */
  last: string
}
const doctor: Role = {
  title: '医師（診察中）', user: 'dev-doctor', setups: [], actions: ['予診を開く', '問診を開く', '会計連携を開く', '診察画面を開く'], here: '診察', last: '記録のテンプレート',
  patient: ['基本情報', '予診', '問診', '診察', '会計連携', '処方箋', '過去の記録', '文書', 'この患者の処方箋', '検査結果', '結果への対応'],
}
const nurse: Role = {
  title: '看護師（予診）', user: 'dev-nurse', setups: [], actions: ['問診を開く', '会計連携を開く', '予診を開く'], here: '予診', last: '記録のテンプレート',
  patient: ['基本情報', '予診', '問診', '会計連携', '過去の記録', '文書', '検査結果', '結果への対応'],
}
const nurseWithSlips: Role = {
  ...nurse, title: '看護師（予診。処方箋を許した設定）', setups: [slipsAllowed], patient: ['基本情報', '予診', '問診', '会計連携', '処方箋', '過去の記録', '文書', 'この患者の処方箋', '検査結果', '結果への対応'],
}
const clerk: Role = {
  title: '医事職員（会計連携。受付の持ち主がレセコン）', user: 'dev-clerk', setups: [receiptOwner], actions: ['問診を開く', '会計連携を開く'], here: '会計連携', last: '集計',
  patient: ['基本情報', '問診', '会計連携', '処方箋', '文書', 'この患者の処方箋', '結果への対応'],
}
const dietitian: Role = {
  title: '管理栄養士（栄養指導）', user: 'dev-dietitian', setups: [], actions: 'nutrition', here: '栄養指導', last: '記録のテンプレート',
  patient: ['基本情報', '予診', '問診', '栄養指導', '過去の記録', '検査結果', '結果への対応'],
}
async function openHere(page: Page, role: Role, v: Visit): Promise<void> {
  if (role.actions !== 'nutrition') return openEncounter(page, v, role.actions)
  await openRequest(page, v)
  await button(nav(page), '栄養指導').click()
  await expect(current(page)).toHaveText('栄養指導')
}
/** 診察中の受付と、管理栄養士が患者を開くための依頼。 */
async function plainVisit(browser: Browser, name: string): Promise<Visit> {
  const [c, d] = [await staff(browser, 'dev-clerk'), await staff(browser, 'dev-doctor')]
  const v = await prepareVisit(c.page, name, '1959-08-07', uniqueKana())
  await startExamination(d.page, v)
  await finalizeRequest(d.page, v, short('架空'))
  await c.close()
  await d.close()
  return v
}

for (const role of [doctor, nurse, nurseWithSlips, clerk, dietitian]) {
  test(`V-59（患者の組だけ。件数の2つの行は別の試験）・V-01（左の列の現在の項目だけ）・UI-3-7：${role.title}：1366×768 で、患者の画面にいるときも業務の一番下の項目を開いたときも、患者の組の見出し（氏名・患者ID）と項目の全部が列を送らずに見える。1366×660 でも、開いたまま縮めても、現在の項目が見える`, async ({ browser, page }) => {
    await sameDay(page, 240_000)
    const v = await plainVisit(browser, '架空 左列花子')
    const s = await staff(browser, role.user, ...role.setups)
    const p = s.page
    await openHere(p, role, v)
    await expectPatientGroupSeen(p, v, role.patient, '768・患者の画面')
    await expectCurrentSeen(p, role.here, '768・患者の画面')

    await button(business(p), role.last).click()
    await expectCurrentSeen(p, role.last, '768・業務の一番下')
    await expectPatientGroupSeen(p, v, role.patient, '768・業務の一番下')

    // #822 への申し送り：開いたまま高さを縮める（業務の組の項目・患者の組の項目のどちらでも）
    await resizeAndSettle(p, SMALL)
    await expectCurrentSeen(p, role.last, '768から660へ縮めた・業務の一番下')
    await button(patientGroup(p), '結果への対応').click()
    await expectCurrentSeen(p, '結果への対応', '660・患者の組の一番下')
    await button(business(p), role.last).click()
    await expectCurrentSeen(p, role.last, '660・業務の一番下')
    await resizeAndSettle(p, STANDARD)
    await button(patientGroup(p), '結果への対応').click()
    await expectCurrentSeen(p, '結果への対応', '768・患者の組の一番下')
    await resizeAndSettle(p, SMALL)
    await expectCurrentSeen(p, '結果への対応', '768から660へ縮めた・患者の組の一番下')
    await s.close()
  })
}

test('V-01（左の列の現在の項目だけ）：管理者：1366×660 で業務の一番下の項目を開いたときと、開いたまま 768 から 660 に縮めたときに、現在の項目が見える。患者の組は出ない', async ({ browser }) => {
  const admin = await staff(browser, 'dev-admin')
  const p = admin.page
  // 設定の項目が後から下に足されると、下から2番目を見たまま通ってしまう（#550 で起きた）。一番下が替わったら、ここで落とす
  const last = '安全設定の確かめ'
  await expect(business(p).getByRole('button').last(), '前提：業務の一番下の項目が替わった（この試験の last を、新しい一番下の項目に替える）').toHaveText(exactly(last))
  await button(business(p), last).click()
  await expectCurrentSeen(p, last, '768・業務の一番下')
  await resizeAndSettle(p, SMALL)
  await expectCurrentSeen(p, last, '768から660へ縮めた・業務の一番下')
  await button(business(p), '会計連携の設定').click()
  await button(business(p), last).click()
  await expectCurrentSeen(p, last, '660・業務の一番下')
  await expect(patientGroup(p)).toHaveCount(0)
  await admin.close()
})

test('V-59・UI-4-4：最も長い値を同時に当てた医師（氏名15字・カナ25字で帯2が3段、文書の印が3つ、「問診（未確認（変更あり））」、［栄養指導の記録］を開いた後）：1366×768 で、文書の件数と問診の状態が遅れて届いた後も、患者の組の見出しと項目の全部と現在の項目が見える。［未確認の結果（N件）］は、768 と 660 の、患者の画面・受付一覧・その画面を開いているときに、件数を読めないときも、文の終わりまで見える。660 で患者の組の一番下を開くと、現在の項目が見え、患者は帯2で見分けられる', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const [admin, c, n, dt, d0] = [await staff(browser, 'dev-admin'), await staff(browser, 'dev-clerk'), await staff(browser, 'dev-nurse'), await staff(browser, 'dev-dietitian'), await staff(browser, 'dev-doctor')]
  const v = await tallVisit(c.page, n.page)
  await startExamination(d0.page, v)
  await changedQuestionnaire(admin.page, c.page, n.page, v)
  await finalizedRecord(dt.page, v, null, soap('長い名前の患者'))
  for (const s of [admin, c, n, dt, d0]) await s.close()

  const d = await staff(browser, 'dev-doctor')
  const p = d.page
  // 文書の件数と問診の読みを、放すまで画面に渡さない
  const waiting: (() => void)[] = []
  let hold = true
  const late = (change: (body: Json) => Json) => async (route: Route) => {
    if (hold) await new Promise<void>((resolve) => waiting.push(resolve))
    return changed(change)(route)
  }
  await p.route(documentCountsPath(v.patientId), late(documentMarks(1)))
  await p.route(new RegExp(`/api/encounters/${v.encounterId}/questionnaire(\\?|$)`), late((body) => body))
  await openEncounter(p, v, doctor.actions as Action[])
  await expectTallBand(p)
  // 過去の記録から開くと、患者を開き直さないので、受付の画面の項目と［栄養指導の記録］が同時に並ぶ（12項目）
  await button(patientGroup(p), '過去の記録').click()
  await main(p).getByRole('button', { name: '開いて読む' }).click()
  await expect(current(p)).toHaveText('栄養指導の記録')
  await button(patientGroup(p), '診察').click()
  const items = (questionnaire: string | RegExp, documents: string) => ['基本情報', '予診', questionnaire, '診察', '会計連携', '処方箋', '栄養指導の記録', '過去の記録', documents, 'この患者の処方箋', '検査結果', '結果への対応']
  await expectPatientGroupSeen(p, v, items('問診', '文書（読み込み中）'), '768・件数が届く前')
  expect(waiting.length, '前提：遅らせた読み（文書の件数と問診）').toBeGreaterThanOrEqual(2)
  hold = false
  for (const give of waiting.splice(0)) give()
  const marks = '文書（対応が要る 1・未交付 1・下書き 1）'
  const longest = items('問診（未確認（変更あり））', marks)
  await expectPatientGroupSeen(p, v, longest, '768・件数が届いた後')
  await expectCurrentSeen(p, '診察', '768・件数が届いた後')

  const pendingSeen = async (name: string | RegExp, at: string) => {
    const item = business(p).getByRole('button', { name })
    await button(patientGroup(p), '診察').click()
    await expectItemSeen(p, item, `${at}・患者の画面の［未確認の結果］`)
    await button(business(p), '受付一覧').click()
    await expectItemSeen(p, item, `${at}・受付一覧の［未確認の結果］`)
    await item.click()
    await expect(current(p)).toHaveText(name)
    await expectItemSeen(p, item, `${at}・その画面の［未確認の結果］`)
  }
  await pendingSeen(PENDING, '768')
  await button(business(p), '記録のテンプレート').click()
  await expectCurrentSeen(p, '記録のテンプレート', '768・業務の一番下')
  // 問診の状態は、今の画面では［診察］［問診］を開いている間だけ付く。業務の画面で付くかどうかは決めない
  await expectPatientGroupSeen(p, v, items(/^問診(（.*）)?$/, marks), '768・業務の一番下')

  await resizeAndSettle(p, SMALL)
  await pendingSeen(PENDING, '660')
  await button(patientGroup(p), '診察').click()
  await expectCurrentSeen(p, '診察', '660・診察')
  await button(patientGroup(p), '結果への対応').click()
  await expectCurrentSeen(p, '結果への対応', '660・患者の組の一番下')
  // この状態では、組の見出し（氏名・患者ID）が上へ外れてよい（3.3.1 の「残る限界」）。患者は帯2で見分ける
  const band2 = p.getByRole('region', { name: '開いている患者', exact: true })
  for (const words of [v.name, v.number]) expect.soft(await unseen(band2, words), `660・患者の組の一番下：帯2の「${words}」の全部が見えない`).toBeNull()

  await p.route('**/api/lab-reviews/pending/count', (route) => route.fulfill({ status: 500, body: '' }))
  await pendingSeen(PENDING_UNREAD, '660・件数を読めない')
  await resizeAndSettle(p, STANDARD)
  await pendingSeen(PENDING_UNREAD, '768・件数を読めない')
  await d.close()
})

test('V-59・HZ-524（左の列の件数の行が、患者を開いている間も見えることだけ）：緊急の印のある照合できなかった結果があるとき、看護師・医事職員（受付の持ち主がレセコン）・処方箋を許した設定の看護師の 1366×660 で、［照合できなかった結果（N件。緊急の印 N件）］が、患者の画面でも受付一覧でも、帯2が3段の患者でも、列を送らずに文の終わりまで見える。字下げはない', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const [admin, c, n] = [await staff(browser, 'dev-admin'), await staff(browser, 'dev-clerk'), await staff(browser, 'dev-nurse')]
  await importUrgentUnmatched(admin.page, c.page)
  const plain = await prepareVisit(c.page, '架空 左列春子', '1959-08-07', uniqueKana())
  const tall = await tallVisit(c.page, n.page)
  for (const s of [admin, c, n]) await s.close()
  for (const role of [nurse, clerk, nurseWithSlips]) {
    const s = await staff(browser, role.user, ...role.setups)
    const p = s.page
    await p.route(documentCountsPath(tall.patientId), changed(documentMarks(1)))
    await p.setViewportSize(SMALL)
    const item = business(p).getByRole('button', { name: /^照合できなかった結果/ })
    if (role === clerk) await expect(button(business(p), 'レセコンの受付'), '前提：［レセコンの受付］が出ている').toHaveCount(1)
    for (const [who, v] of [['普通の患者', plain], ['帯2が3段の患者', tall]] as const) {
      const at = `${role.title}・${who}`
      await openHere(p, role, v)
      await expect(patientGroup(p).getByRole('button')).toHaveCount(role.patient.length)
      if (v === tall) await expectTallBand(p)
      await expect(item, `${at}：緊急の印の件数`).toHaveText(URGENT)
      await expectItemSeen(p, item, `${at}・患者の画面の［照合できなかった結果］`)
      await button(business(p), '受付一覧').click()
      await expect(current(p)).toHaveText('受付一覧')
      await expectItemSeen(p, item, `${at}・受付一覧の［照合できなかった結果］`)
    }
    const left = (target: Locator) =>
      target.evaluate((el) => {
        const range = document.createRange()
        range.selectNodeContents(el)
        return range.getClientRects()[0]!.left
      })
    expect.soft(Math.abs((await left(item)) - (await left(button(business(p), '受付一覧')))), `${role.title}：［照合できなかった結果］が字下げされている`).toBeLessThanOrEqual(1)
    await s.close()
  }
})

test('3.3.1 の「現在の項目を見せる処理」の3（UI-4-4、HZ-524・HZ-527 のうち左の列の件数の行が隠れたまま残らないことだけ）：業務の一番下の項目を開いた後に患者の画面へ戻ると、業務の組が一番上へ戻り、医師は 1366×768 で［未確認の結果（N件）］、看護師は 1366×660 で［照合できなかった結果（N件。緊急の印 N件）］が見える。患者の画面から別の患者の画面へ移ったときも戻る', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const admin = await staff(browser, 'dev-admin')
  const c = await staff(browser, 'dev-clerk')
  await importUrgentUnmatched(admin.page, c.page)
  await admin.close()
  const other = await prepareVisit(c.page, '架空 別人夏子', '1966-07-08', uniqueKana())
  await c.close()
  const v = await plainVisit(browser, '架空 左列秋子')
  for (const [role, size, name] of [[doctor, STANDARD, PENDING], [nurse, SMALL, URGENT]] as const) {
    const s = await staff(browser, role.user)
    const p = s.page
    await p.setViewportSize(size)
    await openHere(p, role, v)
    const item = business(p).getByRole('button', { name })
    await button(business(p), role.last).click()
    await expectCurrentSeen(p, role.last, `${role.title}・業務の一番下`)
    expect(await hiddenBecause(item), `前提：${role.title}の業務の一番下で、件数の行がまだ見えている（戻ったことを確かめられない）`).not.toBeNull()
    await button(patientGroup(p), role.here).click()
    await expectCurrentSeen(p, role.here, `${role.title}・患者の画面へ戻った後`)
    await expectItemSeen(p, item, `${role.title}・患者の画面へ戻った後の件数の行`)

    // 患者の画面にいる間に業務の組を下へ送ってから、別の患者を開く（基本情報が出る）
    await business(p).hover()
    await p.mouse.wheel(0, 3000)
    await expect.poll(() => hiddenBecause(item), { message: '前提：業務の組を下へ送れていない' }).not.toBeNull()
    await openPatient(p, other)
    await expectCurrentSeen(p, '基本情報', `${role.title}・別の患者を開いた後`)
    await expectItemSeen(p, item, `${role.title}・別の患者を開いた後の件数の行`)
    await s.close()
  }
})

// ---- 業務の項目に今までどおり届く ----

/** 項目の名前（件数の前まで）と、開いた画面の見出し。今の main（2026-12-28）で1つずつ開いて写した。「知らせ」は2つあるので、何番目かで見分ける。 */
type Entry = readonly [name: string, heading: string, nth?: number]
const E = {
  reception: ['受付一覧', '受付一覧'], receipt: ['レセコンの受付', 'レセコンの受付'], nutrition: ['栄養指導の一覧', '栄養指導の一覧'],
  pending: ['未確認の結果', '未確認の結果'], pendingAll: ['全部の未確認', '未確認の結果'], pendingNotices: ['知らせ', '未確認の結果', 0],
  unmatched: ['照合できなかった結果', '照合できなかった結果'], followUps: ['対応待ち', '対応待ち'],
  appointments: ['予約一覧', '予約一覧'], labImport: ['検査結果の取り込み', '検査結果の取り込み'], unread: ['栄養指導の記録・未読', '栄養指導の記録・未読'], drafts: ['記録の下書き', '記録の下書き'],
  unbooked: ['次回の目安・予約なし', '次回の目安があり、予約がない患者'], search: ['患者を探す', '患者を探す'], register: ['新しい患者を登録する', '新しい患者を登録する'],
  corrections: ['処方の訂正の下書き', '処方の訂正の下書き'], slips: ['処方箋の対応待ち', '処方箋の対応待ち'], reviews: ['訂正の確かめ待ち', '訂正の確かめ待ち'],
  links: ['同一人物の疑いの一覧', '同一人物の疑いの一覧'], care: ['継続管理（対応候補）', '継続管理'], metrics: ['集計', '継続管理の集計'], templates: ['記録のテンプレート', '記録のテンプレート'],
} as const satisfies Record<string, Entry>
const notices = (nth: number): Entry => ['知らせ', '対応待ち', nth]
const reach: [Role, Entry[]][] = [
  [doctor, [E.reception, E.pending, E.pendingAll, E.pendingNotices, E.unmatched, E.followUps, notices(1), E.appointments, E.labImport, E.unread, E.drafts, E.unbooked, E.search, E.register, E.corrections, E.slips, E.reviews, E.links, E.care, E.metrics, E.templates]],
  [nurse, [E.reception, E.unmatched, E.followUps, notices(0), E.appointments, E.labImport, E.unbooked, E.search, E.links, E.care, E.metrics, E.templates]],
  [clerk, [E.reception, E.receipt, E.unmatched, E.followUps, notices(0), E.appointments, E.labImport, E.unbooked, E.search, E.register, E.slips, E.reviews, E.links, E.care, E.metrics]],
  [dietitian, [E.nutrition, E.appointments, E.drafts, E.search, E.care, E.metrics, E.templates]],
]
test('#1365 受入条件2・UI-7-2：1366×660 で患者を開いた状態でも、医師・看護師・医事職員・管理栄養士の業務の項目（0件のものも）の全部を押せて、その画面が出て、現在の項目が見える。医師は Tab だけで、業務 → 患者の順に最後の項目まで届き、フォーカスのある項目が見える', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const v = await plainVisit(browser, '架空 左列冬子')
  for (const [role, entries] of reach) {
    const s = await staff(browser, role.user, ...role.setups)
    const p = s.page
    await p.setViewportSize(SMALL)
    await openPatient(p, v)
    await expect(business(p).getByRole('button'), `${role.title}：業務の項目の数`).toHaveCount(entries.length)
    for (const [name, heading, nth] of entries) {
      // 登録の画面などへ移ると患者が閉じる。どの項目も、患者を開いた状態から押す
      if ((await patientGroup(p).count()) === 0) await openPatient(p, v)
      const item = business(p).getByRole('button', { name: new RegExp(`^${name}(（.*）)?$`) }).nth(nth ?? 0)
      await item.click()
      await expect(item, `${role.title}：［${name}］が現在の項目にならない`).toHaveAttribute('aria-current', 'page')
      await expect(main(p).getByRole('heading', { name: new RegExp(`^${heading}`) }).first(), `${role.title}：［${name}］の画面`).toBeVisible()
      await expectItemSeen(p, current(p), `${role.title}：［${name}］`)
    }
    if (role === doctor) {
      await openPatient(p, v)
      await expect(nav(p), '前提：左の列の件数が届いている').not.toContainText('読み込み中')
      const names = async (root: Locator) => (await root.getByRole('button').allInnerTexts()).map((t) => t.trim())
      const order = [...(await names(business(p))), ...(await names(patientGroup(p)))]
      await business(p).getByRole('button').first().focus()
      const focused = p.locator('*:focus')
      for (const [i, name] of order.entries()) {
        if (i > 0) await p.keyboard.press('Tab')
        await expect(focused, `Tab ${i}回目のフォーカス`).toHaveText(name)
        await expectItemSeen(p, focused, `Tab で届いた［${name}］`)
      }
    }
    await s.close()
  }
})

test('UI-3-7・HZ-001（左の列の患者の組だけ）：1366×660 で、同じ読み・同じ氏名の1人目の患者の組を下まで送ってから2人目を開くと、組の見出し（氏名・患者ID）と項目が2人目のものになって一番上から見える。1人目の遅れて届いた応答（受付・問診・文書の件数）は、2人目の組に出ない', async ({ browser, page }) => {
  await sameDay(page, 360_000)
  const [admin, c, n, d0] = [await staff(browser, 'dev-admin'), await staff(browser, 'dev-clerk'), await staff(browser, 'dev-nurse'), await staff(browser, 'dev-doctor')]
  const kana = tallKana()
  const first = await tallVisit(c.page, n.page, kana)
  const second = await prepareVisit(c.page, TALL_NAME, '1958-04-13', kana)
  await changedQuestionnaire(admin.page, c.page, n.page, first)
  await startExamination(d0.page, first)
  await startExamination(d0.page, second)
  for (const s of [admin, c, n, d0]) await s.close()

  const d = await staff(browser, 'dev-doctor')
  const p = d.page
  await p.setViewportSize(SMALL)
  const waiting: (() => void)[] = []
  const delivered: Promise<void>[] = []
  let hold = true
  const late = (change: (body: Json) => Json) => async (route: Route) => {
    if (!hold || route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    const body = change((await response.json()) as Json)
    delivered.push(
      new Promise<void>((resolve) => waiting.push(resolve)).then(() => route.fulfill({ response, json: body }).catch(() => undefined)), // 画面が要求を取り消していたら（正しい作り方の1つ）渡せない
    )
  }
  await p.route(new RegExp(`/api/encounters/${first.encounterId}(\\?|$)`), late((body) => body))
  await p.route(new RegExp(`/api/encounters/${first.encounterId}/questionnaire(\\?|$)`), late((body) => body))
  await p.route(documentCountsPath(first.patientId), late(documentMarks(7)))
  await openEncounter(p, first, ['予診を開く', '会計連携を開く', '問診を開く'])
  await button(patientGroup(p), '結果への対応').click()
  await expect(current(p)).toHaveText('結果への対応')
  await expect(patientGroup(p).getByRole('button', { name: '文書（読み込み中）' }), '前提：1人目の文書の件数を止めている').toHaveCount(1)
  expect(waiting.length, '前提：1人目の遅らせた応答').toBeGreaterThanOrEqual(2)
  await patientGroup(p).hover()
  await p.mouse.wheel(0, 3000)

  await openPatient(p, second)
  const items = ['基本情報', '過去の記録', '文書', 'この患者の処方箋', '検査結果', '結果への対応']
  const check = async (at: string) => {
    await expectPatientGroupSeen(p, second, items, at)
    await expectCurrentSeen(p, '基本情報', at)
    const text = (await patientGroup(p).innerText()).replace(/\s/g, '')
    for (const wrong of [first.number, '未交付7', '変更あり', 'の受付']) expect(text, `${at}：1人目の「${wrong}」が2人目の組に出ている`).not.toContain(wrong)
  }
  await check('2人目を開いた直後')
  hold = false
  for (const give of waiting.splice(0)) give()
  await Promise.all(delivered)
  await check('1人目の応答が届いた後')

  // 2人目の受付の画面を開いても、1人目の問診の状態・受付の時刻を引き継がない
  await openEncounter(p, second, ['問診を開く'])
  await expect(patientGroup(p).getByRole('button', { name: /^問診/ })).toHaveText('問診')
  await expectCurrentSeen(p, '問診', '2人目の問診')
  for (const words of [second.name, second.number]) expect.soft(await unseen(patientGroup(p).getByRole('heading'), words), `2人目の問診：見出しの「${words}」`).toBeNull()
  await d.close()
})
