// PR #872（#819。リスクA）の臨床安全のレビューの必須 S1・S2 の直しを、本物のブラウザで確かめる通し試験。
// 受付一覧は 1366 の幅で横にはみ出す（16px の10列。UW-6-6 で一覧の区画の中の横のスクロールを許す）。はみ出すのは右の列からなので、
// 状態の列（受付の状態のラベル、注意の印、本日の検査あり）が「横に送る前」の位置で区画の外に出ると、看護師・医事職員が見落とす
// （HZ-501：本日の検査に気づかずに診察が進む。HZ-146：資格確認：確認できなかった・要対応：記録はすべて取消を見ずに進める。UI-4-3：取消のラベル）。
// そこで状態の列を右の端に留め、2段目の印を印の単位で折り返した（S1）。
// ただし右の端に留めた列は、区画が狭くなると（狭い画面・ブラウザの拡大・縦のスクロールバー）、患者を見分ける列（患者ID・氏名と取り違えの印・
// カナ・生年月日・性別）を覆い、同じ読みの2人を見分けられなくなる（HZ-010）。そこで、状態の列を留めるのは、患者を見分ける列と状態の列が
// 両方入る幅のときだけにした（S2。共通部品の表 Table の keepClear）。入らない幅では状態の列を留めず、横に送って見る。
// 氏名・カナの長い患者が1人いるだけで、1366×768 の 100% でも両方は入らなくなるので（画面の確認の必須 M1）、留めるのをやめる前に、
// 状態の列を狭める形（印の幅を15字分にし、資格確認と保険の印も印の単位で折り返す。Table の data-sticky-end-fit="compact"）で測り直す。
// この試験は、印の多い日（markedDay。氏名・カナが短い）と、患者を見分ける列が最も押し出されやすい日（longNameDay。氏名10字・カナ13字の
// 同じ読みの2人と同一人物の疑いの印、カナ12字の患者）の両方で、
//   - S1・M1：1366×768・1366×660・1920×1080（100%・スクロールバーなし）の横に送る前の位置で、すべての行の状態のラベルと印が区画の中に見え、
//     患者を見分ける列も覆われない。1366 の幅では、生年月日・性別の列と状態の列の間に、縦のスクロールバー（約17px）より大きい余りがある
//   - S2・M2：1366×768 で縦のスクロールバーが出たときも状態の列を留める（longNameDay では狭める形で）。氏名・カナの長い日の 1093×614 で縦のスクロールバーが出たときは留めない
//     （1280×720・1242×698・氏名の短い日の 1093×614 は、データによって留める・留めないが変わる。どちらでも患者を見分ける列は覆わない）
//   - S2：縦のスクロールバーが幅を取る場合（区画の右と下にスクロールバーと同じ幅の枠を足して、見える幅を狭める）と、
//     1366 の 110%・125% の拡大に当たる 1242×698・1093×614、1280×720 で、患者を見分ける列のますの文字が、左の端・真ん中・右の端の
//     どの点でも覆われていない。状態の列を留めているときはすべての印が見え、留めていないときは見出しの行の件数が見える
//   - 横に送る前の位置・生年月日・性別の列が左に留めた列のすぐ右に来るまで送った位置・（留めないとき）状態の列の右の端まで送った位置・
//     右の端まで送った位置で確かめる（右の端では、生年月日・性別の列は左に留めた列の下に入る。左に留めるのは患者ID・氏名・カナ。UW-6-6）
// ことを確かめる。会計連携の列は、#1310 で「生年月日・性別」の列のすぐ右に移し、1366 の幅でも横に送る前の位置で読める（reception-billing-column.e2e.ts が確かめる）。
// 列は #1310 の画面の設計の D 案：受付と待ち、生年月日（年齢）と性別を、それぞれ1列・2段にまとめた。氏名とカナは2列のまま。
// 受付一覧の中身は、ブラウザの中で GET /api/encounters の応答だけを差し替える（reception-frame.e2e.ts と同じ形。応答は visit-flow.md 7.1節の今の形）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e reception-first-view
import { expect, test } from './support/test.ts'
import { type Json, markedDay, longNameDay, longKanaDay, serveList, table, bodyRows, openReception, scrollbarPx, takeScrollbarSpace, columnIndex, listArea, positionNames, scrollAcross, expectBillingRead, expectBillingHiddenAtMost, expectRowsSeen, statusPinned, birthToStatusGap, statusFit } from './support/receptionList.ts'

