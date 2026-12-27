// #1126 の実装で足した通し試験：文の長さで幅や位置が崩れた3か所（書き始める前の帯、訂正の理由の欄、版の並びの「表示中」。docs/specs/nutrition-records.md 15.4・15.7・15.9）。
// 受入テスト（nutrition-records-layout.e2e.ts の V-40〜V-45）は、この3か所を見ていなかった。架空の患者だけを使う。
// 撮影集（scripts/dev-app.sh album --grep 狭くなった）では、3つの画面を撮る。
// 2つめの試験は、画面の確認 U9（「依頼なし」の注意が、長い依頼の下に隠れる）の直しを守る。
import { snap } from './support/album.ts'
import { resizeAndSettle } from './support/layout.ts'
import { expect, test } from './support/test.ts'
import {
  acceptedRequest, apiOk, button, card, correctedRecord, finalizedRecord, finalizeRequest, hiddenBecause, main, openByNav, openFromUnread, own, prepareLongPatient, readRecord, sameDay, short, soap, staffPage, startExamination, wordsSeen,
} from './support/nutrition.ts'

const sizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
] as const
/** 見本（design/mocks/ng.css の .ng-reason）の幅 20em。 */
const MOCK_REASON_WIDTH = 320

test('狭くなった所の直し：書き始める前の帯は、依頼の目的が1000字でも1段で、依頼を選んでもボタンが動かない。訂正の理由の欄が見本の幅より狭くならず、記録を読む画面の版の並びで、訂正の理由が長くても「表示中」と［第N版を見る］が1行で出る', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  const m = doctor.page
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  await startExamination(m, v)
  const r = await acceptedRequest(m, d, v, short('架空'))

  // 書き始める前の帯：目的が上限（1000字）の依頼を選んでも、帯が伸びて受付・依頼の行を押し出したり、ボタンが動いたりしない
  const purpose = `${'間食を減らす相談。'.repeat(120)}`.slice(0, 1000)
  await acceptedRequest(m, d, v, { ...short('長い依頼'), purpose })
  await openByNav(d, v)
  const start = button(d, '栄養指導の記録を書き始める')
  const pick = main(d).getByRole('radio', { name: /^間食を減らす相談。/ })
  const without = main(d).getByRole('radio', { name: /^依頼なし/ })
  /** 帯（ボタンの親）とボタンの位置。帯の中の文（依頼の要約）が見えているか。 */
  const band = () =>
    start.evaluate((el) => {
      const foot = el.parentElement!
      const { left, top } = el.getBoundingClientRect()
      return { left: Math.round(left), top: Math.round(top), height: Math.round(foot.getBoundingClientRect().height), button: Math.round(el.getBoundingClientRect().height), words: foot.innerText, over: foot.scrollWidth - foot.clientWidth }
    })
  for (const size of [{ width: 1366, height: 660 }, ...sizes]) {
    const at = `${size.width}×${size.height}：`
    await resizeAndSettle(d, size)
    await without.check()
    const none = await band()
    expect.soft(none.words, `${at}「依頼なし」を選んだことが帯に出ない`).toContain('依頼なし')
    await pick.check()
    const chosen = await band()
    expect.soft(chosen.words, `${at}選んだ依頼が帯に出ない`).toContain('間食を減らす相談。')
    expect.soft(chosen.height, `${at}帯が1段でない（ボタンの高さ ${chosen.button}）`).toBeLessThan(chosen.button * 2)
    expect.soft({ left: chosen.left, top: chosen.top, height: chosen.height }, `${at}依頼を選び直すと、ボタンか帯が動く`).toEqual({ left: none.left, top: none.top, height: none.height })
    expect.soft(chosen.over, `${at}帯が横にはみ出す幅`).toBeLessThanOrEqual(0)
    expect.soft(await hiddenBecause(start), `${at}［栄養指導の記録を書き始める］の全部が見えない`).toBeNull()
  }
  await snap(d, 'start-long-purpose')

  const first = await finalizedRecord(d, v, r.id, soap('初め'))
  await readRecord(m, v, first)
  await correctedRecord(d, v, first, soap('第二版'))

  // 訂正の理由の欄：理由は画面から書いて確定する
  await openByNav(d, v)
  await button(card(d, '第二版の計画'), '訂正する').click()
  const reason = d.getByRole('textbox', { name: /訂正の理由/ })
  await expect(reason).toBeVisible()
  // 40em の欄に1行で収まる37字
  const words = '外食の回数の書き誤り。夕方の間食の時刻も、持参した記録で直した架空の理由。'
  await reason.fill(words)
  for (const size of sizes) {
    await resizeAndSettle(d, size)
    const box = (await reason.boundingBox())!
    expect.soft(box.width, `${size.width}×${size.height}：訂正の理由の欄の幅`).toBeGreaterThanOrEqual(MOCK_REASON_WIDTH)
    expect.soft(await hiddenBecause(reason), `${size.width}×${size.height}：訂正の理由の欄の全部が見えない`).toBeNull()
    expect.soft(await reason.evaluate((el) => el.scrollWidth - el.clientWidth), `${size.width}×${size.height}：書いた理由（${words.length}字）が欄からはみ出す幅`).toBeLessThanOrEqual(0)
  }
  await snap(d, 'correction-reason')
  // 版の並びには、上限に近い長さの理由（切れ目のない英数字を含む）を出す
  const long = `${words.repeat(4)}${'A1'.repeat(60)}理由の終わり`
  await reason.fill(long)
  await button(d, '内容を確かめて訂正を確定する').click()
  const dialog = d.getByRole('dialog')
  await button(dialog, /確定する$/).click()
  await expect(dialog).toHaveCount(0)
  await dietitian.close()

  // 版の並び：第3版を表示中。第2版・第1版はボタン
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await m.setViewportSize(size)
    await openFromUnread(m, v)
    const side = main(m).getByRole('region', { name: '依頼と版' })
    const showing = side.getByText('表示中', { exact: true })
    await expect(showing).toBeVisible()
    for (const [name, target] of [['「表示中」', showing], ['［第1版を見る］', button(side, '第1版を見る')], ['［第2版を見る］', button(side, '第2版を見る')]] as const) {
      const lines = await target.evaluate((el) => {
        const range = document.createRange()
        range.selectNodeContents(el)
        return new Set([...range.getClientRects()].map((x) => Math.round(x.top))).size
      })
      expect.soft(lines, `${at}${name}の行数`).toBe(1)
    }
    expect.soft(await hiddenBecause(showing), `${at}「表示中」の全部が見えない`).toBeNull()
    expect.soft(await side.evaluate((el) => el.scrollWidth - el.clientWidth), `${at}左の面が横にはみ出す幅`).toBeLessThanOrEqual(0)
    const pad = main(m).getByRole('region', { name: '記録', exact: true })
    expect.soft(await pad.evaluate((el) => el.scrollWidth - el.clientWidth), `${at}右の札が横にはみ出す幅`).toBeLessThanOrEqual(0)
    expect.soft(await wordsSeen(side, '理由の終わり', true), `${at}長い理由の終わりまで読める`).toBe(true)
  }
  await snap(m, 'reading-versions')
  await doctor.close()
})

