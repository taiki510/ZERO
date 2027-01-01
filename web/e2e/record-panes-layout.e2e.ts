// #821 の (3)（診察画面の記録の面・確定の帯・予診・参照の面、過去の記録の追記）の、実装前の受入テスト（通し試験）。実装より先に、実装者とは別に qa が書いた。
// 正本は #821 の【画面の設計】4節と8節、その追補（「(3) の実装の前に残っていた点の決定」。下では「追補」）、2026-12-31 の申し送り。画面の試験（web/src/records/recordPanes.acceptance.test.tsx）では測れない、
// 高さ・余白・折り返し・色・見えているかと、窓を開くボタンの2度押しの後のフォーカスだけを見る。文と操作の中身は画面の試験が見る。
// 記録の確定の窓の大きさ（V-07）は、4つの注意が一緒に出る状態（追補5節）だけをここで見る。ほかの状態は、今ある通し試験を開発担当が保つ（設計の8節）。
// 失敗と「取り消された引用」は、画面に返す応答だけを替えて起こす。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-panes-layout
import type { Locator, Page } from '@playwright/test'
import { resumeOf, sideOf } from './support/draftMerge.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import {
  addEncounter, apiOk, button, field, finishAndRevert, main, nav, openExam, openPatient, orders, own, physicianDraft, physicianRecord, prepareLongPatient, prepareVisit, rowOf, sameDay, staffPage, startExamination, uniqueKana, type Json, type Soap, type Visit,
} from './support/nutrition.ts'
import { lines, prescribe } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const small = { width: 1366, height: 660 }
const laptop = { width: 1366, height: 768 }
const wide = { width: 1920, height: 1080 }
type Size = typeof small
const at = (s: Size) => `${s.width}×${s.height}`

const pane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const reference = (page: Page) => page.getByRole('region', { name: '参照', exact: true })
const finalizeButton = (page: Page) => page.locator('footer').getByRole('button', { name: '内容を確かめて確定する', exact: true })
const texts = (who: string): Soap => ({ subjective: `${who}の訴え`, objective: `${who}の所見`, assessment: `${who}の評価`, plan: `${who}の計画` })
const problem = (status: number, type: string) => ({ status, contentType: 'application/problem+json', body: JSON.stringify({ type: `urn:zero:problem:${type}`, title: 'x', status }) })
const draftUrl = '**/api/records/*/draft'

/** 看護師：標準の測定の項目で予診を1件記録する。 */
async function recordPre(nurse: Page, v: Visit, values: Record<string, number>): Promise<void> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: crypto.randomUUID(), patientId: v.patientId, measuredAt: new Date().toISOString(),
    measurements: Object.entries(values).map(([kind, value]) => {
      const item = items.find((i) => i.standardKind === kind)
      expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
      return { itemId: item!.itemId, unit: item!.unit, value, confirmOutOfRange: true }
    }),
  })
}

/** root の中の文 words（空白と要素の切れ目によらない。入力欄の中は除く）の、行の数と最初の行の上端。ちょうど1か所にあることも確かめる。 */
async function placeOf(root: Locator, words: string): Promise<{ lines: number; top: number }> {
  const found = await root.evaluate((el, target) => {
    const chars: { node: Node; offset: number }[] = []
    let all = ''
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
      if (n.parentElement?.closest('textarea, option, .visually-hidden') != null) continue
      const s = n.textContent ?? ''
      for (let offset = 0; offset < s.length; offset++) {
        if (/\s/.test(s[offset]!)) continue
        all += s[offset]
        chars.push({ node: n, offset })
      }
    }
    const count = all.split(target).length - 1
    const from = all.indexOf(target)
    const tops: number[] = []
    if (from >= 0)
      for (const c of chars.slice(from, from + target.length)) {
        const range = document.createRange()
        range.setStart(c.node, c.offset)
        range.setEnd(c.node, c.offset + 1)
        const r = range.getBoundingClientRect()
        // 値と単位の字の大きさが違っても同じ行と数える（行の高さの半分より大きくずれたら別の行）
        const middle = r.top + r.height / 2
        if (r.height > 0 && !tops.some((t) => Math.abs(t - middle) < r.height / 2)) tops.push(middle)
      }
    return { count, tops }
  }, words.replace(/\s/g, ''))
  expect(found.count, `「${words}」が出ている数`).toBe(1)
  return { lines: found.tops.length, top: found.tops[0]! }
}

for (const size of [laptop, wide]) {
  test(`#821 4節（見出しの行。${at(size)}。見出しが1段に収まる短い氏名）：［診察を始める］を押して［状態を戻す］が後から出ても、下の参照の面と記録の面の上端が動かない`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 花', '1958-03-14', uniqueKana()) // これより長い氏名は、下の試験（追補3節）が見る
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await page.setViewportSize(size)
    await openExam(page, visit)
    const tops = async () => {
      await layoutSettled(page)
      return [(await reference(page).boundingBox())!.y, (await pane(page).boundingBox())!.y]
    }
    await expect(button(page, '状態を戻す'), '場面：始める前は［状態を戻す］がない').toHaveCount(0)
    const before = await tops()
    await button(pane(page), '診察を始める').click()
    await expect(button(page, '状態を戻す')).toBeVisible()
    const after = await tops()
    for (const [i, name] of ['参照の面', '記録の面'].entries()) expect.soft(Math.abs(after[i]! - before[i]!), `${name}の上端のずれ`).toBeLessThanOrEqual(0.5)
    await close()
  })
}

