// #1598（REQ-326、HZ-110・HZ-901。docs/specs/visit-flow.md 14.6.1・nutrition-records.md 15.11）の開発担当の通し試験：PR #1617 の最初のレビューで見つかった場面（画面の確認 U1〜U4、動作確認 Q1、コード M1）。
// 大きさのある画面でしか確かめられないもの（送る量・見出しの行の幅・指示の面の高さ・打っている欄の位置）と、本物のキー入力でのフォーカスを見る。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e draft-merge-focus
import type { Browser, Locator, Page } from '@playwright/test'
import { unlockByScreen } from './support/devApp.ts'
import { betweenPressesMs, choiceOf, choose, resumeOf, sideOf, stopHolding, writeHeld } from './support/draftMerge.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { acceptedRequest, apiOk, button, correctionDraft, draftRecord, field, finalizedRecord, openByNav, openExam, orders, own, physicianDraft, physicianRecord, prepareLongPatient, prepareVisit, sameDay, short, soap, staffPage, startExamination, uniqueKana, type Json, type Soap, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type Size = { width: number; height: number }
const small = { width: 1366, height: 660 }
const laptop = { width: 1366, height: 768 }
const wide = { width: 1920, height: 1080 }
const at = (s: Size) => `${s.width}×${s.height}`
const S = 'S（患者の訴え）'
const A = 'A（評価）'
const P = 'P（計画）'
const O = 'O（診察・検査で分かったこと）'
const soapPane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const shot = (page: Page, name: string) => page.screenshot({ path: test.info().outputPath(`${name}.png`) })
const unseenWords = (label: string) => `まだ選んでいません。${label}の違うところに、まだ見ていない文があります。終わりまで見てから、もう一度押してください。`
const taken = (page: Page) => page.getByText(/^別の画面であなたが \d\d:\d\d に保存した内容を取り込みました：/)
const parts = ({ subjective, objective, assessment, plan }: Soap): Soap => ({ subjective, objective, assessment, plan })

