// #1106 の画面の通し試験（開発担当）。「診察終了」から戻した受付などで知らせが出ているときの、指示の面と記録の面の高さ。
// 設計は docs/specs/reception-list-remaining.md 14.8・14.15 の V-RL-12〜14。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-reverted-notice
import type { Browser, Locator, Page } from '@playwright/test'
import { apiOk, sameDay, staffPage, uniqueKana } from './support/nutrition.ts'
import { layoutSettled } from './support/layout.ts'
import { lines } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'

const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
]
// 見出しの行が2段に折れる長さ（18字。#821 の (3) で見出しの行が詰まり、確定した記録がある受付では13字だと1段に収まるようになった）
const longName = '架空 長名前春子左衛門尉子長名前春子'
const soapLabels = [/^S（/, /^O（/, /^A（/, /^P（/]

type Visit = { number: string; patientId: string; encounterId: string; kana: string }

async function prepareVisit(clerk: Page, name: string, kana = uniqueKana(9)): Promise<Visit> {
  const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = { name, nameKana: kana, birthDate: '1958-03-14', sex: 'female', postalCode: null, address: null, phone: null }
  const created = await apiOk(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...patient })
  const patientId = String(created.patientId)
  // 同じ読みの患者（帯の「同じ読み」の印を出す）
  await apiOk(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...patient, name: '架空 同読', birthDate: '1990-01-02' })
  const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
  })
  return { number: String(created.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId), kana }
}

const start = (doctor: Page, v: Visit) => apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })

async function revert(doctor: Page, v: Visit, fromStatus: string, toStatus: string): Promise<void> {
  const detail = await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}`)
  await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/status-reverts`, { requestId: crypto.randomUUID(), patientId: v.patientId, fromStatus, toStatus, expectedSequence: detail.statusSequence, reason: '架空の理由' })
}