/** 見出しの行に見えている文字の、段の数（字の大きさの違いは同じ段と数える）。 */
const headRows = (head: Locator) =>
  head.evaluate((el) => {
    const middles: number[] = []
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
      const parent = n.parentElement!
      if ((n.textContent ?? '').trim() === '' || getComputedStyle(parent).visibility !== 'visible' || parent.closest('.visually-hidden') !== null) continue
      const range = document.createRange()
      range.selectNodeContents(n)
      for (const r of range.getClientRects()) if (r.width > 0 && r.height > 0 && !middles.some((m) => Math.abs(m - (r.top + r.height / 2)) < 12)) middles.push(r.top + r.height / 2)
    }
    return middles.length
  })

for (const [what, long, rows] of [['氏名が4字（1段のまま）', false, 1], ['最も長い氏名（2段のまま）', true, 2]] as const)
  for (const from of ['受付済み', '予診済み'] as const) {
    test(`#821 追補3節（見出しの行。1366×768。糖尿病内科。${what}。${from}から）：［診察を始める］を押して${from === '受付済み' ? '［状態を戻す］が出ても' : '状態の文字が短くなっても（［状態を戻す］は始める前から出ている）'}、見出しの段の数と、参照の面・記録の面の上端が変わらず、［受付一覧に戻る］は右の端にある${from === '受付済み' ? '。押す前の空きは、読み上げにも文字にも出ない' : ''}`, async ({ browser, page: timer }) => {
      await sameDay(timer, 120_000)
      const clerk = await staffPage(browser, 'dev-clerk')
      const visit = long ? await prepareLongPatient(clerk.page) : await prepareVisit(clerk.page, '架空 見出花子', '1958-03-14', uniqueKana())
      await clerk.close()
      if (from === '予診済み') {
        const nurse = await staffPage(browser, 'dev-nurse')
        await recordPre(nurse.page, visit, { systolic_bp: 126, diastolic_bp: 74 }) // 身長・体重だけの予診では「予診済み」に進まない
        await nurse.close()
      }
      const { page, close } = await staffPage(browser, 'dev-doctor')
      await page.setViewportSize(laptop)
      await openExam(page, visit)
      const back = button(main(page), '受付一覧に戻る')
      const head = page.locator('header').filter({ has: page.getByRole('button', { name: '受付一覧に戻る', exact: true }) })
      await expect(head).toContainText(`受付の状態：${from}`)
      await expect(head).toContainText('糖尿病内科')
      const measure = async () => {
        await layoutSettled(page)
        const right = await head.evaluate((el) => el.getBoundingClientRect().right - parseFloat(getComputedStyle(el).paddingRight) - parseFloat(getComputedStyle(el).borderRightWidth))
        const b = (await back.boundingBox())!
        return { rows: await headRows(head), reference: (await reference(page).boundingBox())!.y, record: (await pane(page).boundingBox())!.y, fromRight: right - (b.x + b.width) }
      }
      if (from === '受付済み') {
        await expect(button(page, '状態を戻す'), '場面：始める前は［状態を戻す］がない').toHaveCount(0)
        expect(await head.innerText(), '空きの文字が出ている').not.toContain('状態を戻す')
      } else await expect(button(head, '状態を戻す'), '場面：「予診済み」は「受付済み」に戻せる').toBeVisible()
      const before = await measure()
      await button(pane(page), '診察を始める').click()
      await expect(button(head, '状態を戻す')).toBeVisible()
      await expect(head).toContainText('受付の状態：診察中')
      const after = await measure()
      for (const [when, m] of [['始める前', before], ['始めた後', after]] as const) {
        expect.soft(m.rows, `${when}：見出しの段の数`).toBe(rows)
        expect.soft(Math.abs(m.fromRight), `${when}：［受付一覧に戻る］と、見出しの行の右の端の間`).toBeLessThanOrEqual(1)
      }
      expect.soft(Math.abs(after.reference - before.reference), '参照の面の上端のずれ').toBeLessThanOrEqual(0.5)
      expect.soft(Math.abs(after.record - before.record), '記録の面の上端のずれ').toBeLessThanOrEqual(0.5)
      await close()
    })
  }

// ───────── 確定の窓の注意（追補2節・5節。HZ-115・V-07） ─────────