/**
 * 次回の目安の印（#539。next-visit-guide.md 14.4）のある日：longNameDay の診察の後の行すべてに、予約なし（注意の形）・予約あり・
 * 年の付くいちばん長い文・未記録・次回の検査ありを混ぜた日。
 */
function guideDay(): Json[] {
  const guide = (targetDate: string): Json => ({ guideId: 'g872', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate, hasMemo: true })
  const appointment = (serviceDate: string): Json => ({ appointmentId: 'a872', serviceDate, startTime: '10:00', kind: 'nutrition_guidance', status: 'booked' })
  const far = String(new Date().getUTCFullYear() + 2)
  const near = new Date(Date.now() + 28 * 86_400_000).toISOString().slice(0, 10)
  const kinds: Json[] = [
    { nextVisitGuide: guide(near), nextVisitLabCount: 1, nextAppointment: null },
    { nextVisitGuide: guide(near), nextVisitLabCount: 0, nextAppointment: appointment(near) },
    { nextVisitGuide: guide(`${far}-01-09`), nextVisitLabCount: 1, nextAppointment: appointment(`${far}-01-10`) },
    { nextVisitGuide: null, nextVisitLabCount: 0, nextAppointment: null },
  ]
  const rows = longNameDay()
  for (const i of [9, 10, 11, 12]) Object.assign(rows[i] as Json, { status: 'examination_finished' })
  rows.filter((r) => ['examination_finished', 'awaiting_billing', 'settled'].includes(String(r.status))).forEach((r, i) => Object.assign(r, kinds[i % kinds.length]))
  return rows
}

/**
 * 処方の訂正・取消の印（#1071 PC-V9。prescriptions-ui.md 14.11）のある日：患者を見分ける列が最も押し出されやすい日（longNameDay）の、
 * 氏名・カナの長い行と印のいちばん多い行に「処方の訂正中」を、氏名・カナの長いもう1行に「処方はすべて取消」を足した日。
 */
function correctionDay(): Json[] {
  const rows = longNameDay()
  for (const i of [3, 10, 12]) Object.assign(rows[i] as Json, { status: 'examination_finished', prescriptionCorrectionInProgress: true })
  Object.assign(rows[11] as Json, { status: 'examination_finished', prescriptionsAllCancelled: true })
  return rows
}

/** 試験に流す日。名前は試験の名前に入れ、どのデータで確かめたかを読めるようにする。 */
const days = [
  { name: '印の多い日（氏名・カナの短い患者だけ）', items: markedDay },
  { name: '氏名10字・カナ12〜13字の同じ読みの2人と同一人物の疑いの印のある日', items: longNameDay },
  { name: '診察の後の行に次回の目安の印があり、氏名・カナの長い患者もいる日（#539）', items: guideDay },
  { name: '氏名・カナの長い行と印のいちばん多い行に、処方の訂正中・処方はすべて取消の印がある日（#1071 PC-V9）', items: correctionDay },
] as const

