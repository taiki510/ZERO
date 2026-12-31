// #1415 の PR B（過去の記録 H を器に載せ替える）の、実装者の通し試験。受入テスト（history-frame.e2e.ts）が見る印刷の遅れた知らせとは別の知らせで、
// 画面の試験（jsdom）では測れない位置だけを見る。架空の患者を API で作る。読み直しの応答だけを止めて、失敗に替える。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e history-notice
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { addEncounter, button, main, nav, openPatient, physicianRecord, prepareVisit, sameDay, staffPage, uniqueKana, type Soap } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

const lines = (what: string, n: number) => Array.from({ length: n }, (_, i) => `${what}の${i + 1}行目`).join('\n')
const long = (who: string): Soap => ({ subjective: lines(`${who}の訴え`, 20), objective: `${who}の所見`, assessment: `${who}の評価`, plan: `${who}の計画` })

test('#1415・UI-4-7：一覧を下へ送って追記を書いている間に、読み直しの失敗の知らせ（下の一覧がいつ時点か）が出ると、送らなくても全部見え、書いている欄はフォーカスも画面の位置も変わらない。［もう一度読み直す］で知らせが消えても、欄の位置と入力は変わらない（1366×660）', async ({ browser, page }) => {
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

  // 上の記録に追記を書き始める
  await button(card('後の診察の計画'), '追記する').click()
  const field = card('後の診察の計画').getByRole('textbox', { name: /^S（患者の訴え）/ })
  await expect(field).toBeFocused()
  await field.fill('保存していない電話の内容')

  // 下の記録の追記で起きた読み直しを止めておき、その間に上の追記の欄へ戻って書き続ける
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  const history = new RegExp(`/api/record-history/${older.patientId}(\\?|$)`)
  await m.route(history, async (route) => {
    await gate
    await route.fulfill({ status: 500, contentType: 'application/json', body: '{}' })
  })
  await button(card('前の診察の計画'), '追記する').click()
  await expect(main(m).getByText('過去の記録を読み直しています…')).toBeVisible()
  await field.click()
  await field.press('End')
  await layoutSettled(m)
  expect(await hiddenBecause(main(m).getByText(/後の診察の訴えの1行目/)), '場面：一覧を下へ送っていない').not.toBeNull()
  const top = async () => (await field.boundingBox())!.y
  const before = await top()

  release()
  const notice = main(m).getByText(/過去の記録を読み直せませんでした。下の一覧は .+ 時点のものです。/)
  await expect(notice).toBeVisible()
  await layoutSettled(m)
  const again = button(main(m), 'もう一度読み直す')
  await expectSeen([['読み直しの失敗の知らせ', notice], ['［もう一度読み直す］', again], ['書いている追記の欄', field]])
  await expect(field).toBeFocused()
  expect(Math.abs((await top()) - before), '知らせが出て、書いている欄が動いた').toBeLessThanOrEqual(1)
  await m.keyboard.type('の続き')
  await expect(field).toHaveValue('保存していない電話の内容の続き')

  await m.unroute(history)
  await again.click()
  await expect(notice).toHaveCount(0)
  await layoutSettled(m)
  expect(Math.abs((await top()) - before), '知らせが消えて、書いている欄が動いた').toBeLessThanOrEqual(1)
  await expect(field).toHaveValue('保存していない電話の内容の続き')
  await close()
})