/** 診察中の受付に、第1版のある記録の訂正の下書きを作る。 */
async function longCorrection(page: Page, v: Visit, long: Soap): Promise<void> {
  await finishAndRevert(page, v)
  const listed = () => apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)
  const version = ((await listed()).finalizedVersions as Json[])[0]!
  await apiOk(page, 'POST', `/api/records/${String(version.recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: version.versionId })
  const d = ((await listed()).myDrafts as Json[])[0]!
  await apiOk(page, 'PUT', `/api/records/${String(d.recordId)}/draft`, { ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, ...long, correctionReason: '架空の書き誤り' })
}

for (const size of [small, laptop])
  for (const correction of [false, true]) {
    const [title, send] = correction ? ['訂正を確定する', '訂正を確定する'] : ['記録を確定する', '確定する']
    test(`#821 追補2節・V-07・HZ-115（${title}窓。${at(size)}。最も長い氏名、4欄に長い文、処方は一覧を読めず作れたかも分からない、検査と依頼は読めない、目安は入力中）：開いた直後に、4つの注意の全文が送らずに見える。開いた直後・区画を最後まで送った後・確定中・結果が分からない間のどれでも、患者（氏名・患者ID・生年月日）・目安の行・2つのボタンが全部見え、内容の区画が96px以上あり、窓の全体は送れない`, async ({ browser, page: timer }) => {
      await sameDay(timer, 150_000)
      const clerk = await staffPage(browser, 'dev-clerk')
      const visit = await prepareLongPatient(clerk.page)
      await clerk.close()
      const { page, close } = await staffPage(browser, 'dev-doctor')
      await page.setViewportSize(size)
      await startExamination(page, visit)
      const long = (what: string) => `架空の長い${what}。`.repeat(60)
      const soap: Soap = { subjective: long('訴え'), objective: long('所見'), assessment: long('評価'), plan: long('計画') }
      await (correction ? longCorrection(page, visit, soap) : physicianDraft(page, visit, soap))
      const readsOf = (path: string) => new RegExp(`/api/encounters/${visit.encounterId}/${path}(\\?|$)`)
      for (const path of ['lab-orders', 'nutrition-requests']) await page.route(readsOf(path), (route) => route.abort('connectionreset'))
      await openExam(page, visit)
      const tabs = orders(page)
      await tabs.getByRole('tab', { name: /^処方/ }).click()
      await expect(button(tabs, '新しい処方を書く')).toBeEnabled()
      await page.route(readsOf('prescriptions'), (route) => route.abort('connectionreset'))
      await button(tabs, '新しい処方を書く').click()
      await expect(button(tabs, '作れたか確かめる')).toBeVisible()
      await tabs.getByRole('tab', { name: /^次回の目安/ }).click()
      await tabs.getByRole('radio', { name: '何週間後' }).click()
      await tabs.getByLabel('週の数*').fill('4')

      await button(page.locator('footer'), correction ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する').click()
      const dialog = page.getByRole('dialog', { name: title })
      await expect(dialog).toBeVisible()
      const region = dialog.getByRole('region', { name: '確定する記録の内容' })
      const guide = '次回の目安を入力していますが、保存していません。確定しても目安は残りません。'
      const moment = async (when: string, action: string, notices: readonly (readonly [string, string])[]) => {
        await layoutSettled(page)
        for (const [name, words] of [['氏名', visit.name], ['患者ID', visit.number], ['生年月日', '1958/03/14'], ['次回の目安の注意', guide], ...notices]) expect.soft(await unseen(dialog, words!), `${when}：${name}`).toBeNull()
        for (const name of ['やめる', action]) expect.soft(await hiddenBecause(button(dialog, name)), `${when}：［${name}］`).toBeNull()
        const [seen, over] = [await region.evaluate((el) => el.clientHeight), await dialog.evaluate((el) => el.scrollHeight - el.clientHeight)]
        expect.soft(seen, `${when}：内容の区画の高さ`).toBeGreaterThanOrEqual(96)
        expect.soft(over, `${when}：窓の全体のはみ出し`).toBeLessThanOrEqual(1)
      }
      await moment('開いた直後', send, [
        ['処方の注意', 'この受付の処方：確かめられていません（処方の一覧を読み込めていません）。前の操作で処方を作れたかも確かめられていません。記録を確定すると、この受付に処方を足せなくなります。［やめる］を押して、処方の面を見てください。'],
        ['検査の指示の注意', 'この受付の検査の指示：確かめられませんでした。記録を確定すると、この受付に検査の指示を足せなくなります。'],
        ['栄養指導の依頼の注意', 'この受付の栄養指導の依頼：確かめられませんでした。記録を確定すると、この受付に依頼を足せなくなります。'],
      ])
      await expect.soft(dialog.locator('[data-mark="caution"]').filter({ hasText: guide }), '目安の注意は、箱でなく注意の印').toHaveCount(1)
      expect(await region.evaluate((el) => (el.scrollTop = el.scrollHeight) && el.scrollTop), '場面：内容の区画を送れる').toBeGreaterThan(0)
      await moment('区画を最後まで送った後', send, [])

      let lose: () => void = () => undefined
      const held = new Promise<void>((resolve) => (lose = resolve))
      await page.route('**/api/records/*/finalize', async (route) => {
        await held
        await route.abort('connectionreset')
      })
      await button(dialog, send).click()
      await expect(dialog.getByText('確定しています…').first()).toBeVisible()
      // 確定中のボタンの名前は決めない（「確定しています…」に替わってもよい）。位置は、操作の列の最後のボタンで見る
      const last = (await dialog.getByRole('button').last().innerText()).trim()
      await moment('確定中', last, [])
      lose()
      await expect(button(dialog, '確定されたか確かめる')).toBeVisible()
      await moment('結果が分からない間', '確定されたか確かめる', [['結果が分からない知らせ', '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。']])
      await close()
    })
  }

test('#821 4節（確定の帯。1366×768）：確定へ進む保存を待つ間、確定のボタンはフォーカスを持ったまま、押せる間と違う見た目になり、待ち終わると窓が開く', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 確定花子', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await openExam(page, visit)
  const look = async (target: Locator) => {
    await page.mouse.move(0, 0) // 重ねたときの色と混ぜない
    return target.evaluate((el) => {
      const s = getComputedStyle(el)
      return [s.color, s.backgroundColor, s.borderTopColor, s.opacity].join(' / ')
    })
  }
  await field(page, 'S').fill('架空の訴え')
  await expect(finalizeButton(page)).toBeEnabled()
  const pressable = await look(finalizeButton(page))
  let release: () => void = () => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  await page.route(draftUrl, async (route) => {
    await held
    await route.continue()
  })
  await finalizeButton(page).click()
  const focused = page.locator('footer button:focus')
  await expect(focused).toHaveAttribute('aria-disabled', 'true')
  await expect.configure({ soft: true }).poll(() => look(focused), { message: '待つ間も、押せる間と同じ見た目のまま' }).not.toBe(pressable)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  release()
  await expect(page.getByRole('dialog', { name: '記録を確定する' })).toBeVisible()
  await close()
})

