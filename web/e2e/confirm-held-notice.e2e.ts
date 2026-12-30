// #1322 の画面の通し試験（開発担当）。確定の窓を開かずに終わったときの「確定へ進んでいません」が、本物のブラウザの配置で読めること（PR #1447 の画面の確認 U1〜U3）。
// 画面の試験（vitest）は配置を計算しないので、面の高さと送り方はここで測る。決まりは docs/specs/ui-guidelines.md UI-6-2・UI-6-9、危険事象は HZ-185・HZ-191。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e confirm-held-notice
import type { Browser, Locator, Page } from '@playwright/test'
import { layoutSettled } from './support/layout.ts'
import { apiOk, finishAndRevert, openExam, orders, own, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { lines } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const kinds = [
  { name: '処方', tab: /^処方（/, list: 'prescriptions' },
  { name: '検査の指示', tab: /^検査（/, list: 'lab-orders' },
  { name: '栄養指導の依頼', tab: /^依頼（/, list: 'nutrition-requests' },
] as const
const confirmName = '内容を確かめて確定する'
const held = `確定へ進んでいません。確定するときは、もう一度［${confirmName}］を押してください。`

/**
 * 記録を確定して「診察終了」から「診察中」へ戻し、追記の下書きを作る（知らせの分だけ指示の面が低くなる）。
 * withCorrection なら、確定した追記の訂正の下書きも置く（同じ医師の新しい追記は、元の記録に1つまで）。
 */
async function revertWithAddenda(doctor: Page, v: Visit, withCorrection: boolean): Promise<void> {
  await finishAndRevert(doctor, v)
  const [original] = (await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as { recordId: string; versionId: string }[]
  const addendum = async (objective: string) => {
    const a = await apiOk(doctor, 'POST', `/api/records/${original!.recordId}/addenda`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: original!.versionId })
    const saved = await apiOk(doctor, 'PUT', `/api/records/${String(a.recordId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: a.revision, subjective: '', objective, assessment: '', plan: '' })
    return { path: `/api/records/${String(a.recordId)}`, revision: saved.revision }
  }
  if (!withCorrection) return void (await addendum('新しい架空の追記'))
  const first = await addendum('確定した架空の追記')
  const done = await apiOk(doctor, 'POST', `${first.path}/finalize`, { requestId: crypto.randomUUID(), ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: first.revision })
  // 訂正の下書きも「確定していない追記」に数えるので、新しい追記を先に作る
  await addendum('新しい架空の追記')
  await apiOk(doctor, 'POST', `${first.path}/corrections`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: done.versionId })
}

/** 処方の下書き2件（2行ずつ）、検査の指示と栄養指導の依頼の下書き1件ずつ。 */
async function prepareDrafts(doctor: Page, v: Visit): Promise<void> {
  const base = `/api/encounters/${v.encounterId}`
  for (let i = 0; i < 2; i++) {
    const rx = await apiOk(doctor, 'POST', `${base}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
    await apiOk(doctor, 'PUT', `/api/prescriptions/${String(rx.prescriptionId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: rx.revision, dispensing: 'outside', lines: await lines(doctor, '1', 2) })
  }
  const tests = (await apiOk(doctor, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string; specimen: string }[]
  const t = tests.find((x) => x.specimen === 'blood')!
  const lab = await apiOk(doctor, 'POST', `${base}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(doctor, 'PUT', `/api/lab-orders/${String(lab.labOrderId)}/draft`, { ...own(v), expectedRevision: lab.revision, timing: 'same_day', destination: 'inside', items: [{ itemNo: 1, testReleaseId: t.releaseId, testCode: t.code }] })
  const nr = await apiOk(doctor, 'POST', `${base}/nutrition-requests`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(doctor, 'PUT', `/api/nutrition-requests/${String(nr.nutritionRequestId)}/draft`, { ...own(v), expectedRevision: nr.revision, purpose: '架空の目的', requestedGuidance: '', cautions: '' })
}

/** 医師で、準備した受付の診察画面を開く。 */
async function examOf(browser: Browser, name: string, prepare: (doctor: Page, v: Visit) => Promise<void>) {
  const clerk = await staffPage(browser, 'dev-clerk')
  const { page, close } = await staffPage(browser, 'dev-doctor')
  const visit = await prepareVisit(clerk.page, name, '1958-03-14', uniqueKana(9))
  await clerk.close()
  await startExamination(page, visit)
  await prepare(page, visit)
  await openExam(page, visit)
  return { page, visit, close }
}
const pane = (page: Page) => orders(page).getByRole('tabpanel')
const tab = (page: Page, name: RegExp) => orders(page).getByRole('tab', { name })
/** 押すボタン。処方は下書きが2件あるので、面の下にある2件目。 */
const confirmButton = (page: Page) => pane(page).getByRole('button', { name: confirmName }).last()

/** 次の読み（GET）を1つ止める。release で放す（status を渡せば、その失敗で返す）。 */
async function holdRead(page: Page, path: string) {
  let release: (status?: number) => void = () => undefined
  let arrived: () => void = () => undefined
  const waiting = new Promise<number | undefined>((resolve) => (release = resolve))
  const caught = new Promise<void>((resolve) => (arrived = resolve))
  let used = false
  await page.route((url) => url.pathname === path, async (route) => {
    if (used || route.request().method() !== 'GET') return route.fallback()
    used = true
    arrived()
    const status = await waiting
    return status === undefined ? route.fallback() : route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ status }) })
  })
  return { caught, release }
}
const firstLineHidden = (notice: Locator) => unseen(notice, '確定へ進んでいません。')

/**
 * button：知らせと同時に、押すボタンがどこまで見えるか。
 * - part：1366×660 の処方・検査の面は約118px で、知らせ（72px）と、折れて2行になったボタン（48px）が両方は入らない。知らせを優先し、ボタンは半分以上見える。
 * - none：1920×1080 の処方のボタンは、確定を押す前から面の右端の外にある（薬の表が列より広い。#1322 より前からの配置）。ここでは知らせだけを見る。
 */
const sizes = [
  { width: 1366, height: 660, button: { 処方: 'part', 検査の指示: 'part', 栄養指導の依頼: 'whole' }, says: '押すボタンは、処方・検査は半分以上、依頼は全部' },
  { width: 1366, height: 768, button: { 処方: 'whole', 検査の指示: 'whole', 栄養指導の依頼: 'whole' }, says: '押すボタンも全部' },
  { width: 1920, height: 1080, button: { 処方: 'none', 検査の指示: 'whole', 栄養指導の依頼: 'whole' }, says: '検査・依頼は押すボタンも全部（処方のボタンは見ていない）' },
] as const
for (const size of sizes) {
  test(`HZ-191・UI-6-2 ${size.width}×${size.height}：待つ間に別のタブへ移って戻ると、「確定へ進んでいません」の全文が見える（${size.says}）。処方が2件なら、押した2件目のカードの中に出る`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const { page, visit, close } = await examOf(browser, '架空 春子', prepareDrafts)
    await page.setViewportSize({ width: size.width, height: size.height })
    for (const k of kinds) {
      await tab(page, k.tab).click()
      const read = await holdRead(page, `/api/encounters/${visit.encounterId}/${k.list}`)
      await confirmButton(page).click()
      await read.caught
      await tab(page, /^次回の目安/).click()
      read.release()
      // 面に戻ると一覧を読み直す。先に戻ると確定の前の読みが古いものとして捨てられ、別の知らせになるので、終わってから戻る
      await expect(orders(page).getByText(held), k.name).toHaveCount(kinds.indexOf(k) + 1)
      await tab(page, k.tab).click()
      const notice = pane(page).getByText(held)
      await expect(notice, k.name).toHaveCount(1)
      await layoutSettled(page)
      expect.soft(await unseen(pane(page), held), `${k.name}：知らせの全文`).toBeNull()
      if (size.button[k.name] === 'whole') expect.soft(await hiddenBecause(confirmButton(page)), `${k.name}：押すボタン`).toBeNull()
      if (size.button[k.name] === 'part') await expect.soft(confirmButton(page), `${k.name}：押すボタン`).toBeInViewport({ ratio: 0.5 })
      if (k.name === '処方') await expect(pane(page).getByRole('article', { name: '処方2', exact: true }).getByText(held)).toHaveCount(1)
      await expect(page.getByRole('dialog')).toHaveCount(0)
    }
    await close()
  })
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`HZ-191・UI-6-9 ${size.width}×${size.height}：「診察終了」から戻した氏名の長い患者（面が低い）で、離れる前の確かめから残っても、「確定へ進んでいません」の行が読める`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const { page, visit, close } = await examOf(browser, '架空 長名前春子左衛門尉子', async (doctor, v) => {
      await revertWithAddenda(doctor, v, false)
      await prepareDrafts(doctor, v)
    })
    await page.setViewportSize(size)
    await page.locator('article.addendum-draft').getByRole('textbox', { name: /^O（/ }).fill('保存していない架空の所見')
    for (const k of kinds) {
      await tab(page, k.tab).click()
      const read = await holdRead(page, `/api/encounters/${visit.encounterId}/${k.list}`)
      await confirmButton(page).click()
      await read.caught
      await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
      const prompt = page.getByRole('dialog', { name: '画面を移る前に確かめてください' })
      await expect(prompt).toBeVisible()
      read.release()
      await expect(pane(page).getByText(held), k.name).toHaveCount(1)
      await prompt.getByRole('button', { name: 'この画面に残る' }).click()
      await layoutSettled(page)
      expect.soft(await firstLineHidden(pane(page)), `${k.name}：知らせの初めの文`).toBeNull()
      await expect(page.getByRole('dialog')).toHaveCount(0)
    }
    await close()
  })
}

