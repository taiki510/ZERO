// #1407（HZ-108・UI-6-2）：レセコンの受付を照らし合わせる画面（L2）で断られたとき、断りの理由の全文と、その下の2つのボタンが同時に見える（【画面の設計】#1407 の5節の表の 10）。
// 1〜7 は receipt-match-refused.e2e.ts と src/billing/receiptMatchRefused.acceptance.test.tsx、8・9 は src/billing/receiptMatchRefused.test.tsx。
// 患者は本物のサーバーに作る（帯2が最も高くなる患者：長い氏名・カナ、同じ読み、薬のアレルギー、同一人物の疑い3人）。レセコンの受付の一覧・設定・作る口と結び付ける口の答えは、
// 画面を開いた後に別の職員が受付を作った順番を決まった形で起こすため、ブラウザの中で応答だけを差し替える（形と符号は ReceiptVisitOperations.cs・EncounterCreation.cs の今の形）。架空のデータだけを使う。
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { addAllergy, api, apiOk, button, main, nav, prepareVisit, staffPage, suffix, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { hiddenBecause } from './support/visible.ts'

const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const birthDate = '1958-03-14'

async function register(page: Page, name: string, nameKana: string, birth: string): Promise<string> {
  const body = { name, nameKana, birthDate: birth, sex: 'female', postalCode: null, address: null, phone: null }
  let r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (r.status === 409) {
    const candidatePatientIds = (r.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(r.status, '架空の患者の登録').toBe(201)
  return String(r.json.patientId)
}

/** 帯2が最も高くなる患者。 */
async function prepareTallest(page: Page): Promise<Visit> {
  const kana = `${uniqueKana(5)}ナガイナマエノタロウザエモンノスケ`
  const v = await prepareVisit(page, '試験　長い名前の太郎左衛門之助輔', birthDate, kana)
  await register(page, v.name, kana, '1958-03-15')
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const otherPatientId = await register(page, name, uniqueKana(), `1960-01-0${i + 1}`)
    await apiOk(page, 'POST', `/api/patients/${v.patientId}/identity-links`, { otherPatientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
  }
  return v
}

/** 要素の箱（枠を含む）が、画面と、送れる区画の見える範囲の中に全部入っているか。 */
const boxHidden = (target: Locator) =>
  target.evaluate((el) => {
    const r = el.getBoundingClientRect()
    let top = 0
    let bottom = window.innerHeight
    for (let n = el.parentElement; n !== null && n !== document.documentElement; n = n.parentElement) {
      if (getComputedStyle(n).overflowY === 'visible') continue
      top = Math.max(top, n.getBoundingClientRect().top)
      bottom = Math.min(bottom, n.getBoundingClientRect().bottom)
    }
    return r.top >= top - 1 && r.bottom <= bottom + 1 ? null : `上${Math.round(r.top)} 下${Math.round(r.bottom)}、見える範囲 上${Math.round(top)} 下${Math.round(bottom)}`
  })

test('#1407・HZ-108・UI-6-2：1366×660 と 1366×768、帯2が最も高い患者で、［ZERO の受付を作る］が「同じ日の受付がある」（結び付けなし・結び付けあり）で断られたとき、断りの理由の全文と2つのボタンが同時に見える。続けて結び付けの答えがなかったときも、その知らせの全文と2つのボタンが同時に見える', async ({ page, browser }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareTallest(page)
  const doctor = await staffPage(browser, 'dev-doctor')
  await addAllergy(doctor.page, v)
  await doctor.close()

  const number = `RS${suffix()}`
  const day = today()
  let linked = false
  await page.route('**/api/billing/settings', (route) => route.fulfill({ json: { receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 } }))
  await page.route('**/api/billing/receipt-visits?*', (route) =>
    route.fulfill({
      json: {
        date: day,
        items: [
          {
            externalVisitRef: `ref-1407-${number}`,
            externalPatientNumber: number,
            serviceDate: day,
            receiptDepartmentCode: '01',
            receiptPhysicianCode: 'D0001',
            visitTime: '09:10',
            receiptIdentity: { nameKana: v.kana, birthDate },
            receiptDepartment: { code: '01', departmentId: 'dep-1407', name: '糖尿病内科' },
            receiptPhysician: { code: 'D0001', staffId: null, displayName: null },
            zeroPatient: { patientId: v.patientId, patientNumber: String(Number(v.number)), name: v.name, nameKana: v.kana, birthDate, hasSameKana: true, hasActiveIdentityLink: true },
            zeroEncounters: [],
            identityMatch: 'match',
            linkedEncounterId: null,
            linkedToOtherPatient: false,
          },
        ],
      },
    }),
  )
  await page.route('**/api/billing/receipt-visits/encounters', (route) =>
    route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({ type: 'urn:zero:problem:same-day-encounter-exists', title: 'x', status: 409, existingEncounter: { encounterId: v.encounterId, acceptedAt: `${day}T00:05:00Z` }, existingEncounterLinked: linked } satisfies Json),
    }),
  )
  await page.route('**/api/encounters/*/receipt-visit-link', (route) => route.abort('connectionfailed'))
  await page.reload()

  /** フォーカスのある知らせと、段の2つのボタンが、すべて見えている。 */
  const expectTogether = async (when: string, reason: RegExp, second: string) => {
    const area = main(page).getByRole('region', { name: '同じ日・同じ診療科の受付' })
    const notice = area.locator('[tabindex="-1"]').filter({ hasText: reason })
    await expect(notice, `${when}：フォーカスが断りの理由にない`).toBeFocused()
    await layoutSettled(page)
    for (const [name, target] of [['断りの理由', notice], ['［やめる］', button(area, 'やめる')], [`［${second}］`, button(area, second)]] as const) {
      expect.soft(await hiddenBecause(target), `${when}：${name}の文の全部が見えない`).toBeNull()
      expect.soft(await boxHidden(target), `${when}：${name}の枠の全部が見えない`).toBeNull()
    }
  }

  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    await page.setViewportSize(size)
    for (linked of [false, true]) {
      const when = `${size.width}×${size.height}・${linked ? '結び付けあり（5.2）' : '結び付けなし（5.1）'}`
      await button(nav(page), 'レセコンの受付').click()
      await main(page).getByRole('row').filter({ hasText: number }).click()
      await button(main(page), '照らし合わせる').click()
      await main(page).getByRole('checkbox', { name: /同じ人であることを、上の表で確かめました/ }).check()
      await main(page).getByLabel('担当医*').selectOption({ label: '架空 医師' })
      await main(page).getByRole('radio', { name: '再診' }).check()
      await main(page).getByRole('checkbox', { name: /同一人物の疑いの印があります/ }).check()
      // 本日の予約を読み終える前に押すと、画面は「どの予約で受け付けるかを選んでください」と出して何も送らない（作るボタンは読み込み中も押せる。#1580）
      await expect(main(page).getByText('本日の予約を読み込んでいます…')).toBeHidden()
      // 帯2のアレルギーが読み込み中のうちに押すと、位置を合わせた後に印が長くなって帯が1段高くなり、2つのボタンが下へ押し出される。帯2が最も高くなってから押す
      await expect(page.getByRole('button', { name: /^アレルギー：あり（薬）/ })).toBeVisible()
      await button(main(page), 'ZERO の受付を作る').click()
      if (linked) {
        await expectTogether(when, /レセコンの別の受付に結び付いています/, '患者の画面で受付を作る')
        if (size.height === 768) await snap(page, 'refused-linked')
        continue
      }
      await expectTogether(when, /本日すでに同じ診療科の ZERO の受付があります/, '09:05 の受付に結び付ける')
      if (size.height === 768) await snap(page, 'refused-unlinked')
      // キーボードの押しは、間をあけずに受ける（Tab 2回）
      await page.keyboard.press('Tab')
      await page.keyboard.press('Tab')
      await expect(button(main(page), '09:05 の受付に結び付ける')).toBeFocused()
      await page.keyboard.press('Enter')
      await expectTogether(`${when}・結び付けの答えがない`, /結び付けられたかどうか確かめられませんでした/, '結び付けられたか確かめる')
    }
  }
})