test('#821 4節（訂正の理由の欄。1366×768）：訂正を書けない間、理由の欄の地の色が SOAP の4欄と同じ', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 訂正花子', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await physicianRecord(page, visit, texts('第1版'))
  const version = ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).finalizedVersions as Json[])[0]!
  await apiOk(page, 'POST', `/api/records/${String(version.recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(visit), baseVersionId: version.versionId })
  await openExam(page, visit)
  const reason = main(page).getByLabel(/^訂正の理由/)
  await expect(reason).toBeEditable()
  await expect(field(page, 'S')).toBeEditable()
  const color = (target: Locator) => target.evaluate((el) => getComputedStyle(el).backgroundColor)
  const writable = await color(field(page, 'S'))

  await page.route(draftUrl, (route) => route.fulfill(problem(409, 'record-context-mismatch')))
  await field(page, 'S').fill('直した訴え')
  await button(page, '下書きを保存する').click()
  await expect(field(page, 'S')).not.toBeEditable()
  await expect(reason).not.toBeEditable()
  for (const letter of ['S', 'O', 'A', 'P'] as const) expect(await color(field(page, letter)), `場面：書けない ${letter} の欄の地の色が、書ける間と同じ`).not.toBe(writable)
  expect(await color(reason), '書けない理由の欄の地の色').toBe(await color(field(page, 'S')))
  await close()
})

for (const size of [small, laptop]) {
  test(`#1598 CF-V4（${at(size)}・最も長い氏名）：4欄と診療の日時が両方で変わり、別の画面の S が10行のとき、［選んだ内容で書き続ける］と知らせが送らずに見え、見出しの行が1段に収まり、どの欄も左右の文が同じ高さから始まり、選ぶ2つのボタンが24px以上離れる`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 長名前春子左衛門尉子', '1958-03-14', uniqueKana(9))
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    const draft = await physicianDraft(page, visit, texts('手元'))
    await page.setViewportSize(size)
    await openExam(page, visit)
    await expect(field(page, 'P')).toHaveValue('手元の計画')

    // 別の画面（同じ医師）が、4欄と診療の日時を直していた
    const opened = ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).myDrafts as Json[])[0]!
    await apiOk(page, 'PUT', `/api/records/${draft.recordId}/draft`, {
      ...own(visit), versionNumber: 1, attemptNumber: 1, expectedRevision: opened.revision, clinicalAt: new Date(Date.parse(String(opened.clinicalAt)) - 60_000).toISOString(),
      ...texts('別画面'), subjective: Array.from({ length: 10 }, (_, i) => `別画面の訴え${i + 1}行目`).join('\n'),
    })
    // 保存を止めておき、5つの欄をすべて書いてから送る
    let release: () => void = () => undefined
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route(draftUrl, async (route) => {
      await held
      await route.continue()
    })
    await pane(page).getByRole('button', { name: '直す', exact: true }).click()
    const time = pane(page).getByLabel('時刻', { exact: true })
    await time.fill(new Date(Date.parse(String(opened.clinicalAt)) + 9 * 3_600_000 - 120_000).toISOString().slice(11, 16))
    for (const [letter, text] of [['S', '訴え'], ['O', '所見'], ['A', '評価'], ['P', '計画']] as const) await field(page, letter).fill(`手元で直した${text}`)
    release()
    await expect(resumeOf(page)).toBeVisible({ timeout: 15_000 })
    await layoutSettled(page)

    expect.soft(await unseen(pane(page), 'この下書きは、別の画面であなたが'), '衝突の知らせ').toBeNull()
    expect.soft(await hiddenBecause(resumeOf(page)), '［選んだ内容で書き続ける］').toBeNull()
    // 見出しの行が折れない（折れると、知らせと選ぶ欄が下へ押し出される）
    const heading = (await pane(page).getByText('選んでいない欄：', { exact: false }).first().boundingBox())!
    expect.soft(heading.height, '「選んでいない欄」の文の高さ').toBeLessThan(40)
    for (const label of ['診療の日時', 'S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）']) {
      const [a, b] = [(await sideOf(page, label, 'other').boundingBox())!, (await sideOf(page, label, 'mine').boundingBox())!]
      expect.soft(b.x - (a.x + a.width), `${label}：2つのボタンの間`).toBeGreaterThanOrEqual(24)
      expect.soft(Math.abs(a.y - b.y), `${label}：2つのボタンの高さのずれ`).toBeLessThanOrEqual(1)
    }
    for (const [name, server, screen] of [['S', '別画面の訴え1行目', '手元で直した訴え'], ['O', '別画面の所見', '手元で直した所見'], ['A', '別画面の評価', '手元で直した評価'], ['P', '別画面の計画', '手元で直した計画']] as const) {
      const [left, right] = [await placeOf(pane(page), server), await placeOf(pane(page), screen)]
      expect.soft(Math.abs(left.top - right.top), `${name}：左右の行のずれ`).toBeLessThanOrEqual(1)
    }
    await close()
  })
}

