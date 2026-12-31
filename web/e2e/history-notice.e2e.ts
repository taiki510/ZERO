// #1415 の PR B（過去の記録 H を器に載せ替える）の、実装者の通し試験。受入テスト（history-frame.e2e.ts）が見る印刷の遅れた知らせとは別の知らせで、
// 画面の試験（jsdom）では測れない位置だけを見る。架空の患者を API で作り、読み直しの応答だけを失敗に替える。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e history-notice
import type { Locator } from '@playwright/test'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { addEncounter, button, main, nav, openPatient, physicianRecord, prepareVisit, recordBody, sameDay, staffPage, uniqueKana, type Soap } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

const lines = (what: string, n: number) => Array.from({ length: n }, (_, i) => `${what}の${i + 1}行目`).join('\n')
const long = (who: string): Soap => ({ subjective: lines(`${who}の訴え`, 20), objective: `${who}の所見`, assessment: `${who}の評価`, plan: `${who}の計画` })

test('#1415・UI-4-7：別の記録の追記の下書きを破棄した後の読み直しに失敗しても、一覧を下へ送った所の追記の欄に戻って書いている間も、知らせ（下の一覧がいつ時点か）と［もう一度読み直す］が全部見える。知らせが消えても、欄の画面の位置と入力は変わらない（1366×660）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const older = await prepareVisit(clerk.page, '架空 知らせ花子', '1958-03-14', uniqueKana())
  const newer = { ...older, encounterId: await addEncounter(clerk.page, older.patientId, true) }
  await clerk.close()
  const { page: m, close } = await staffPage(browser, 'dev-doctor')
  await physicianRecord(m, older, long('前の診察'))
  await physicianRecord(m, newer, long('後の診察'))
  await resizeAndSettle(m, { width: 1366, height: 660 })
  await openPatient(m, older)
  await button(nav(m), /^過去の記録/).click()
  const card = (text: string) => main(m).getByRole('list', { name: /診療の日時の新しい順/ }).getByRole('article').filter({ hasText: text }).first()

  // 下の記録にも追記の下書きを作っておき（後で破棄する）、上の記録に追記を書き始める
  await button(card('前の診察の計画'), '追記する').click()
  await expect(card('前の診察の計画').getByRole('textbox', { name: /^S（患者の訴え）/ })).toBeFocused()
  await button(card('後の診察の計画'), '追記する').click()
  const field = card('後の診察の計画').getByRole('textbox', { name: /^S（患者の訴え）/ })
  await expect(field).toBeFocused()
  await field.fill('保存していない電話の内容')

  // 下の記録の追記の下書きを破棄した後の読み直しが失敗する。その後、上の追記の欄に戻って書き続ける
  const history = new RegExp(`/api/record-history/${older.patientId}(\\?|$)`)
  await m.route(history, (route) => route.fulfill({ status: 500, contentType: 'application/json', body: '{}' }))
  await button(card('前の診察の計画'), '追記の下書きを破棄する').click()
  const dialog = m.getByRole('dialog')
  await dialog.getByLabel(/^破棄の理由/).fill('架空の理由')
  await button(dialog, '破棄する').click()
  await expect(dialog).toHaveCount(0)
  const notice = main(m).getByText(/過去の記録を読み直せませんでした。下の一覧は .+ 時点のものです。/)
  await expect(notice).toBeVisible()
  await field.click()
  await field.press('End')
  await m.keyboard.type('の続き')
  await layoutSettled(m)
  expect(await hiddenBecause(main(m).getByText(/後の診察の訴えの1行目/)), '場面：一覧を下へ送っていない').not.toBeNull()
  const again = button(main(m), 'もう一度読み直す')
  await expectSeen([['読み直しの失敗の知らせ', notice], ['［もう一度読み直す］', again], ['書いている追記の欄', field]])
  const top = async () => (await field.boundingBox())!.y
  const before = await top()

  await m.unroute(history)
  await again.click()
  await expect(notice).toHaveCount(0)
  await layoutSettled(m)
  expect(Math.abs((await top()) - before), '知らせが消えて、書いている欄が動いた').toBeLessThanOrEqual(1)
  await expect(field).toHaveValue('保存していない電話の内容の続き')
  await close()
})

test('#1415・VD-5-16：絞り込みの欄を変えて「まだ一覧に当てていません」の知らせが出ても消えても、［絞り込む］と欄は動かない。一覧を欄が知らせに重ならないだけ（20px）送った所でも同じ（1366×660・1366×768・1920×1080）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 知らせ太郎', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page: m, close } = await staffPage(browser, 'dev-doctor')
  await physicianRecord(m, v, { ...long('診察'), objective: lines('診察の所見', 40) })
  await openPatient(m, v)
  await button(nav(m), /^過去の記録/).click()
  const apply = button(main(m), '絞り込む')
  const voided = main(m).getByRole('checkbox', { name: '取消を表示' })
  const notice = main(m).getByText(/欄の条件は、まだ一覧に当てていません。/)
  await expect(apply).toBeVisible()
  const pane = main(m).getByRole('region', { name: '絞り込みの欄と記録の一覧' })
  const places = async () => [(await apply.boundingBox())!.y, (await voided.boundingBox())!.y]
  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    await resizeAndSettle(m, size)
    for (const scroll of [0, 20]) {
      const when = `${size.width}×${size.height}、${scroll}px 送った所`
      await pane.evaluate((el, y) => (el.scrollTop = y), scroll)
      await layoutSettled(m)
      const before = await places()
      await voided.click()
      await expect(notice).toBeVisible()
      await layoutSettled(m)
      for (const [i, y] of (await places()).entries()) expect(Math.abs(y - before[i]!), `${when}：知らせが出て動いた`).toBeLessThanOrEqual(1)
      await voided.click()
      await expect(notice).toHaveCount(0)
      await layoutSettled(m)
      for (const [i, y] of (await places()).entries()) expect(Math.abs(y - before[i]!), `${when}：知らせが消えて動いた`).toBeLessThanOrEqual(1)
    }
  }
  await close()
})