const s1Sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
  { width: 1920, height: 1080 },
] as const
for (const [day, size] of days.flatMap((d) => s1Sizes.map((s) => [d, s] as const))) {
  test(`PR #872 S1・M1・HZ-146・HZ-501・UI-4-3：${day.name}に、${size.width}×${size.height}（100%・スクロールバーなし）の横に送る前の位置で、すべての行の状態のラベルと注意の印・本日の検査ありが一覧の区画の中に見え、患者を見分ける列も隠れない`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveList(page, day.items())
    await openReception(page)
    if (day.items === correctionDay) {
      // 印が状態の列に出ていること（出ていない画面を測って通ったことにしない）。見え方は expectRowsSeen が印ごとに確かめる
      const marks = (text: string) => table(page).locator('tbody [data-mark]').filter({ hasText: text })
      await expect(marks('処方の訂正中')).toHaveCount(3)
      await expect(marks('処方はすべて取消')).toHaveCount(1)
    }

    const start = await listArea(page)
    expect(start.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
    expect(await statusPinned(page), `${size.width}×${size.height} で状態の列を右の端に留めていない`).toBe(true)
    await expectRowsSeen(page, `${size.width}×${size.height}`, { birth: true, status: true })

    // S2 の直すこと2：1366 の幅でも、生年月日・性別の列と状態の列の間に、縦のスクロールバー（約17px）より大きい余りがある
    // （氏名・カナの長い日は、状態の列を狭める形で留めたうえでの余り。M1）
    const gap = await birthToStatusGap(page)
    test.info().annotations.push({ type: '生年月日・性別と状態の列の間', description: `${size.width}×${size.height}：${Math.round(gap.statusLeft - gap.birthRight)}px（状態の列の形：${await statusFit(page)}）` })
    expect(gap.statusLeft - gap.birthRight, `${size.width}×${size.height}：生年月日・性別の列と状態の列の間が ${scrollbarPx}px 以下`).toBeGreaterThan(scrollbarPx)

    // 会計連携は、どの大きさでも、横に送る前の位置で全行が全部読める（#1310）
    test.info().annotations.push({ type: '横に送る前の位置', description: `${size.width}×${size.height}：一覧の区画の幅 ${start.clientWidth}px・表の幅 ${start.scrollWidth}px` })
    await expectBillingRead(page, `${size.width}×${size.height}（${positionNames.start}）`)
    // 会計連携の要対応は、見出しの行の件数でも知らせる
    await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()

    // 横に送っても、状態の列と患者を見分ける列は見えたまま（右の端では状態の列は本来の位置に戻る。会計連携は、左に留めた列に最初の1字の半分（8px）まで隠れてよい）
    if (start.scrollWidth > start.clientWidth) {
      await scrollAcross(page, 'birth')
      await expectRowsSeen(page, `${size.width}×${size.height}（${positionNames.birth}）`, { birth: true, status: true })
      await scrollAcross(page, 'end')
      await expectRowsSeen(page, `${size.width}×${size.height}（${positionNames.end}）`, { birth: false, status: true })
      const hidden = await expectBillingHiddenAtMost(page, `${size.width}×${size.height}（${positionNames.end}）`, 8)
      test.info().annotations.push({ type: positionNames.end, description: `${size.width}×${size.height}：会計連携の文字が左に留めた列に隠れる幅は最大 ${hidden.toFixed(1)}px` })
    }
  })
}