test('#821 4節（予診の画面。1366×660・1366×768・1920×1080）：［テンプレート］の下端と聞き取りの欄の上端が8px以上離れ、フォーカスの枠が重ならない', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 予診花子', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-nurse')
  await button(nav(page), '受付一覧').click()
  await rowOf(page, visit).click()
  await button(page.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  const form = page.getByRole('form', { name: '予診を記録する' })
  const box = form.getByRole('textbox', { name: '聞き取り', exact: true })
  for (const size of [small, laptop, wide]) {
    await resizeAndSettle(page, size)
    await box.focus()
    const above = (await button(form, 'テンプレート').boundingBox())!
    const ring = await box.evaluate((el) => {
      const s = getComputedStyle(el)
      return s.outlineStyle === 'none' ? 0 : parseFloat(s.outlineWidth) + Math.max(0, parseFloat(s.outlineOffset))
    })
    const gap = (await box.boundingBox())!.y - (above.y + above.height)
    expect.soft(gap, `${at(size)}：［テンプレート］と欄の間`).toBeGreaterThanOrEqual(8)
    expect.soft(gap, `${at(size)}：フォーカスの枠（${ring}px）が［テンプレート］に重なる`).toBeGreaterThanOrEqual(ring)
  }
  await close()
})

test('【回帰】#821 4節・UI-8-5（参照の面。1366×660・1366×768・1920×1080）：血圧（158/102 mmHg）・脈拍・体重の値と単位が、引用する前も血圧を引用した後も、途中で折れずに1行で出る', async ({ browser, page: timer }) => {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 血圧花子', '1958-03-14', uniqueKana())
  await clerk.close()
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordPre(nurse.page, visit, { systolic_bp: 158, diastolic_bp: 102, pulse_rate: 102, body_weight: 104.2 })
  await nurse.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await physicianDraft(page, visit, texts('引用する')) // 下書きがないと［O欄に引用］が出ない
  await openExam(page, visit)
  const everySize = async (when: string) => {
    for (const size of [small, laptop, wide]) {
      await resizeAndSettle(page, size)
      for (const value of ['158/102 mmHg', '102 回/分', '104.2 kg']) expect.soft((await placeOf(reference(page).getByRole('tabpanel', { name: '本日と前回' }), value)).lines, `${when}・${at(size)}：${value} の行の数`).toBe(1)
    }
  }
  await expect(reference(page).getByText('158/102')).toBeVisible()
  await everySize('引用する前')
  await main(page).getByRole('button', { name: /^O欄に引用\s血圧/ }).click()
  await expect(pane(page).getByRole('group', { name: 'O欄に引用した値' }).getByRole('listitem')).toHaveCount(1)
  await everySize('血圧を引用した後')
  await close()
})

test('#821 4節・UI-8-5（参照の面。1366×768・1920×1080。測定の項目の名前が10〜30字）：値と単位が、どの長さの名前でも別の行に分かれない', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 項目花子', '1958-03-14', uniqueKana())
  await clerk.close()
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordPre(nurse.page, visit, { body_weight: 104.2 })
  await nurse.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  // 名前の長さで折れる所が変わるので、長さの違う名前の行を並べる（応答の項目だけを増やす。値は行ごとに違う）
  const rows = Array.from({ length: 21 }, (_, i) => ({ name: '架'.repeat(10 + i), value: `${200 + i}.5` }))
  await page.route(new RegExp(`/api/encounters/${visit.encounterId}/preinterviews`), async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    const json = (await response.json()) as { preinterviews: { measurements: Json[] }[] }
    for (const p of json.preinterviews) p.measurements = rows.map((r) => ({ ...p.measurements[0]!, measurementId: crypto.randomUUID(), itemName: r.name, value: r.value }))
    await route.fulfill({ response, json })
  })
  await openExam(page, visit)
  const today = reference(page).getByRole('tabpanel', { name: '本日と前回' })
  await expect(today.getByText('200.5')).toBeVisible()
  for (const size of [laptop, wide]) {
    await resizeAndSettle(page, size)
    const broken: string[] = []
    for (const r of rows) if ((await placeOf(today, `${r.value} kg`)).lines !== 1) broken.push(`名前${r.name.length}字`)
    expect.soft(broken, `${at(size)}：値と単位が分かれた行`).toEqual([])
  }
  await close()
})

test('【回帰】#1415 4節の画面 R1（参照の面。1366×660。予診は4つの値だけで、問診の申告なし）：この受付より後の受付があることの注意が出ていても、注意の全文と血圧の値が、面を送らずに見える', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 先後花子', '1958-03-14', uniqueKana())
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordPre(nurse.page, visit, { systolic_bp: 158, diastolic_bp: 102, pulse_rate: 102, body_weight: 104.2 })
  await nurse.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await addEncounter(clerk.page, visit.patientId, true)
  await clerk.close()
  await page.setViewportSize(small)
  // 同じ患者の行が2つある。先の受付は「診察中」の行
  await button(nav(page), '受付一覧').click()
  const row = rowOf(page, visit).filter({ hasText: '診察中' })
  await row.click()
  await row.press('Enter')
  const later = '本日、この受付より後の受付があります（ここには出していません）。処方や記録が済んでいることがあります。左の列の［過去の記録］で見てください。'
  const today = reference(page).getByRole('tabpanel', { name: '本日と前回' })
  await expect(today.getByText('この受付より後の受付があります')).toBeVisible()
  await expect(today.getByText('158/102')).toBeAttached()
  await layoutSettled(page)
  expect.soft(await unseen(today, later), '後の受付の注意').toBeNull()
  expect.soft(await unseen(today, '158/102 mmHg'), '血圧の値').toBeNull()
  await close()
})