/** 別の画面の保存（API で、今の revision に当てて送る）。kind は診察の記録か栄養指導の記録。 */
async function otherSaves(page: Page, v: Visit, kind: 'records' | 'nutrition-records', over: Partial<Soap>): Promise<void> {
  const d = ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/${kind}`)).myDrafts as (Json & Soap)[])[0]!
  await apiOk(page, 'PUT', `/api/${kind}/${String(d.recordId)}/draft`, {
    ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, ...parts(d), ...over,
    ...(typeof d.correctionReason === 'string' ? { correctionReason: d.correctionReason } : {}),
    ...(kind === 'nutrition-records' ? { guidanceMinutes: d.guidanceMinutes, guidanceForm: d.guidanceForm } : {}),
  })
}
/** 残す文を選ぶところまで進める：別の画面が texts を保存した後に、この画面が同じ欄を書く。nth は、続けて重ねるときに文を変える番号。 */
async function collide(page: Page, v: Visit, kind: 'records' | 'nutrition-records', letters: readonly ('S' | 'O' | 'A' | 'P')[], nth: number | '' = ''): Promise<void> {
  const key = { S: 'subjective', O: 'objective', A: 'assessment', P: 'plan' } as const
  await otherSaves(page, v, kind, Object.fromEntries(letters.map((l) => [key[l], `別の画面の${l}${nth}。`])))
  await writeHeld(page, async () => {
    for (const l of letters) await field(page, l).fill(`この画面の${l}${nth}。`)
  })
  await expect(resumeOf(page)).toBeVisible({ timeout: 15_000 })
  await stopHolding(page)
  await layoutSettled(page)
}
async function examReady(browser: Browser, timer: Page, size: Size, prepare: (doctor: Page, v: Visit, clerk: Page) => Promise<void> = async (d, v) => void (await physicianDraft(d, v, soap('前')))): Promise<{ page: Page; visit: Visit; close: () => Promise<void> }> {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareLongPatient(clerk.page)
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await page.setViewportSize(size)
  await startExamination(page, visit)
  await prepare(page, visit, clerk.page)
  await clerk.close()
  await openExam(page, visit)
  await expect(field(page, 'S')).toHaveValue('前の訴え')
  return { page, visit, close }
}
async function nutritionReady(browser: Browser, timer: Page, size: Size, correction = false): Promise<{ page: Page; visit: Visit; close: () => Promise<void> }> {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareLongPatient(clerk.page)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  const { page, close } = await staffPage(browser, 'dev-dietitian')
  await page.setViewportSize(size)
  await startExamination(doctor.page, visit)
  const request = await acceptedRequest(doctor.page, page, visit, short('架空'))
  await doctor.close()
  if (correction) await correctionDraft(page, visit, await finalizedRecord(page, visit, request.id, soap('前')), soap('前'), '前の理由')
  else await draftRecord(page, visit, request.id, soap('前'))
  await openByNav(page, visit)
  await expect(field(page, 'S')).toHaveValue('前の訴え')
  return { page, visit, close }
}

/** 4欄がどれも1行のとき、いちばん下の P を、ボタンだけが見えている所から先に選ぶ（P の文は、まだ一度も画面に出ていない）：1回目で知らせと文の先頭が見え、同じ所の続けての押しは受けず、間を置いた2回目で選べる。 */
async function lastFieldInTwoPresses(page: Page, name: string, o: string): Promise<void> {
  const target = sideOf(page, P, 'mine')
  await target.evaluate((el) => {
    let scroller = el.parentElement!
    while (!/auto|scroll/.test(getComputedStyle(scroller).overflowY) || scroller.scrollHeight <= scroller.clientHeight) scroller = scroller.parentElement!
    scroller.scrollTop += el.getBoundingClientRect().bottom + 6 - scroller.getBoundingClientRect().bottom
  })
  await layoutSettled(page)
  const box = (await target.boundingBox())!
  const point = [box.x + box.width / 2, box.y + box.height / 2] as const
  await page.mouse.click(...point)
  await expect(target, '場面：1回目では、まだ見ていない文がある').toHaveAttribute('aria-pressed', 'false')
  await page.waitForTimeout(150)
  await page.mouse.click(...point)
  await layoutSettled(page)
  const pressed = () => page.locator('[role="group"] button[aria-pressed]').evaluateAll((all) => all.map((b) => b.getAttribute('aria-pressed')))
  expect(await pressed(), '2度押しの2回目は、読む前の文を選ばず、隣の欄の選びも変えない').toEqual(Array(8).fill('false'))
  expect.soft(await hiddenBecause(choiceOf(page, P).getByText(unseenWords(P))), '「まだ選んでいません」の知らせ').toBeNull()
  for (const words of ['別の画面のP。', 'この画面のP。']) expect.soft(await unseen(choiceOf(page, P), words), words).toBeNull()
  await shot(page, `${name}-unseen`)
  expect(await choose(page, P, 'mine', 1), '間を置いた次の押しで選べる').toBe(1)
  // 飛ばしてきた上の欄も、それぞれ2回までの押しで選べる
  for (const label of [S, o, A]) await choose(page, label, 'mine')
  await expect(resumeOf(page)).toBeEnabled()
}
for (const size of [small, laptop]) {
  test(`CF-V3（${at(size)}・最も長い氏名。診察の記録の4欄、どれも1行）：いちばん下の P は、1回目の押しで知らせと文の先頭まで送られ、2回目で選べる。続けての2回目の押しは選ばない`, async ({ browser, page: timer }) => {
    const { page, visit, close } = await examReady(browser, timer, size)
    await collide(page, visit, 'records', ['S', 'O', 'A', 'P'])
    await lastFieldInTwoPresses(page, `exam-last-${size.height}`, O)
    await close()
  })
}
test(`CF-V3（${at(small)}・最も長い氏名。栄養指導の記録の4欄、どれも1行）：いちばん下の P は、1回目の押しで知らせと文の先頭まで送られ、2回目で選べる。続けての2回目の押しは選ばない`, async ({ browser, page: timer }) => {
  const { page, visit, close } = await nutritionReady(browser, timer, small)
  await collide(page, visit, 'nutrition-records', ['S', 'O', 'A', 'P'])
  await lastFieldInTwoPresses(page, 'nutrition-last-660', 'O（食事・体重・検査で分かったこと）')
  await close()
})

test(`CF-V3・CF-V14（${at(small)}・最も長い氏名。ロックで消えた入力の知らせを閉じないまま、次の患者で A を選ぶ）：記録の面が低くても、2回までの押しで選べる`, async ({ browser, page: timer }) => {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const first = await prepareVisit(clerk.page, '架空 花', '1960-05-06', uniqueKana())
  const second = await prepareLongPatient(clerk.page)
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await page.setViewportSize(small)
  for (const v of [first, second]) {
    await startExamination(page, v)
    await physicianDraft(page, v, soap('前'))
  }
  await openExam(page, first)
  await expect(field(page, 'S')).toHaveValue('前の訴え')
  await collide(page, first, 'records', ['A'])
  await page.getByRole('banner').getByRole('button', { name: 'ロック', exact: true }).click()
  await expect.poll(async () => ((await (await page.request.get('/api/auth/session')).json()) as { locked?: boolean }).locked).toBe(true)
  await unlockByScreen(page)
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)
  await openExam(page, second)
  await expect(field(page, 'S')).toHaveValue('前の訴え')
  await expect(button(page, 'この知らせを閉じる'), '場面：ロックの知らせが残っている').toBeVisible()
  await collide(page, second, 'records', ['A'])
  await shot(page, 'lock-before')
  const presses = await choose(page, A, 'mine')
  await shot(page, 'lock-after')
  expect(presses).toBeLessThanOrEqual(2)
  await expect(resumeOf(page)).toBeEnabled()
  await resumeOf(page).click()
  await expect.poll(async () => ((await apiOk(page, 'GET', `/api/encounters/${second.encounterId}/records`)).myDrafts as Json[])[0]!.assessment).toBe('この画面のA。')
  await close()
})

/** 見出しの行に、ボタンと、残りの欄の名前の全部が1段で見える。 */
async function headFits(page: Page, rest: string): Promise<void> {
  const note = page.getByText(`選んでいない欄：${rest}`, { exact: true })
  expect.soft(await hiddenBecause(resumeOf(page)), '［選んだ内容で書き続ける］').toBeNull()
  expect.soft(await hiddenBecause(note), `選んでいない欄：${rest}`).toBeNull()
  const [a, b] = [(await note.boundingBox())!, (await resumeOf(page).boundingBox())!]
  expect.soft(Math.abs(a.y + a.height / 2 - (b.y + b.height / 2)), 'ボタンと同じ段').toBeLessThanOrEqual(4)
}
/** 別の患者の、取消した記録を写して書き直した下書き。 */
const rewrite = async (page: Page, v: Visit, clerk: Page) => {
  const wrong = await prepareVisit(clerk, '架空 花', '1960-05-06', uniqueKana())
  await startExamination(page, wrong)
  await physicianRecord(page, wrong, soap('前'))
  const done = ((await apiOk(page, 'GET', `/api/encounters/${wrong.encounterId}/records`)).finalizedVersions as Json[])[0]!
  await apiOk(page, 'POST', `/api/records/${String(done.recordId)}/void`, { requestId: crypto.randomUUID(), ...own(wrong), versionId: done.versionId, reason: '架空の取消の理由' })
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap', rewriteOfRecordId: done.recordId })
}
const correct = async (page: Page, v: Visit) => {
  await physicianRecord(page, v, soap('前'))
  const done = ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as Json[])[0]!
  await apiOk(page, 'POST', `/api/records/${String(done.recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: done.versionId })
}
for (const [kind, prepare] of [['初版', undefined], ['書き直し', rewrite], ['訂正', correct]] as const) {
  test(`CF-V4（診察の記録の${kind}・1366×660・1366×768・1920×1080・最も長い氏名。欄が1つだけ残るとき）：「A（評価）」でも「O」でも、見出しの行が1段で、［選んだ内容で書き続ける］の全体が見える`, async ({ browser, page: timer }) => {
    const { page, visit, close } = await examReady(browser, timer, small, prepare)
    for (const size of [small, laptop, wide]) {
      await resizeAndSettle(page, size)
      await collide(page, visit, 'records', ['O', 'A'], size.height)
      await choose(page, A, 'mine')
      await headFits(page, 'O')
      await shot(page, `head-o-${size.width}-${size.height}`)
      await choose(page, O, 'other')
      await resumeOf(page).click()
      await expect(resumeOf(page)).toHaveCount(0)
      await expect.poll(async () => ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).myDrafts as Json[])[0]!.assessment).toBe(`この画面のA${size.height}。`)
      await page.waitForTimeout(betweenPressesMs)
      await layoutSettled(page)
      await shot(page, `kept-${size.width}-${size.height}`)
      // 選ぶ欄が A だけの、いちばん基本の場面（前の「選ばなかった文」がある）
      await collide(page, visit, 'records', ['A'], size.height + 1)
      await headFits(page, A)
      await shot(page, `head-a-${size.width}-${size.height}`)
      await choose(page, A, 'mine', 3)
      await resumeOf(page).click()
      await expect(resumeOf(page)).toHaveCount(0)
      await expect.poll(async () => ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).myDrafts as Json[])[0]!.assessment).toBe(`この画面のA${size.height + 1}。`)
    }
    await close()
  })
}
for (const correction of [false, true]) {
  test(`CF-V4（栄養指導の記録の${correction ? '訂正' : '初版'}・1366×660・1920×1080・最も長い氏名。欄が1つだけ残るとき）：「O」だけでも、見出しの行が1段で、［選んだ内容で書き続ける］の全体が見える`, async ({ browser, page: timer }) => {
    const { page, visit, close } = await nutritionReady(browser, timer, small, correction)
    for (const size of [small, wide]) {
      await page.setViewportSize(size)
      if (size === small) await collide(page, visit, 'nutrition-records', ['O'])
      await layoutSettled(page)
      await headFits(page, 'O')
      await shot(page, `nutrition-head-o-${size.width}`)
    }
    await close()
  })
}