// S2：区画が 1366×768 の 100% より狭いとき。pinned は、状態の列を留めることを求める大きさ（1366×768 で縦のスクロールバーが出たとき。S2 の直すこと2）と、
// 留めないことを求める大きさと日（氏名・カナの長い日の 1093×614：患者を見分ける列と状態の列が入らない。部品の守りが働くこと）。null はどちらでもよく、どちらでも患者を見分ける列は覆わない。
// 印の多い日（markedDay）の 1093×614 は、#1310 で受付と待ち、生年月日と性別をそれぞれ1列にまとめて幅が空き、狭める形で留まるようになったので null にした
// （スクロールバーなしは PM の記録、スクロールバー 17px は画面の設計の相談への答え2）。留めると印が4段の行は一覧の見える高さを超えるので、縦に送って確かめる（expectRowsSeen）。
// 氏名・カナの長い日（longNameDay）は、1366×768 でスクロールバーが出たとき（状態の列を狭める形で留めることを求める。M1・M2）と、
// 1280×720 でスクロールバーが出たとき（狭める形でも入らず、留めない幅）と、1093×614 で流す。
for (const c of [
  { width: 1366, height: 768, scrollbar: true, pinned: true, day: days[0], note: '1366×768 で行が多く縦のスクロールバーが出た' },
  { width: 1366, height: 768, scrollbar: true, pinned: true, day: days[1], note: '1366×768 で行が多く縦のスクロールバーが出た' },
  { width: 1280, height: 720, scrollbar: false, pinned: null, day: days[0], note: '1280×720 の画面' },
  { width: 1280, height: 720, scrollbar: true, pinned: null, day: days[0], note: '1280×720 の画面で縦のスクロールバーが出た' },
  { width: 1280, height: 720, scrollbar: true, pinned: null, day: days[1], note: '1280×720 の画面で縦のスクロールバーが出た' },
  { width: 1242, height: 698, scrollbar: true, pinned: null, day: days[0], note: '1366×768 を 110% に拡大し、縦のスクロールバーが出た' },
  { width: 1093, height: 614, scrollbar: false, pinned: null, day: days[0], note: '1366×768 を 125% に拡大した' },
  { width: 1093, height: 614, scrollbar: true, pinned: null, day: days[0], note: '1366×768 を 125% に拡大し、縦のスクロールバーが出た' },
  { width: 1093, height: 614, scrollbar: true, pinned: false, day: days[1], note: '1366×768 を 125% に拡大し、縦のスクロールバーが出た' },
] as const) {
  test(`PR #872 S2・M2・HZ-010・HZ-146・HZ-501：${c.day.name}に、${c.note}（${c.width}×${c.height}${c.scrollbar ? '、スクロールバー 17px' : ''}）とき、患者ID・氏名と取り違えの印・カナ・生年月日・性別のますの文字を状態の列が覆わない。${c.pinned === true ? '状態の列を右の端に留め、印がすべて見える' : c.pinned === false ? '状態の列は留めず、横に送って見え、見出しの行の件数が出る' : '状態の列は留めれば印がすべて見え、留めなければ横に送って見え、見出しの行の件数が出る'}`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveList(page, c.day.items())
    await openReception(page)
    if (c.scrollbar) await takeScrollbarSpace(page)

    const start = await listArea(page)
    expect(start.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
    const pinned = await statusPinned(page)
    const gap = await birthToStatusGap(page)
    test.info().annotations.push({
      type: '状態の列',
      description: `${c.day.name}・${c.note}：区画の見える幅 ${start.clientWidth}px・表の幅 ${start.scrollWidth}px。状態の列を${pinned ? `右の端に留めた（形：${await statusFit(page)}）` : '留めない'}（生年月日・性別の右の端から状態の列の左の端まで ${Math.round(gap.statusLeft - gap.birthRight)}px）`,
    })
    if (c.pinned !== null) expect(pinned, `${c.note}：状態の列を${c.pinned ? '留めていない' : '留めている'}`).toBe(c.pinned)
    if (pinned) expect(gap.statusLeft - gap.birthRight, `${c.note}：状態の列を留めたのに、生年月日・性別の列に重なる`).toBeGreaterThanOrEqual(0)

    // 横に送る前の位置：患者を見分ける列（生年月日・性別を含む）が覆われない。状態の列を留めていればその印もすべて見える
    await expectRowsSeen(page, `${c.note}（${positionNames.start}）`, { birth: true, status: pinned })
    if (!pinned) {
      // 留めないときも、本日の検査あり・会計連携の要対応は見出しの行の件数で分かる（状態の列は横に送って見る）
      await expect(page.getByTestId('lab-due-total')).toHaveText(/本日の検査あり：\d+件/)
      await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()
    }
    // 生年月日・性別の列が左に留めた列のすぐ右に来る位置：生年月日・性別を含む患者を見分ける列のすべてが、覆われずに見える位置がある
    await scrollAcross(page, 'birth')
    await expectRowsSeen(page, `${c.note}（${positionNames.birth}）`, { birth: true, status: pinned })
    // 状態の列の右の端まで送った位置：左に留めた列（患者ID・氏名・カナ）は見えたまま、状態の列のすべての印が見える（留めない幅でも、送れば見える）
    await scrollAcross(page, 'status')
    await expectRowsSeen(page, `${c.note}（${positionNames.status}）`, { birth: false, status: true })
    // 右の端まで送った位置：左に留めた列（患者ID・氏名・カナ）は見えたまま（状態の列を留めていれば、その印もすべて見える）
    await scrollAcross(page, 'end')
    await expectRowsSeen(page, `${c.note}（${positionNames.end}）`, { birth: false, status: pinned })
  })
}