test('HZ-532 依頼の目的が1000字でも、「依頼なし」を選んだ直後に、引き受けた・まだ引き受けていない・取消された依頼の注意が3つとも画面の中に見え、帯に件数が出る。フォーカスは「依頼なし」に残り、続けて押しても別の操作に当たらない', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  const m = doctor.page
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  await startExamination(m, v)
  await acceptedRequest(m, d, v, { ...short('長い依頼'), purpose: '間食を減らす相談。'.repeat(120).slice(0, 1000) })
  await finalizeRequest(m, v, short('待っている依頼'))
  const gone = await finalizeRequest(m, v, short('取消した依頼'))
  await apiOk(m, 'POST', `/api/nutrition-requests/${gone.id}/cancel`, { requestId: crypto.randomUUID(), ...own(v), expectedVersionId: gone.versionId, cause: 'other', reason: '架空の理由' })
  await doctor.close()

  await openByNav(d, v)
  const start = button(d, '栄養指導の記録を書き始める')
  const pick = main(d).getByRole('radio', { name: /^間食を減らす相談。/ })
  const without = main(d).getByRole('radio', { name: /^依頼なし/ })
  const notices = [
    ['引き受けた依頼', 'この患者には、引き受けた依頼が 1件あります。その依頼の指導なら、依頼を選んでください。'],
    ['まだ引き受けていない依頼', 'この患者には、まだ引き受けていない依頼が 1件あります。その依頼の指導なら、先に依頼を引き受けてください。'],
    ['取消された依頼', 'この患者の依頼が 1件、取消されています。取消された依頼の内容で指導していないか確かめてください。'],
  ] as const
  for (const size of [{ width: 1366, height: 660 }, ...sizes]) {
    const at = `${size.width}×${size.height}：`
    await resizeAndSettle(d, size)
    await pick.check()
    // 人が「依頼なし」の行まで送って押す形にする：行が面のいちばん下に見えている所から押す（下に出る注意が、最も隠れやすい）
    await without.evaluate((el) => el.closest('label')!.scrollIntoView({ block: 'end' }))
    const box = (await without.boundingBox())!
    const point = { x: box.x + box.width / 2, y: box.y + box.height / 2 }
    await d.mouse.click(point.x, point.y)
    await expect(without).toBeChecked()
    for (const [name, words] of notices) {
      const notice = main(d).getByRole('status').filter({ hasText: words })
      await expect(notice, `${at}「${name}」の注意`).toHaveCount(1)
      await expect.poll(() => hiddenBecause(notice), { message: `${at}「${name}」の注意の全部が見えない`, timeout: 5_000 }).toBeNull()
    }
    expect.soft(await hiddenBecause(button(d, '栄養指導の一覧を開く')), `${at}［栄養指導の一覧を開く］の全部が見えない`).toBeNull()
    expect.soft(await hiddenBecause(without), `${at}選んだ「依頼なし」が見えない`).toBeNull()
    await expect(without, `${at}フォーカスが「依頼なし」から動いた`).toBeFocused()
    // 帯は、面を送っても見えている。件数が「…」で切れない
    const chosen = d.getByText('依頼なし（引き受けた依頼 1件・まだ引き受けていない依頼 1件・取消された依頼 1件）', { exact: true })
    expect.soft(await hiddenBecause(chosen), `${at}帯の件数の全部が見えない`).toBeNull()
    expect.soft(await chosen.evaluate((el) => el.scrollWidth - el.clientWidth), `${at}帯の件数が切れた幅`).toBeLessThanOrEqual(0)
    expect.soft(await hiddenBecause(start), `${at}［栄養指導の記録を書き始める］の全部が見えない`).toBeNull()
    // 2回押し：面が動いた後の同じ点を押しても、一覧へ移らず、書き始めない
    await d.waitForTimeout(150)
    await d.mouse.click(point.x, point.y)
    await expect(start, `${at}続けて押すと、書き始める前の画面から移った`).toBeVisible()
    await expect(without, `${at}続けて押すと、選びが変わった`).toBeChecked()
    if (size.height === 660) await snap(d, 'start-without-request')
  }
  await dietitian.close()
})