const place = async (target: Locator) => {
  const b = (await target.boundingBox())!
  return [b.y, b.height].map(Math.round)
}
for (const size of [small, laptop]) {
  test(`CF-V18・HZ-901（${at(size)}・最も長い氏名。処方の薬の欄で打っている間に重なる）：指示の面も候補も動かず、記録の面へ移ってから縮み、選び終えるともとの高さに戻る`, async ({ browser, page: timer }) => {
    const { page, visit, close } = await examReady(browser, timer, size)
    await orders(page).getByRole('tab', { name: /^処方/ }).click()
    await button(orders(page), '新しい処方を書く').click()
    const drug = orders(page).getByRole('combobox', { name: '薬', exact: true })
    await expect(drug).toBeVisible()
    await otherSaves(page, visit, 'records', { assessment: '別の画面のA。' })
    let caught = false
    page.on('response', (r) => (caught ||= r.request().method() === 'PUT' && r.status() === 409))
    await writeHeld(page, async () => {
      await field(page, 'A').fill('この画面のA。')
      await drug.click()
      await page.keyboard.type('架空', { delay: 60 })
      await expect(orders(page).getByRole('listbox').getByRole('option').first()).toBeVisible()
    })
    // 止めていた保存は、ここから送られる。重なりが分かる前の位置を、先に覚える
    const first = orders(page).getByRole('listbox').getByRole('option').first()
    const before = { pane: await place(orders(page)), option: await place(first) }
    await expect(resumeOf(page)).toBeVisible({ timeout: 15_000 })
    expect(caught, '場面：処方の欄を打っている間に、重なりが分かった').toBe(true)
    await stopHolding(page)
    await layoutSettled(page)
    await shot(page, `orders-typing-${size.height}`)
    expect.soft(await place(orders(page)), '指示の面').toEqual(before.pane)
    expect.soft(await place(first), '先頭の候補').toEqual(before.option)
    await expect(drug).toBeFocused()

    await soapPane(page).getByText(/^選んでいない欄：/).click()
    await resumeOf(page).scrollIntoViewIfNeeded()
    await choose(page, A, 'mine', 3)
    const narrow = await place(orders(page))
    expect(narrow[1], '記録の面へ移ると、指示の面が縮んで、記録の面が広がる').toBeLessThan(before.pane[1]!)
    await shot(page, `orders-choosing-${size.height}`)
    await resumeOf(page).click()
    await expect(resumeOf(page)).toHaveCount(0)
    await expect.poll(() => place(orders(page)), { message: '選び終えると、もとの高さに戻る' }).toEqual(before.pane)
    await close()
  })
}

