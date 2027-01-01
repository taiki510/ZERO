// 診察画面で開く版の一覧（段V1）が、記録の面の幅に収まるか（#821 の (3)。PR #1593 の画面の必須 U1、動作確認の必須 M1。record-corrections.md 16.8）。開発担当が書いた。
//   1920×1080 では記録の面が3列の中央で、1366 より狭い。1回訂正した記録と追記の［古い版を見る］で、［この版を開く］の全体と、訂正の理由が折れずに読めることを、3つの大きさで測る。
//   toBeInViewport() は一部が見えれば通るので、面の左右の端と比べる。
// 架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-version-list
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, openExam, own, physicianRecord, prepareLongPatient, sameDay, soap, staffPage, startExamination, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

const sizes = [{ width: 1920, height: 1080 }, { width: 1366, height: 768 }, { width: 1366, height: 660 }]
const shortReason = '架空の書き誤り'
const longReason = '架空の長い理由の文。'.repeat(50)

test(`#821(3)・16.8（1920×1080・1366×768・1366×660。1回訂正した記録と、1回訂正した追記。理由は短いものと500字）：診察画面の［古い版を見る］の一覧が、記録の面から横にはみ出さず、どの版も、状態・［この版を開く］の全体が面の左右の端の中にあり、「訂正の理由」が1字ずつに折れない。第1版を開ける`, async ({ browser, page: timer }) => {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareLongPatient(clerk.page)
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await physicianRecord(page, visit, soap('元'))
  const original = ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).finalizedVersions as Json[])[0]!
  /** その記録か追記の下書きを保存して確定する。確定した版の ID を返す。 */
  const finalize = async (recordId: unknown, revision: unknown, versionNumber: number, body: Json): Promise<unknown> => {
    const at = { ...own(visit), versionNumber, attemptNumber: 1 }
    const saved = await apiOk(page, 'PUT', `/api/records/${String(recordId)}/draft`, { ...at, expectedRevision: revision, ...body })
    return (await apiOk(page, 'POST', `/api/records/${String(recordId)}/finalize`, { requestId: crypto.randomUUID(), ...at, expectedRevision: saved.revision })).versionId
  }
  const correct = async (recordId: unknown, baseVersionId: unknown, body: Json): Promise<void> => {
    const made = await apiOk(page, 'POST', `/api/records/${String(recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(visit), baseVersionId })
    await finalize(recordId, made.revision, 2, body)
  }
  const addendum = await apiOk(page, 'POST', `/api/records/${String(original.recordId)}/addenda`, { requestId: crypto.randomUUID(), ...own(visit), baseVersionId: original.versionId })
  const addendumVersion = await finalize(addendum.recordId, addendum.revision, 1, soap('追記の元'))
  await correct(addendum.recordId, addendumVersion, { ...soap('追記の直し'), correctionReason: longReason })
  await correct(original.recordId, original.versionId, { ...soap('直し'), clinicalAt: original.clinicalAt, correctionReason: shortReason })

  const pane = page.getByRole('region', { name: '記録（SOAP）' })
  for (const size of sizes) {
    await page.setViewportSize(size)
    for (const [what, opener, first, reason] of [['記録', '古い版を見る', '元の訴え', shortReason], ['追記', 'この追記の古い版を見る', '追記の元の訴え', longReason]] as const) {
      const at = `${size.width}×${size.height}・${what}`
      await openExam(page, visit)
      await button(pane, opener).click()
      const list = page.getByRole('region', { name: new RegExp(`^版の一覧：${what}（`) })
      const opens = button(list, 'この版を開く')
      await expect(opens, `${at}：版の数`).toHaveCount(2)
      await layoutSettled(page)
      // 面の、送らずに見える左右の範囲（スクロールバーを除く）
      const edge = await pane.evaluate((el) => ({ left: el.getBoundingClientRect().left + el.clientLeft, right: el.getBoundingClientRect().left + el.clientLeft + el.clientWidth, over: el.scrollWidth - el.clientWidth }))
      expect.soft(edge.over, `${at}：面の横のはみ出し`).toBeLessThanOrEqual(1)
      const inside = async (name: string, boxes: { left: number; right: number }[]) => {
        expect(boxes.length, `${at}：${name}の数`).toBeGreaterThan(0)
        for (const b of boxes) {
          expect.soft(b.left, `${at}：${name}の左の端`).toBeGreaterThanOrEqual(edge.left)
          expect.soft(b.right, `${at}：${name}の右の端`).toBeLessThanOrEqual(edge.right)
        }
      }
      const boxesOf = (els: Element[]) => els.map((el) => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right } })
      await inside('［この版を開く］', await opens.evaluateAll(boxesOf))
      await inside('版の状態', await list.locator('[data-state]').evaluateAll(boxesOf))
      // 「訂正の理由」の5字が、1行に並ぶ
      const lines = await list.getByText('訂正の理由').first().evaluate((el) => {
        const node = document.createTreeWalker(el, NodeFilter.SHOW_TEXT).nextNode()!
        const range = document.createRange()
        range.setStart(node, 0)
        range.setEnd(node, 5)
        return new Set([...range.getClientRects()].map((r) => Math.round(r.top))).size
      })
      expect.soft(lines, `${at}：「訂正の理由」の行の数`).toBe(1)
      await expect(list, `${at}：理由の全文`).toContainText(reason)
      await opens.last().click()
      await expect(list.locator('.version-content'), `${at}：第1版の中身`).toContainText(first)
      await expect(list.locator('.version-band')).toContainText('第1版')
    }
  }
  await close()
})