for (const size of [small, laptop]) {
  test(`#821 6節・UI-4-7（取り消された検査結果の引用。${at(size)}）：確定の窓を［やめる］で閉じると、取り消された検査結果の囲みの先頭（「この患者の結果として取り消された検査結果です」）が、送らずに全部見える`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 引用花子', '1958-03-14', uniqueKana())
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    await physicianDraft(page, visit, texts('引用のある'))
    const now = new Date().toISOString()
    const common = { section: 'objective', quotedAt: now, sourceState: 'current', blockedCorrection: false, currentSourceId: null }
    const weight = (value: string, position: number) => ({
      ...common, quotationId: crypto.randomUUID(), position, sourceKind: 'preinterview_measurement', sourceId: crypto.randomUUID(), itemName: '体重', value, unit: 'kg', measuredAt: now, collectedOn: null,
      recordedBy: { staffId: crypto.randomUUID(), displayName: '架空 看護師' }, sourceName: null, reportId: null, linkNo: null, preinterviewId: crypto.randomUUID(), preinterviewVersionId: crypto.randomUUID(), standardKind: 'body_weight', sameEncounter: true,
    })
    const quotations = [
      ...['64.1', '64.2', '64.3', '64.4'].map((v, i) => weight(v, i + 1)),
      {
        ...common, quotationId: crypto.randomUUID(), position: 5, sourceKind: 'lab_result', sourceId: crypto.randomUUID(), itemName: 'HbA1c（NGSP）', value: '7.40', unit: '%', measuredAt: null, collectedOn: '2026-11-14',
        recordedBy: null, sourceName: '架空検査センター', reportId: crypto.randomUUID(), linkNo: 1, preinterviewId: null, preinterviewVersionId: null, standardKind: null, sameEncounter: null, sourceState: 'withdrawn',
      },
    ]
    await page.route(new RegExp(`/api/encounters/${visit.encounterId}/records(\\?|$)`), async (route) => {
      if (route.request().method() !== 'GET') return route.fallback()
      const response = await route.fetch()
      const json = (await response.json()) as { myDrafts: Json[] }
      for (const d of json.myDrafts) d.quotations = quotations
      await route.fulfill({ response, json })
    })
    await page.setViewportSize(size)
    await openExam(page, visit)
    await expect(pane(page).getByRole('group', { name: 'O欄に引用した値' }).getByRole('listitem')).toHaveCount(5)
    await finalizeButton(page).click()
    const dialog = page.getByRole('dialog', { name: '記録を確定する' })
    await expect(button(dialog, '確定する')).toBeDisabled()
    await button(dialog, 'やめる').click()
    await expect(dialog).toHaveCount(0)
    await expect(page.locator(':focus'), 'フォーカスは、止まった引用の［外す］').toHaveAccessibleName(/^外す.*7\.40/)
    await layoutSettled(page)
    expect(await unseen(pane(page), 'この患者の結果として取り消された検査結果です'), '囲みの先頭').toBeNull()
    await close()
  })
}

for (const size of [small, laptop, wide]) {
  test(`#821（2026-12-31 の申し送り1）・UI-4-7（過去の記録。${at(size)}）：一覧のいちばん下の記録に追記して確定すると、完了の知らせの全文が、送らずに見える。追記は、いちばん下の記録にだけ付く`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const older = await prepareVisit(clerk.page, '架空 追記花子', '1958-03-14', uniqueKana())
    const newer = { ...older, encounterId: await addEncounter(clerk.page, older.patientId, true) }
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    const long = (who: string): Soap => ({ ...texts(who), subjective: Array.from({ length: 20 }, (_, i) => `${who}の訴え${i + 1}行目`).join('\n') })
    await physicianRecord(page, older, long('前の診察'))
    await physicianRecord(page, newer, long('後の診察'))
    await resizeAndSettle(page, size)
    await openPatient(page, older)
    await button(nav(page), /^過去の記録/).click()
    const cards = main(page).getByRole('list', { name: /診療の日時の新しい順/ }).getByRole('article')
    const bottom = cards.filter({ hasText: '前の診察の計画' }).first()
    await button(bottom, '追記する').click()
    await bottom.getByRole('textbox', { name: /^S（患者の訴え）/ }).fill('電話で聞いた架空の情報')
    await button(bottom, '確定へ進む').click()
    await button(page.getByRole('dialog', { name: '追記を確定する' }), '確定する').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    const done = /への追記を確定しました。/
    await expect(main(page).getByText(done)).toBeVisible()
    await expect(bottom).toContainText('追記あり（1件）')
    await layoutSettled(page)
    expect.soft(await unseen(main(page), done), '完了の知らせ').toBeNull()
    await expect(page.locator(':focus'), 'フォーカスが body に落ちない').toHaveCount(1)

    // 書いた先は、いちばん下の記録（前の診察）だけ
    const addenda = async (v: Visit) => ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as { addenda: { subjective?: string }[] }[]).map((r) => r.addenda.length)
    expect(await addenda(older)).toEqual([1])
    expect(await addenda(newer)).toEqual([0])
    await close()
  })
}