/** 薬のアレルギー「あり」、処方の下書き1件（2行）、確定した記録がある受付を「診察終了」から戻した「診察中」（知らせ A）。 */
async function prepareReverted(doctor: Page, v: Visit): Promise<void> {
  await apiOk(doctor, 'POST', `/api/patients/${v.patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId: v.patientId, category: 'drug', cause: '架空の薬', symptom: '全身の発疹' })
  await start(doctor, v)
  const own = { patientId: v.patientId, encounterId: v.encounterId }
  const base = `/api/encounters/${v.encounterId}`
  const detail = await apiOk(doctor, 'GET', base)
  const record = await apiOk(doctor, 'POST', `${base}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(doctor, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '架空の計画' })
  await apiOk(doctor, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  await revert(doctor, v, 'examination_finished', 'in_examination')
  const rx = await apiOk(doctor, 'POST', `${base}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(doctor, 'PUT', `/api/prescriptions/${String(rx.prescriptionId)}/draft`, { ...own, versionNumber: rx.versionNumber, attemptNumber: rx.attemptNumber, expectedRevision: rx.revision, dispensing: 'outside', lines: await lines(doctor, '1', 2) })
}

async function openExam(page: Page, v: Visit): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
}

const orders = (page: Page) => page.getByRole('region', { name: '今回の指示' })
const record = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })

async function doctorAt(browser: Browser, size: { width: number; height: number }, prepare: (clerk: Page, doctor: Page) => Promise<Visit>) {
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const visit = await prepare(clerk.page, doctor.page)
  await clerk.close()
  await doctor.page.setViewportSize(size)
  await openExam(doctor.page, visit)
  return { page: doctor.page, visit, close: doctor.close }
}

/** 確かめる状態：見出しの行が2段に折れている（氏名の長い患者）。 */
async function expectHeadFolded(page: Page): Promise<void> {
  const head = page.getByRole('button', { name: '受付一覧に戻る' }).locator('xpath=ancestor::header[1]')
  expect(await head.evaluate((el) => el.clientHeight), '見出しの行が2段').toBeGreaterThan(55)
}

/** 知らせの全文が画面の中にあり、覆われていないこと。参照の面と記録の面の両方の上にあること。 */
async function expectNotice(page: Page, words: RegExp, at: string): Promise<void> {
  const notice = page.getByText(words)
  await expect(notice, `${at}知らせ`).toBeInViewport({ ratio: 1 })
  const box = (await notice.boundingBox())!
  const ref = (await page.getByRole('region', { name: '参照' }).boundingBox())!
  const soap = (await record(page).boundingBox())!
  expect(box.y + box.height, `${at}知らせは参照の面の上`).toBeLessThanOrEqual(ref.y)
  expect(box.y + box.height, `${at}知らせは記録の面の上`).toBeLessThanOrEqual(soap.y)
}

const tabRows = (page: Page) => orders(page).getByRole('tab').evaluateAll((tabs) => new Set(tabs.map((t) => (t as HTMLElement).offsetTop)).size)

/** タブを3段にする（検査の「本日」や依頼の「保存していない入力あり」が付いて長くなった形）。 */
// ページの CSP が <style> の差し込みを止めるので、要素に直接指定する
const threeTabRows = (page: Page) => orders(page).getByRole('tab').evaluateAll((tabs) => tabs.forEach((t) => ((t as HTMLElement).style.minWidth = '45%')))

/** 指示の面の中身の高さ（上下の余白を除く）。 */
const panelHeight = (page: Page) =>
  orders(page).getByRole('tabpanel').evaluate((el) => {
    const s = getComputedStyle(el)
    return el.clientHeight - parseFloat(s.paddingTop) - parseFloat(s.paddingBottom)
  })

/** V-RL-12・13：6つのタブ（処方・検査・病名・依頼・次回の目安・文書）のどれでも中身が 48px 以上。処方の面を開いた時点（送らない）で、帯2と同じアレルギーの文が全部読める。 */
async function expectOrdersPane(page: Page, at: string): Promise<void> {
  const tabs = orders(page).getByRole('tab')
  await expect(tabs, `${at}タブの数`).toHaveCount(6)
  for (let i = 0; i < 6; i++) {
    await tabs.nth(i).click()
    expect(await panelHeight(page), `${at}${i + 1}番目のタブの中身の高さ`).toBeGreaterThanOrEqual(48)
  }
  await tabs.first().click()
  const panel = orders(page).getByRole('tabpanel')
  const allergy = panel.getByText(/^アレルギー[：:]/)
  await expect(allergy, `${at}アレルギーの文`).toHaveText(await page.getByRole('region', { name: '開いている患者' }).getByText(/^アレルギー[：:]/).innerText())
  const seen = await allergy.evaluate((el) => {
    const area = el.closest('[role="tabpanel"]')!
    const r = el.getBoundingClientRect()
    const a = area.getBoundingClientRect()
    const on = (y: number) => el.contains(document.elementFromPoint(r.left + 8, y))
    return { scrolled: area.scrollTop, inside: r.top >= a.top && r.bottom <= a.bottom && r.bottom <= window.innerHeight, top: on(r.top + 2), bottom: on(r.bottom - 2) }
  })
  expect(seen, `${at}処方の面を送らずにアレルギーの文の全部が見える`).toEqual({ scrolled: 0, inside: true, top: true, bottom: true })
}

/** 欄の、切り取る祖先の区画の中で見えている行数。 */
const visibleLines = (field: Locator) =>
  field.evaluate((el) => {
    const s = getComputedStyle(el)
    const rect = el.getBoundingClientRect()
    let top = Math.max(rect.top, 0)
    let bottom = Math.min(rect.bottom, window.innerHeight)
    for (let p = el.parentElement; p !== null && p !== document.documentElement; p = p.parentElement) {
      if (getComputedStyle(p).overflowY === 'visible') continue
      const from = p.getBoundingClientRect().top + p.clientTop
      top = Math.max(top, from)
      bottom = Math.min(bottom, from + p.clientHeight)
    }
    return Math.max(0, bottom - top - parseFloat(s.paddingTop) - parseFloat(s.paddingBottom)) / parseFloat(s.lineHeight)
  })

/** V-RL-14：SOAP の4欄が、660 で3行・768 で4行以上見える（V-02）。 */
async function expectSoapLines(page: Page, size: { height: number }, at: string): Promise<void> {
  const min = size.height >= 768 ? 4 : 3
  for (const label of soapLabels) {
    const field = record(page).getByLabel(label)
    await expect(field, `${at}${label}`).toBeVisible()
    await expect.poll(() => visibleLines(field), { message: `${at}${label} の見えている行数` }).toBeGreaterThanOrEqual(min - 0.05)
  }
}

for (const size of sizes) {
  const at = `${size.width}×${size.height}：`

  test(`#1106 V-RL-12・13・14（知らせ A、氏名の長い患者）${at}指示の面の中身が 48px 以上でアレルギーの文が開いた時点で読め、訂正の4欄が V-02 の行数見える`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const doctor = await doctorAt(browser, size, async (clerk, d) => {
      const v = await prepareVisit(clerk, longName)
      await prepareReverted(d, v)
      return v
    })
    const d = doctor.page
    await expectHeadFolded(d)
    await expectNotice(d, /この受付は「診察終了」から戻されています/, at)
    await expectOrdersPane(d, `${at}タブ2段以上：`)
    await d.getByRole('button', { name: '訂正する' }).click()
    await expectSoapLines(d, size, `${at}訂正：`)

    await threeTabRows(d)
    expect(await tabRows(d), `${at}タブが3段`).toBe(3)
    await expectOrdersPane(d, `${at}タブ3段：`)
    await expectNotice(d, /この受付は「診察終了」から戻されています/, at)
    if (size.height >= 768) await expectSoapLines(d, size, `${at}タブ3段：`)
    else {
      // 残る限界：1366×660 でタブが3段の組は、記録の面を送れば4欄に届く
      for (const label of soapLabels) {
        const field = record(d).getByLabel(label)
        await field.scrollIntoViewIfNeeded()
        await expect(field, `${at}タブ3段で送った ${label}`).toBeInViewport({ ratio: 0.9 })
      }
    }
    await doctor.close()
  })

  test(`#1106 V-RL-12・13（知らせ A、氏名の短い患者でタブが3段）${at}指示の面の中身が 48px 以上で、アレルギーの文が開いた時点で読める`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const doctor = await doctorAt(browser, size, async (clerk, d) => {
      const v = await prepareVisit(clerk, '架空 春子')
      await prepareReverted(d, v)
      return v
    })
    await threeTabRows(doctor.page)
    expect(await tabRows(doctor.page), `${at}タブが3段`).toBe(3)
    await expectOrdersPane(doctor.page, at)
    await doctor.close()
  })

  test(`#1106 V-RL-14（知らせ A、取消して新しい記録）${at}［この受付に新しい記録を書く］の後の4欄が V-02 の行数見える`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const doctor = await doctorAt(browser, size, async (clerk, d) => {
      const v = await prepareVisit(clerk, longName)
      await prepareReverted(d, v)
      return v
    })
    const d = doctor.page
    await d.getByRole('button', { name: '取消にする' }).click()
    const dialog = d.getByRole('dialog', { name: '記録を取消にする' })
    await dialog.getByLabel(/取消の理由/).fill('架空の理由')
    await dialog.getByRole('button', { name: '取消にする' }).click()
    // 取消の後、画面は読み直しを終えてから知らせまで面を送り、フォーカスを移す。その前に次へ進むと、測る間に面が動く（#714）
    await expect(d.locator('button:focus').filter({ hasText: /^(処方の面を開く|受付一覧に戻る)$/ }), `${at}取消の後のフォーカス`).toBeVisible()
    await d.getByRole('button', { name: 'この受付に新しい記録を書く' }).click()
    await expect(record(d).getByLabel(soapLabels[0])).toBeFocused()
    await expectHeadFolded(d)
    await expectNotice(d, /この受付は「診察終了」から戻されています/, at)
    await layoutSettled(d)
    // 取消の完了の知らせの分は、記録の面の中を送る
    await record(d).getByLabel(soapLabels[0]).evaluate((el) => el.closest('[data-record-editor]')!.scrollIntoView({ block: 'start' }))
    await expectSoapLines(d, size, at)
    await doctor.close()
  })

  test(`#1106 V-RL-14（知らせ B）${at}診察中に戻してもう一度始めた受付で、知らせが読め、4欄が V-02 の行数見える`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const doctor = await doctorAt(browser, size, async (clerk, d) => {
      const v = await prepareVisit(clerk, longName)
      await start(d, v)
      await revert(d, v, 'in_examination', 'accepted')
      await start(d, v)
      return v
    })
    await expectHeadFolded(doctor.page)
    await expectNotice(doctor.page, /この受付は状態を戻したことがあります/, at)
    await expectSoapLines(doctor.page, size, at)
    await doctor.close()
  })
}