// #965（通し点検 #957 の A-1。体験の設計 V-05 の P-1〜P-3）：カナ22字の患者がいる日に、状態の列を留めたとき、
// 同じ行の患者ID・氏名・カナ・生年月日・性別のますのどれとも重ならない。カナは省略せずに折り返す。
// 留まっていない幅では、見出しの行に「状態の列は右にあります（横に送ると見えます）」が出る。
for (const c of [
  { width: 1366, height: 768, scrollbar: false },
  { width: 1366, height: 768, scrollbar: true },
  { width: 1366, height: 660, scrollbar: false },
  { width: 1920, height: 1080, scrollbar: false },
] as const) {
  test(`#965 V-05 P-1・P-2：カナ22字・氏名10字・同じ読みの印と同一人物の疑いの印のある日（${c.width}×${c.height}${c.scrollbar ? '、スクロールバー 17px' : ''}）に、状態の列を留めたとき、全行の患者ID・氏名・カナ・生年月日・性別のますが状態のますと重ならず、カナは省略されない`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    const items = longKanaDay()
    await serveList(page, items)
    await openReception(page)
    if (c.scrollbar) await takeScrollbarSpace(page)
    const pinned = await statusPinned(page)
    expect(pinned, `${c.width}×${c.height}：状態の列が留まらない（形：${await statusFit(page)}）`).toBe(true)
    const names = ['患者ID', '氏名', 'カナ', '生年月日・性別'] as const
    const idx: Record<string, number> = {}
    for (const n of names) idx[n] = await columnIndex(page, n)
    const status = await columnIndex(page, '状態')
    const count = await bodyRows(page).count()
    expect(count).toBe(items.length)
    for (let i = 0; i < count; i++) {
      const r = bodyRows(page).nth(i)
      const statusBox = await r.locator('td').nth(status).boundingBox()
      expect(statusBox, `行 ${i + 1} の状態のますがない`).not.toBeNull()
      for (const n of names) {
        const box = await r.locator('td').nth(idx[n] as number).boundingBox()
        expect(box, `行 ${i + 1} の「${n}」のますがない`).not.toBeNull()
        expect((box?.x ?? 0) + (box?.width ?? 0), `行 ${i + 1} の「${n}」のますの右端が状態のますに重なる`).toBeLessThanOrEqual((statusBox?.x ?? 0) + 0.5)
      }
      // P-2：カナの全字が読め（省略記号・字落ちなし）、ますの中に収まる
      const kana = r.locator('td').nth(idx['カナ'] as number)
      await expect(kana).toHaveText(String((items[i] as Json).nameKana))
      const fits = await kana.evaluate((td) => {
        const span = td.firstElementChild as HTMLElement
        return span.scrollWidth <= span.clientWidth + 1 && getComputedStyle(span).textOverflow !== 'ellipsis'
      })
      expect(fits, `行 ${i + 1} のカナが切れている`).toBe(true)
    }
  })
}

// P-3：状態の列が留まっていない幅（1093×614、縦のスクロールバー 17px）では見出しの行に文が出る。留まる幅（1366×768）では出ない。
// 1093×614 では一覧が必ず縦にあふれるので、縦のスクロールバーが出た幅で見る（スクロールバーなしは #1310 で留まるようになった。その幅は reception-billing-column が見る）。
for (const c of [
  { width: 1366, height: 768, scrollbar: false, shown: false },
  { width: 1093, height: 614, scrollbar: true, shown: true },
] as const) {
  test(`#965 V-05 P-3：カナ22字の日（${c.width}×${c.height}${c.scrollbar ? '、スクロールバー 17px' : ''}）に、見出しの行の「状態の列は右にあります（横に送ると見えます）」が${c.shown ? '出る（状態の列を留めていない）' : '出ない（状態の列を留めている）'}`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveList(page, longKanaDay())
    await openReception(page)
    if (c.scrollbar) await takeScrollbarSpace(page)
    expect(await statusPinned(page)).toBe(!c.shown)
    const note = page.getByText('状態の列は右にあります（横に送ると見えます）')
    if (c.shown) await expect(note).toBeVisible()
    else await expect(note).toHaveCount(0)
  })
}