// ───────── 窓を開くボタンの2度押し（HZ-006・HZ-104。実装前の確かめの1、PR #1587 の動作確認） ─────────

const labPane = (page: Page) => orders(page).getByRole('tabpanel')
async function correctionReady(page: Page, v: Visit): Promise<void> {
  await physicianRecord(page, v, texts('第1版'))
  const listed = () => apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)
  const version = ((await listed()).finalizedVersions as Json[])[0]!
  await apiOk(page, 'POST', `/api/records/${String(version.recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: version.versionId })
  const d = ((await listed()).myDrafts as Json[])[0]!
  await apiOk(page, 'PUT', `/api/records/${String(d.recordId)}/draft`, {
    ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, ...texts('後ろ'), correctionReason: '架空の書き誤り',
  })
}
/** 記録の下書きと、検査1つの指示（finalize なら確定した指示、でなければ下書き）。 */
async function labReady(page: Page, v: Visit, finalize: boolean): Promise<void> {
  await physicianDraft(page, v, texts('後ろ'))
  const t = ((await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[])[0]!
  const lab = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const path = `/api/lab-orders/${String(lab.labOrderId)}`
  const saved = await apiOk(page, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: lab.revision, timing: 'same_day', destination: 'outside', items: [{ itemNo: 1, testReleaseId: t.releaseId, testCode: t.code }] })
  if (finalize) await apiOk(page, 'POST', `${path}/finalize`, { requestId: crypto.randomUUID(), ...own(v), expectedRevision: saved.revision })
}
/** 記録の下書きと、処方1つ（finalize なら確定した処方、でなければ下書き）。 */
async function rxReady(page: Page, v: Visit, finalize: boolean): Promise<void> {
  await physicianDraft(page, v, texts('後ろ'))
  if (finalize) {
    await prescribe(page, { ...v, birthDate: '1958-03-14' }, 1)
    return
  }
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(page, 'PUT', `/api/prescriptions/${String(made.prescriptionId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: made.revision, dispensing: 'outside', lines: await lines(page, '1', 1) })
}
/** 記録の下書きと、この受付で付けた病名1つ（架空の、マスタにない名前）。 */
async function diseaseReady(page: Page, v: Visit): Promise<void> {
  await physicianDraft(page, v, texts('後ろ'))
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/diseases`, {
    requestId: crypto.randomUUID(), patientId: v.patientId, disease: { name: { coded: false, text: '架空の二度押しの病名' }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary: false, outcome: { kind: 'none' } },
  })
}
/** behind は、窓の後ろの4欄の中身。tab は、指示の面の窓なら、そのタブ。 */
type Opening = { mark: string; what: string; title: string; press: (page: Page) => Locator; ready: (page: Page, v: Visit) => Promise<unknown>; behind: Soap; tab: RegExp | null }
const written = texts('後ろ')
const draftReady = (page: Page, v: Visit) => physicianDraft(page, v, written)
const openings: Opening[] = [
  { mark: '【回帰】', what: '記録の［内容を確かめて確定する］', title: '記録を確定する', press: finalizeButton, ready: draftReady, behind: written, tab: null },
  { mark: '【回帰】', what: '訂正の［内容を確かめて訂正を確定する］', title: '訂正を確定する', press: (page) => button(page.locator('footer'), '内容を確かめて訂正を確定する'), ready: correctionReady, behind: written, tab: null },
  { mark: '【回帰】', what: '記録の［下書きを破棄する］', title: '下書きを破棄する', press: (page) => button(page.locator('footer'), '下書きを破棄する'), ready: draftReady, behind: written, tab: null },
  // 書きかけの下書きがあると［取消にする］が出ないので、後ろは［この受付に新しい記録を書く］で開いた空の4欄
  { mark: '【回帰】', what: '確定した記録の［取消にする］', title: '記録を取消にする', press: (page) => button(pane(page), '取消にする'), ready: finishAndRevert, behind: { subjective: '', objective: '', assessment: '', plan: '' }, tab: null },
  // 検査の面の窓は、フォーカスを受ける枠（指示の面のタブの中身）の中に出る。共通の窓の部品の不具合は、ここで起きる（PR #1587 の動作確認）
  // 検査の取消の窓は、2度押しがなくても、区分のラジオボタンから Shift+Tab で後ろへ抜ける道がある。どちらも塞いで通る
  { mark: '', what: '検査の指示の［下書きを破棄する］', title: '検査の指示の下書きを破棄する', press: (page) => button(labPane(page), '下書きを破棄する'), ready: (page, v) => labReady(page, v, false), behind: written, tab: /^検査（/ },
  { mark: '', what: '確定した検査の指示の［取消にする］', title: '検査の指示を取消にする', press: (page) => button(labPane(page), '取消にする'), ready: (page, v) => labReady(page, v, true), behind: written, tab: /^検査（/ },
  // 病名・処方の窓も、同じ枠の中に出る（実装前の確かめの申し送り。検査の面だけを直しても通らないように、窓ごとに見る）
  { mark: '', what: '病名の［取消にする］', title: '病名を取消にする', press: (page) => button(labPane(page), '取消にする'), ready: diseaseReady, behind: written, tab: /^病名/ },
  { mark: '', what: '処方の［内容を確かめて確定する］', title: '処方を確定する', press: (page) => button(labPane(page), '内容を確かめて確定する'), ready: (page, v) => rxReady(page, v, false), behind: written, tab: /^処方/ },
  { mark: '', what: '処方の［下書きを破棄する］', title: '処方の下書きを破棄する', press: (page) => button(labPane(page), '下書きを破棄する'), ready: (page, v) => rxReady(page, v, false), behind: written, tab: /^処方/ },
  { mark: '', what: '確定した処方の［取消にする］', title: '処方を取消にする', press: (page) => button(labPane(page), '取消にする'), ready: (page, v) => rxReady(page, v, true), behind: written, tab: /^処方/ },
]
/** フォーカスのある要素が窓の外なら、その名前（窓の中なら null）。 */
const focusOutside = (dialog: Locator) =>
  dialog.evaluate((el) => {
    const active = document.activeElement
    if (active !== null && el.contains(active)) return null
    return active === null || active === document.body ? 'body' : `${active.tagName}「${(active.getAttribute('aria-label') ?? (active as HTMLElement).innerText ?? '').trim().slice(0, 30)}」`
  })

for (const o of openings) {
  test(`${o.mark}#821 HZ-006・HZ-104（1366×768。${o.what}を150ms の間隔で2度押し）：フォーカスが窓の中に残り、Tab・Shift+Tab・F2 で後ろの操作（患者を探す・受付一覧・同一人物の疑いのリンクを含む）へ移れず、打った文字で後ろの4欄とサーバーの下書きが変わらず、Esc で窓が閉じる`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 二度押花子', '1958-03-14', uniqueKana())
    const other = await prepareVisit(clerk.page, '架空 別人花子', '1961-07-08', uniqueKana())
    await apiOk(clerk.page, 'POST', `/api/patients/${visit.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由' })
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await page.setViewportSize(laptop)
    await startExamination(page, visit)
    await o.ready(page, visit)
    /** サーバーの、自分の記録・検査の指示・処方の下書きと、確定した処方・病名。 */
    const saved = async () => {
      const read = (path: string) => apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/${path}`)
      const of = async (path: string) => (await read(path)).myDrafts as Json[]
      const rx = await read('prescriptions')
      return { records: await of('records'), labs: await of('lab-orders'), prescriptions: [rx.myDrafts, rx.finalized, rx.cancelled], diseases: (await read('diseases')).current }
    }
    await openExam(page, visit)
    if (o.tab !== null) await orders(page).getByRole('tab', { name: o.tab }).click()
    if (o.ready === finishAndRevert) await button(pane(page), 'この受付に新しい記録を書く').click()
    const fields = [['S', o.behind.subjective], ['O', o.behind.objective], ['A', o.behind.assessment], ['P', o.behind.plan]] as const
    for (const [letter, value] of fields) await expect(field(page, letter), `場面：後ろの ${letter} の欄`).toHaveValue(value)
    await expect(field(page, 'S'), '場面：窓を開く前は、後ろの欄に書ける').toBeEditable()
    const patientBand = page.getByRole('region', { name: '開いている患者' })
    await expect(patientBand.getByRole('button', { name: new RegExp(other.number) }), '場面：帯2に「同一人物の疑い」のリンクがある').toBeVisible()
    const before = await saved()

    const press = o.press(page)
    await press.scrollIntoViewIfNeeded()
    await expect(press).toBeEnabled()
    await layoutSettled(page)
    const box = (await press.boundingBox())!
    const [x, y] = [box.x + box.width / 2, box.y + box.height / 2]
    const dialog = page.getByRole('dialog', { name: o.title })
    await page.mouse.click(x, y)
    await page.waitForTimeout(150)
    await expect(dialog, '場面：2回目は、窓が開いた後に届く').toBeVisible()
    if (o.tab !== null) expect(await dialog.evaluate((el, at) => el.contains(document.elementFromPoint(at.x, at.y)), { x, y }), '場面：2回目は、窓の外（背景）に当たる').toBe(false)
    await page.mouse.down({ clickCount: 2 })
    await page.mouse.up({ clickCount: 2 })
    await page.waitForTimeout(300) // 窓がフォーカスを戻すまで
    await expect(dialog, '2回目の押しで窓が閉じない').toBeVisible()
    expect.soft(await focusOutside(dialog), '2度押しの後、フォーカスが窓の外にある').toBeNull()

    // 窓の中を1周するより多く送る。止まった所ごとに字を打つ（窓の中の理由の欄に入るのはよい）
    const outside = new Set<string>()
    for (const key of ['Tab', 'Shift+Tab'])
      for (let i = 0; i < 20; i++) {
        await page.keyboard.press(key)
        const where = await focusOutside(dialog)
        if (where !== null) outside.add(where)
        await page.keyboard.type('x')
      }
    await page.keyboard.press('F2')
    expect.soft([...outside], 'キーボードで移れた、窓の後ろの操作').toEqual([])
    await expect(page.getByRole('dialog'), 'F2 で別の画面や窓が出ない').toHaveCount(1)

    await page.keyboard.press('Escape')
    await expect.soft(dialog, 'Esc で窓が閉じる').toHaveCount(0)
    await expect.soft(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${visit.number}`) })).toBeVisible()
    await expect.soft(patientBand).toContainText('架空 二度押花子')
    for (const [letter, value] of fields) await expect.soft(field(page, letter), `後ろの ${letter} の欄`).toHaveValue(value)
    await page.waitForTimeout(1_500) // 欄を離れたときの保存が送られていれば、この間に届く
    expect(await saved(), 'サーバーの下書き').toEqual(before)
    await close()
  })
}
