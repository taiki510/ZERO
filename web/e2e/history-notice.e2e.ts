// #1415 の PR B（過去の記録 H を器に載せ替える）の、実装者の通し試験。受入テスト（history-frame.e2e.ts）が見る印刷の遅れた知らせとは別の知らせで、
// 画面の試験（jsdom）では測れない位置だけを見る。架空の患者を API で作り、読み直しの応答だけを失敗に替える。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e history-notice
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { addEncounter, button, main, nav, openPatient, physicianRecord, prepareVisit, sameDay, staffPage, uniqueKana, type Soap } from './support/nutrition.ts'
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
