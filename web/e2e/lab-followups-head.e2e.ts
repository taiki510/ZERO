// #1415 の PR A の、結果への対応（LF2）の見出しの行と指示の並びの通し試験（実装者の試験。PR #1574 のレビューの直し）。受入テストは lab-frame.e2e.ts。
// - 臨床安全 S1・画面 U1・動作確認 M1：見出しの行の段数が、選んだ指示の種類・状態・［指示を取り下げる］の有無で変わると、下の指示の並びが上下に動き、2度押しの2回目が別の指示に当たる（HZ-570）
// - 画面 U2：開いた指示が5件以上あると、5件目からが並びの下に隠れる。送っても動かない所に件数を出す（HZ-574）
// 確かめないこと：スクロールバーが幅を取る場合（ヘッドレスの Chromium は描かない）、見ている間に別の職員が結び付けを取り消したとき（状態の文が長くなり、見出しの行が伸びうる）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-followups-head
import type { Page } from '@playwright/test'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { apiOk, button, daysAgo, importLab, main, nav, openPatient, prepareVisit, sameDay, staffPage, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

const birthDate = '1958-03-14'
const orders = (page: Page) => main(page).getByRole('navigation', { name: '指示の並び' })
const order = (page: Page, memoOrName: string | RegExp) => orders(page).getByRole('button', { name: memoOrName })
const current = (page: Page) => orders(page).locator('[aria-current="true"]')
const title = (page: Page) => main(page).getByRole('heading', { level: 1, name: /^結果への対応/ })

type Kind = 'explain_at_visit' | 'phone' | 'visit_guidance'
/** 医師として、患者の n 番目の報告（新しい順）を確認し、kinds の指示を出す。指示の ID を、kinds の順に返す。 */
async function instruct(doctor: Page, v: Visit, n: number, kinds: Kind[]): Promise<string[]> {
  const reports = (await apiOk(doctor, 'GET', `/api/patients/${v.patientId}/lab-results`)).reports as { reportId: string; collectedOn: string }[]
  const { reportId } = reports.toSorted((a, b) => b.collectedOn.localeCompare(a.collectedOn))[n]!
  const resultIds = ((await apiOk(doctor, 'GET', `/api/lab-reports/${reportId}`)).items as { resultId: string }[]).map((x) => x.resultId)
  const { reviewId } = await apiOk(doctor, 'POST', `/api/lab-reports/${reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: v.patientId, linkNo: 1, resultIds })
  const known = (await apiOk(doctor, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]
  const made: string[] = []
  for (const code of kinds) {
    const kind = known.find((k) => k.code === code)
    expect(kind, `開発の種に種類 ${code} がない`).toBeDefined()
    const r = await apiOk(doctor, 'POST', `/api/lab-reports/${reportId}/follow-ups`, {
      requestId: crypto.randomUUID(), patientId: v.patientId, linkNo: 1, reviewId, resultIds, kindId: kind!.kindId, memo: `架空のメモ ${code}`, encounterId: null, completeAtVisit: false, occurredAt: null, note: null,
    })
    made.push(String(r.followUpId))
  }
  return made
}
const attempt = (doctor: Page, v: Visit, followUpId: string) =>
  apiOk(doctor, 'POST', `/api/lab-followups/${followUpId}/actions`, {
    requestId: crypto.randomUUID(), patientId: v.patientId, entryKind: 'attempt', occurredAt: new Date().toISOString(), method: 'phone', result: 'not_reached', note: null, encounterId: null, retractsActionId: null,
  })
const withdraw = (doctor: Page, v: Visit, followUpId: string) => apiOk(doctor, 'POST', `/api/lab-followups/${followUpId}/withdrawal`, { requestId: crypto.randomUUID(), patientId: v.patientId, reason: '架空の理由' })

async function openFollowUps(page: Page, v: Visit): Promise<void> {
  await openPatient(page, v)
  await button(nav(page), '結果への対応').click()
  await expect(current(page)).toHaveCount(1)
  await expect(main(page).getByText(/^電話番号：/)).toBeVisible()
}

/** 詳細の読み（指示1つの GET）の答え方。open：遅らせない、数：その ms だけ遅らせる、hold：放すまで止める、fail：500。 */
type Answer = 'open' | 'hold' | 'fail' | number
async function detailAnswers(page: Page, v: Visit) {
  const state: { how: Answer; free: () => void } = { how: 'open', free: () => undefined }
  await page.route(new RegExp(`/api/patients/${v.patientId}/lab-followups/[^/?]+(\\?.*)?$`), async (route) => {
    const how = state.how
    if (how === 'fail') return route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'about:blank', title: '試験の失敗', status: 500 }) })
    if (how === 'hold') await new Promise<void>((r) => (state.free = r))
    if (typeof how === 'number') await new Promise((r) => setTimeout(r, how))
    await route.continue()
  })
  return state
}

/** 指示の並びの上端と、［対応待ちの一覧に戻る］の上端。 */
async function places(page: Page): Promise<string> {
  const [list, back] = [await orders(page).boundingBox(), await button(main(page), '対応待ちの一覧に戻る').boundingBox()]
  expect([list, back], '指示の並びか［対応待ちの一覧に戻る］が画面にない').not.toContain(null)
  return `指示の並び ${Math.round(list!.y)}・戻る ${Math.round(back!.y)}`
}

test('#1415・HZ-570・UI-5-6（結果への対応。医師）：種類と状態の違う3つの指示（対応待ち・連絡がつかず残す・取り下げ）のどれを選んでも、読み込み中・失敗でも、指示の並びと［対応待ちの一覧に戻る］の上端が動かない（1366×660・1366×768・1920×1080）。1366×660 で、応答を遅らせないときも 400ms 遅らせたときも、150ms の間隔で2度押しすると、最初に押した指示が開く。氏名は空白を含めて12字と16字。8〜20字のどれでも、選び直しで並びが動かない（1366×660）', async ({ page, browser }) => {
  await sameDay(page, 420_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const p = doctor.page
  const names = { explain: /^受診時に説明\s対応待ち/, phone: /^電話で連絡\s連絡がつかず残す/, guide: /^受診の案内\s取り下げ/ }
  const all = Object.values(names)
  let last: Visit | null = null

  for (const name of ['試験　架空長名前の太郎子', '試験　長い名前の太郎左衛門之助輔']) {
    const v = await prepareVisit(clerk.page, name, birthDate, uniqueKana())
    last = v
    await importLab(admin.page, clerk.page, v, birthDate, daysAgo(3))
    const [, phone, guide] = await instruct(p, v, 0, ['explain_at_visit', 'phone', 'visit_guidance'])
    await attempt(p, v, phone!)
    await withdraw(p, v, guide!)
    const detail = await detailAnswers(p, v)
    await openFollowUps(p, v)
    await button(orders(p), '閉じたものを表示').click()

    for (const size of [{ width: 1920, height: 1080 }, { width: 1366, height: 768 }, { width: 1366, height: 660 }]) {
      const at = `氏名${name.length}字・${size.width}×${size.height}`
      await test.step(`${at}：並びの位置`, async () => {
        await resizeAndSettle(p, size)
        const first = await places(p)
        for (const [i, target] of all.entries()) {
          await order(p, target).click()
          await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
          await layoutSettled(p)
          expect.soft(await places(p), `${at}：${target.source} を選んだ後`).toBe(first)
          const next = order(p, all[(i + 1) % all.length]!)
          detail.how = 'hold'
          await next.click()
          await expect(main(p).getByText('結果への対応を読み込んでいます…')).toBeVisible()
          await layoutSettled(p)
          expect.soft(await places(p), `${at}：${target.source} の次の指示を読み込む間`).toBe(first)
          detail.how = 'fail'
          await order(p, target).click()
          await expect(button(main(p), '読み直す')).toBeVisible()
          await layoutSettled(p)
          expect.soft(await places(p), `${at}：${target.source} を読めなかったとき`).toBe(first)
          detail.how = 'open'
          detail.free()
          await button(main(p), '読み直す').click()
          await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
        }
      })
    }

    for (const how of ['open', 400] as const) {
      await test.step(`氏名${name.length}字・1366×660：2度押し（応答 ${how === 'open' ? '遅らせない' : `${how}ms 遅らせる`}）`, async () => {
        for (const from of all)
          for (const to of all.filter((x) => x !== from)) {
            detail.how = 'open'
            await order(p, from).click()
            await expect(current(p)).toHaveText(from)
            await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
            await layoutSettled(p)
            detail.how = how
            const b = (await order(p, to).boundingBox())!
            const [x, y] = [b.x + b.width / 2, b.y + b.height / 2]
            await p.mouse.click(x, y)
            await p.waitForTimeout(150)
            await p.mouse.click(x, y)
            await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
            const what = `氏名${name.length}字：${from.source} を見ている間に ${to.source} を2度押しした後`
            await expect.soft(title(p), `${what}、結果への対応の画面のまま`).toBeVisible()
            await expect.soft(current(p), `${what}に選ばれている指示`).toHaveText(to)
            await expect.soft(main(p).getByText(/^架空のメモ /), `${what}に出ている指示のメモ`).toHaveText(`架空のメモ ${to === names.explain ? 'explain_at_visit' : to === names.phone ? 'phone' : 'visit_guidance'}`)
          }
      })
    }
  }

  // 折れるかどうかの境目の氏名でも動かない：氏名だけを、応答の中で差し替える
  await test.step('氏名8〜20字・1366×660', async () => {
    const v = last!
    let shown = ''
    await p.route(new RegExp(`/api/patients/${v.patientId}\\?`), async (route) => {
      const response = await route.fetch()
      await route.fulfill({ response, json: { ...((await response.json()) as Json), name: shown } })
    })
    for (let n = 8; n <= 20; n++) {
      shown = `試験　${'架空川之助太郎左衛門尉長名前之丞輔子介'.slice(0, n - 3)}`
      await openFollowUps(p, v)
      await expect(title(p)).toContainText(shown)
      await button(orders(p), '閉じたものを表示').click()
      const seen = new Set<string>()
      for (const target of all) {
        await order(p, target).click()
        await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
        await layoutSettled(p)
        seen.add(await places(p))
      }
      expect.soft([...seen], `氏名${n}字：選んだ指示で位置が変わった`).toHaveLength(1)
    }
  })
  for (const s of [admin, clerk, doctor]) await s.close()
})

test('#1415・HZ-570（結果への対応。医師）：開いた指示が4件・5件の患者で、1件目を画面から取り下げ、指示の並びを下まで送ってから、開いている最後の指示を150ms の間隔で2度押しすると、押した指示が開く。取り下げた指示の行は消えず、並びの送りの位置と行の順も変わらない（1366×660・1920×1080）', async ({ page, browser }) => {
  await sameDay(page, 300_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const p = doctor.page
  for (const count of [4, 5])
    for (const size of [{ width: 1366, height: 660 }, { width: 1920, height: 1080 }]) {
      const at = `指示${count}件・${size.width}×${size.height}`
      await test.step(at, async () => {
        const v = await prepareVisit(clerk.page, '試験　花子', birthDate, uniqueKana())
        for (const d of [3, 10]) await importLab(admin.page, clerk.page, v, birthDate, daysAgo(d))
        await instruct(p, v, 0, count === 5 ? ['explain_at_visit', 'phone', 'visit_guidance'] : ['phone', 'visit_guidance'])
        await instruct(p, v, 1, ['phone', 'visit_guidance'])
        await resizeAndSettle(p, size)
        await openFollowUps(p, v)
        const rows = orders(p).getByRole('listitem')
        await expect(rows).toHaveCount(count)
        await rows.first().getByRole('button').click()
        await button(main(p), '指示を取り下げる').click()
        const dialog = p.getByRole('dialog', { name: '指示を取り下げる' })
        await dialog.getByRole('textbox', { name: /取り下げる理由/ }).fill('架空の理由')
        await dialog.getByRole('button', { name: '取り下げる', exact: true }).click()
        await expect(dialog).toHaveCount(0)
        // 取り下げた指示は、選ばれたまま、開いている指示の後ろへ移る
        await expect(rows.nth(count - 1)).toContainText(/取り下げ/)
        await expect(current(p)).toContainText(/取り下げ/)

        const last = rows.nth(count - 2)
        await last.hover()
        await p.mouse.wheel(0, 500)
        await layoutSettled(p)
        const scrolled = () => orders(p).locator('ul').evaluate((ul) => ul.parentElement!.scrollTop)
        const [top, texts] = [await scrolled(), await rows.allTextContents()]
        expect(top, `${at}：場面：並びが下まで送られていない`).toBeGreaterThan(0)
        const b = (await last.getByRole('button').boundingBox())!
        const [x, y] = [b.x + b.width / 2, b.y + b.height / 2]
        await p.mouse.click(x, y)
        await p.waitForTimeout(150)
        await p.mouse.click(x, y)
        await expect(main(p).getByText(/^電話番号：/)).toBeVisible()
        await layoutSettled(p)
        const selected = await rows.evaluateAll((all) => all.findIndex((li) => li.querySelector('[aria-current="true"]') !== null))
        expect.soft(selected + 1, `${at}：上から${count - 1}番目の指示を2度押しした後に開いている指示（上から）`).toBe(count - 1)
        expect.soft(await scrolled(), `${at}：指示を選んだ後の並びの送りの位置`).toBe(top)
        expect.soft(await rows.allTextContents(), `${at}：指示を選んだ後の並びの行`).toEqual(texts)
      })
    }
  for (const s of [admin, clerk, doctor]) await s.close()
})

test('#1415・HZ-574（結果への対応。医師）：開いた指示が5件の患者で、1366×660・1366×768・1920×1080 のどれでも、5件目が並びの下に隠れている間も「開いている指示 5件」が見え、Tab で5件目へ移ると5件目が見え、件数も残る。1件を取り下げると4件になる', async ({ page, browser }) => {
  await sameDay(page, 240_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const p = doctor.page
  const v = await prepareVisit(clerk.page, '試験　花子', birthDate, uniqueKana())
  for (const d of [3, 10]) await importLab(admin.page, clerk.page, v, birthDate, daysAgo(d))
  const [id] = await instruct(p, v, 0, ['explain_at_visit', 'phone', 'visit_guidance'])
  await instruct(p, v, 1, ['phone', 'visit_guidance'])

  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    const at = `${size.width}×${size.height}`
    await test.step(at, async () => {
      await resizeAndSettle(p, size)
      await openFollowUps(p, v)
      await layoutSettled(p)
      const items = orders(p).getByRole('button')
      await expect(items).toHaveCount(5)
      const count = orders(p).getByText('開いている指示 5件', { exact: true })
      expect(await hiddenBecause(items.nth(4)), `${at}：場面：5件目が隠れていない`).not.toBeNull()
      await expectSeen([[`${at}：件数（送る前）`, count]])
      await items.first().focus()
      for (let i = 1; i < 5; i++) await p.keyboard.press('Tab')
      await expect(items.nth(4)).toBeFocused()
      await layoutSettled(p)
      expect(await hiddenBecause(items.first()), `${at}：場面：並びが送られていない`).not.toBeNull()
      await expectSeen([[`${at}：Tab で移った5件目`, items.nth(4)], [`${at}：件数（送った後）`, count]])
    })
  }
  await withdraw(p, v, id!)
  await openFollowUps(p, v)
  await expect(orders(p).getByText('開いている指示 4件', { exact: true })).toBeVisible()
  for (const s of [admin, clerk, doctor]) await s.close()
})