test('HZ-185：追記を確定した後の読み直しが失敗し、保存していない別の追記の訂正が消えた。離れる前の確かめは「保存できました」と書かず、「失われます」のまま', async ({ browser, page: timer }) => {
  await sameDay(timer, 180_000)
  const { page, visit, close } = await examOf(browser, '架空 春子', (doctor, v) => revertWithAddenda(doctor, v, true))
  const drafts = page.locator('article.addendum-draft')
  await expect(drafts).toHaveCount(2)
  await drafts.getByRole('button', { name: '確定へ進む', exact: true }).click()
  const read = await holdRead(page, `/api/encounters/${visit.encounterId}/records`)
  await page.getByRole('dialog', { name: '追記を確定する' }).getByRole('button', { name: '確定する' }).click()
  await read.caught
  await expect(drafts).toHaveCount(1)
  await drafts.getByRole('textbox', { name: /^O（/ }).fill('保存していない架空の所見')
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const prompt = page.getByRole('dialog', { name: '画面を移る前に確かめてください' })
  await expect(prompt).toContainText('失われます')
  read.release(500)
  await expect(page.getByText(/この受付の診察画面を開けませんでした/)).toBeVisible()
  await expect(drafts).toHaveCount(0)
  await expect(prompt).toContainText('失われます')
  await expect(prompt).not.toContainText('保存できました')
  await expect(prompt.getByRole('button', { name: '入力を捨てて移る' })).toBeVisible()
  const saved = JSON.stringify(await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`))
  expect(saved).not.toContain('保存していない架空の所見')
  await close()
})