test(`CF-V12（栄養指導の記録・${at(small)}・最も長い氏名）：P を打っている間に、別の画面の A を取り込んだ知らせが出ても、P の欄が見えていて、フォーカスは動かない`, async ({ browser, page: timer }) => {
  const { page, visit, close } = await nutritionReady(browser, timer, small)
  await otherSaves(page, visit, 'nutrition-records', { assessment: '別の画面のA。' })
  await field(page, 'P').click()
  await page.keyboard.type('この画面のP。', { delay: 30 })
  await expect(taken(page)).toBeVisible({ timeout: 15_000 })
  await layoutSettled(page)
  await shot(page, 'nutrition-typing')
  await expect(field(page, 'P')).toBeFocused()
  expect(await hiddenBecause(field(page, 'P'))).toBeNull()
  await page.keyboard.type('続き。')
  await expect(field(page, 'P')).toHaveValue(/この画面のP。.*続き。|続き。/)
  await close()
})

test(`CF-V19・HZ-110（${at(small)}・最も長い氏名）：確定を止めた知らせに頼まれて、取り込んだ A を続けて打っても、フォーカスが知らせに移らず、打った字がすべて入る`, async ({ browser, page: timer }) => {
  const { page, visit, close } = await examReady(browser, timer, small)
  await otherSaves(page, visit, 'records', { assessment: '別の画面のA。' })
  await writeHeld(page, async () => {
    await field(page, 'P').fill('この画面のP。')
    await button(page, '内容を確かめて確定する').click()
  })
  const notice = page.getByText(/まだ確定へ進んでいません。/)
  await expect(notice).toBeVisible({ timeout: 15_000 })
  await stopHolding(page)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(await page.evaluate(() => document.activeElement?.textContent ?? ''), '止めたときは、知らせへ移す').toContain('まだ確定へ進んでいません。')
  await expect(field(page, 'A')).toHaveValue('別の画面のA。')
  const mark = soapPane(page).getByText(/^別の画面の内容（\d\d:\d\d）$/)
  await expect(mark, '場面：取り込んだ A に印がある').toBeVisible()
  await field(page, 'A').click()
  await page.keyboard.press('End')
  // 英数字で打つ：日本語の文字は、キー入力でなく文字の差し込みとして届き、フォーカスが移っていても前の欄に入ってしまう
  await page.keyboard.type(' HbA1c 7.2', { delay: 40 })
  await expect(mark, '場面：書き始めると、印が外れる').toHaveCount(0)
  await expect(field(page, 'A')).toBeFocused()
  await expect(field(page, 'A')).toHaveValue('別の画面のA。 HbA1c 7.2')
  await shot(page, 'typed-after-stop')
  await close()
})