test('#1415・コードR1：期間が逆の知らせと「まだ一覧に当てていません」（1366 の幅では2行）が、［絞り込みをやめる］や［絞り込む］を押して消えても、押したボタンは動かず、同じ所の2回目の押しで先頭の予診の訂正・取消の窓が開かない。空けた所は、一覧を送って画面の外に出たらなくなる（1366×660・1366×768・1920×1080）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 知らせ次郎', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page: m, close } = await staffPage(browser, 'dev-doctor')
  await physicianRecord(m, v, { ...long('診察'), objective: lines('診察の所見', 60) })
  await recordBody(m, v, { body_height: '158.2', body_weight: '58.4' })
  const apply = button(main(m), '絞り込む')
  const clear = button(main(m), '絞り込みをやめる')
  const reversed = main(m).getByText('期間の終わりは、始まりと同じかそれより後の日にしてください。')
  const pending = main(m).getByText(/欄の条件は、まだ一覧に当てていません。/)
  const list = main(m).getByRole('list', { name: /診療の日時の新しい順/ })
  const pane = main(m).getByRole('region', { name: '絞り込みの欄と記録の一覧' })
  const topOf = async (target: Locator) => (await target.boundingBox())!.y
  const days = async (from: string, to: string) => {
    await main(m).getByLabel('診療の日（から）').fill(from)
    await main(m).getByLabel('診療の日（まで）').fill(to)
    await main(m).getByLabel('診療の日（まで）').press('Tab')
  }
  /** 開き直して、先頭が自分の予診（［取消にする］がある）であることを確かめる。 */
  const open = async () => {
    await openPatient(m, v)
    await button(nav(m), /^過去の記録/).click()
    await expect(button(list.getByRole('listitem').first(), '取消にする')).toBeVisible()
    await layoutSettled(m)
  }
  /** ボタンの中の1点（上からの割合）を押し、知らせが消えて一覧が出た後に、同じ点をもう一度押す。 */
  const pressTwice = async (target: Locator, at: number, when: string) => {
    const box = (await target.boundingBox())!
    const point = [box.x + box.width / 2, box.y + box.height * at] as const
    await m.mouse.click(...point)
    await expect(reversed).toHaveCount(0)
    await expect(pending).toHaveCount(0)
    await expect(button(list.getByRole('listitem').first(), '取消にする')).toBeVisible()
    await layoutSettled(m)
    expect(Math.abs((await topOf(target)) - box.y), `${when}：押したボタンが動いた`).toBeLessThanOrEqual(1)
    await m.mouse.click(...point)
    await layoutSettled(m)
    await expect(m.getByRole('dialog'), `${when}：2回目の押しで窓が開いた`).toHaveCount(0)
  }
  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    await resizeAndSettle(m, size)
    const where = `${size.width}×${size.height}`

    // 条件を4つとも当ててから、期間を逆にして当てようとし、［絞り込みをやめる］
    await open()
    const start = await topOf(clear)
    await main(m).getByLabel('職種').selectOption({ label: '医師' })
    await main(m).getByLabel('記録の種類').selectOption({ label: '予診' })
    await main(m).getByRole('checkbox', { name: '取消を表示' }).check()
    await days('2020-01-01', '2030-01-01')
    await apply.click()
    await expect(pending).toHaveCount(0)
    await days('2030-01-01', '2020-01-01')
    await apply.click()
    await expect(reversed).toBeVisible()
    await layoutSettled(m)
    const lineCount = await pending.evaluate((el) => new Set(Array.from((() => { const r = document.createRange(); r.selectNodeContents(el); return r.getClientRects() })(), (r) => Math.round(r.top))).size)
    if (size.width === 1366) expect(lineCount, `場面（${where}）：まだ当てていない知らせが2行でない`).toBe(2)
    await pressTwice(clear, 0.5, `${where}、［絞り込みをやめる］`)

    // 空けた所が画面の外に出るまで送る：送った分だけ動き（空けた所がなくなっても、見えている中身は跳ばない）、戻すと開いたときの位置
    const before = await topOf(clear)
    expect(before - start, `場面（${where}）：空けた所がない`).toBeGreaterThan(40)
    await pane.hover()
    await m.mouse.wheel(0, 300)
    await expect.poll(async () => Math.round(before - 300 - (await topOf(clear))), `${where}：送った分と違うだけ動いた`).toBe(0)
    await expect.poll(() => pane.evaluate((el) => el.style.getPropertyValue('--pane-held')), `${where}：空けた所が残った`).toBe('0px')
    await layoutSettled(m)
    expect(Math.abs(before - 300 - (await topOf(clear))), `${where}：空けた所がなくなって、見えている中身が動いた`).toBeLessThanOrEqual(1)
    await pane.evaluate((el) => (el.scrollTop = 0))
    await layoutSettled(m)
    expect(Math.abs((await topOf(clear)) - start), `${where}：開いたときの位置に戻らない`).toBeLessThanOrEqual(1)

    // 期間を逆にして当てようとし、日付を消してから［絞り込む］。下の端でも押す
    for (const at of [0.5, 0.95]) {
      await open()
      await days('2030-01-01', '2020-01-01')
      await apply.click()
      await expect(reversed).toBeVisible()
      await days('', '')
      await expect(pending).toHaveCount(0)
      await layoutSettled(m)
      await pressTwice(apply, at, `${where}、日付を消した後の［絞り込む］（上から${at * 100}%）`)
    }
  }
  await close()
})
