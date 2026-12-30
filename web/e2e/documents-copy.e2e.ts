// 文書の写しの窓の通し試験（#550。docs/specs/documents.md 20.8・20.10・20.17・30節）。
// 画面の試験（web/src/documents/documentsCopy*.test.tsx）は偽のサーバーで動くので、ここでは、本物のサーバーの紙で「見せていない印の載った紙は刷らない」ことと、紙（A4）、窓の大きさを確かめる。
// 印刷の画面は開かず、window.print を差し替えて回数だけ数える。架空の患者・値だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e documents-copy（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { closePrint, countPrints, detail, expectSeen, finalized, list, LONG_BIRTH, openCounter, patientOf, prints, secondVersion, seen, SIZES, squeeze } from './support/documentsCounter.ts'
import { isoToday } from './support/documents.ts'
import { apiOk, button, nav, own, prepareLongPatient, prepareVisit, recordBody, sameDay, staffPage, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

const COPY = '写しを印刷する'
const window_ = (page: Page) => page.getByRole('dialog', { name: /の写しを印刷する$/ })
const notice = (page: Page) => page.locator('[data-focus="notice"]')
/** 続けての押しを受けない間（pressGuard.ts の guardMs）が過ぎるのを待つ。 */
const afterGuard = (page: Page) => page.waitForTimeout(1100)

/** 看護師が、その受付の予診の体重を訂正する。 */
async function correctWeight(nurse: Page, v: Visit, weight: number): Promise<void> {
  type Pre = { preinterviewId: string; versionNumber: number; measuredAt: string; measurements: { itemId: string; unit: string; value: number }[] }
  const [pre] = (await apiOk(nurse, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Pre[]
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  const item = items.find((i) => i.standardKind === 'body_weight')!
  await apiOk(nurse, 'POST', `/api/preinterviews/${pre!.preinterviewId}/corrections`, {
    ...own(v), requestId: crypto.randomUUID(), expectedVersionNumber: 1, reason: '架空の打ち間違い', measuredAt: pre!.measuredAt, measurements: [{ itemId: item.itemId, unit: item.unit, value: weight, confirmOutOfRange: false }],
  })
}
/** ［写しを印刷する］を押し、送った本文と応答の紙を返す。 */
async function runCopy(page: Page): Promise<{ body: Json; paper: { pageCount: number; pages: (Json & { copyText: string; lines: { text: string }[] })[] } }> {
  const [response] = await Promise.all([page.waitForResponse((r) => r.url().endsWith('/prints') && r.request().method() === 'POST'), button(window_(page), COPY).click()])
  expect(response.status()).toBe(201)
  return { body: response.request().postDataJSON() as Json, paper: ((await response.json()) as { paper: { pageCount: number; pages: (Json & { copyText: string; lines: { text: string }[] })[] } }).paper }
}

test('HZ-588・DOC-V20・V15（写しの分。この流れだけ）：写しの窓を開いた後に予診の体重が訂正されると、本物のサーバーが返した「※」の付いた紙は刷らずに、変わった印を知らせて確かめ直させる。確かめ直すと、「写し」と「※」の載った紙が A4 で出て、画面は紙に写らず、刷った記録が医師に見える。前の版は、右の面のその版のボタンから刷る', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { v, doctor, documentId, versionId } = await finalized(browser, (clerk) => prepareVisit(clerk, '架空 写花子', '1957-05-06', uniqueKana()), '架空の目標の文')
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordBody(nurse.page, v, { body_height: '158.0', body_weight: '64.2' })
  const m = doctor.page
  const second = await secondVersion(m, v, documentId, versionId, '架空の直した目標', true)
  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await expect(detail(m)).toContainText('架空の直した目標')
  await button(m, COPY).click()
  const dialog = window_(m)
  await expect(dialog).toContainText('64.2')
  await expect(dialog).toContainText('刷る内容（全 1枚）')
  await expect(dialog.getByRole('radio', { checked: true })).toHaveCount(0)
  await expect(button(dialog, COPY)).toBeDisabled()
  await snap(m, 'document-copy-window')

  // 窓を開いている間に、体重が訂正された
  await correctWeight(nurse.page, v, 58.4)
  await nurse.close()
  await dialog.getByRole('radio', { name: '紹介・情報提供' }).check()
  const first = await runCopy(m)
  expect(first.body).toMatchObject({ versionId: second, printKind: 'copy', purpose: 'referral' })
  expect(first.paper.pages.flatMap((p) => p.lines).map((l) => l.text)).toContain('※出所が訂正された')
  await expect(dialog).toContainText('変わった印：体重に「※出所が訂正された」が付きました。')
  await expect(dialog).toContainText('今の値：58.4 kg')
  await expect(dialog.getByRole('radio', { name: '紹介・情報提供' })).toBeChecked()
  expect(await prints(m), '見せていない印の載った紙で、印刷の画面を開いた').toBe(0)
  await expect(m.locator('#document-print')).toBeEmpty()
  await expect.poll(() => m.evaluate(() => document.activeElement?.textContent ?? ''), { message: 'フォーカスが知らせにない' }).toContain('変わった印')
  await snap(m, 'document-copy-marks-changed')

  // 確かめ直して刷る
  await afterGuard(m)
  const { body, paper } = await runCopy(m)
  expect(body.requestId).not.toBe(first.body.requestId)
  await expect.poll(() => prints(m), { message: '印刷の画面を1回開く' }).toBe(1)
  await m.emulateMedia({ media: 'print' })
  const text = await seen(m)
  for (const words of ['写し', '※出所が訂正された', '体重', '64.2', v.name]) expect(text, `紙に「${words}」がない`).toContain(squeeze(words))
  await expect(m.locator('#root')).toBeHidden()
  expect(text, 'アプリの画面が紙に写る').not.toMatch(/ログアウト|印刷の目的|今の値/)
  await m.emulateMedia({ media: null })
  // pdf() は本物の afterprint を出す（印刷の画面を閉じたのと同じ）。画面の表示に戻してから作る
  const pdf = (await m.pdf({ preferCSSPageSize: true })).toString('latin1')
  expect(pdf.match(/\/Type\s*\/Page[^s]/g), '紙の枚数').toHaveLength(paper.pageCount)
  const [, width, height] = /\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]/.exec(pdf)!
  expect([Math.round(Number(width)), Math.round(Number(height))], 'A4 縦').toEqual([595, 842])

  // 印刷の画面を閉じると、窓も閉じ、交付の窓へは進まない
  await expect(m.getByRole('dialog')).toHaveCount(0)
  await expect(m.locator('#document-print')).toBeEmpty()
  await expect(notice(m)).toContainText('療養計画書 第2版の写しの印刷を記録し（目的：紹介・情報提供）、印刷の画面を開きました')
  await expect(notice(m)).toBeFocused()
  await expect(detail(m)).toContainText(/写しを刷った記録：.+（紹介・情報提供）、.+（紹介・情報提供）/) // 紙を出さなかった1回目の記録も残る
  await expect(list(m), '写しは、渡した記録に数えない').toContainText('未交付')

  // 前の版
  const old = button(m, '第1版の写しを印刷する')
  await old.click()
  await expect(dialog).toContainText('訂正済み（第2版に置き換え）')
  await expect(dialog).toContainText('架空の目標の文')
  await dialog.getByRole('radio', { name: '開示の求め' }).check()
  const before = await runCopy(m)
  expect(before.body).toMatchObject({ versionId, purpose: 'disclosure_request' })
  expect(before.paper.pages[0]!.copyText).toContain('訂正済み（第2版に置き換え）')
  await closePrint(m)
  await expect(m.getByRole('region', { name: '前の版' })).toContainText(/写しを刷った記録：.+（開示の求め）/)
  await snap(m, 'document-copy-old-version')
  await doctor.close()
})

test('DOC-V6・V-47（写しの窓の分）：最も長い氏名・10枚の紙・別の患者の値2件で、開いた直後・最後まで送った後・送っている間・結果が分からない間・印が3件以上変わった後に、患者・版の状態・知らせ・2つのボタンが送らずに見える。前の版が3つでも右の面からはみ出さず、帯のボタンは1段に収まる。文書を開いた直後の右の面では、今の版の「出所が訂正された」と紙の中身の始まりが、送らずに見える', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const { v, doctor, documentId, versionId } = await finalized(browser, prepareLongPatient, '架空の長い目標の文。'.repeat(40), '架空の長い行動の文。'.repeat(40))
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordBody(nurse.page, v, { body_height: '158.0', body_weight: '64.2' })
  await nurse.close()
  const m = doctor.page
  let latest = versionId
  for (const n of [2, 3, 4]) latest = await secondVersion(m, v, documentId, latest, `架空の第${n}版の目標`, true)

  // 確定した医師の氏名が最も長い場合（一覧の応答だけを替える）
  const LONG_DOCTOR = '架空 五郎左衛門尉之介長政ノ守藤原朝臣'
  await m.route(new RegExp(`/patients/${v.patientId}/documents(\\?|$)`), async (route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { documents: { versions: { finalizedByName: string; copies: Json[] }[] }[] }
    for (const row of json.documents.flatMap((d) => d.versions)) {
      row.finalizedByName = LONG_DOCTOR
      row.copies = [1, 2].map((n) => ({ printNumber: n, purpose: 'disclosure_request', printedAt: new Date().toISOString(), printedByName: LONG_DOCTOR }))
    }
    await route.fulfill({ response, json })
  })
  await openCounter(m, v)
  const old = m.getByRole('region', { name: '前の版' })
  await expect(old.getByRole('button')).toHaveCount(3)
  const buttonTops = () => button(m, COPY).evaluate((e) => [...e.parentElement!.querySelectorAll('button')].map((b) => Math.round(b.getBoundingClientRect().top)))
  for (const size of [...SIZES, { width: 1920, height: 1080 }]) {
    await m.setViewportSize(size)
    expect(await detail(m).evaluate((e) => e.scrollWidth - e.clientWidth), `右の面 ${size.width}×${size.height}：横にはみ出した`).toBeLessThanOrEqual(0)
    for (const n of [3, 2, 1]) {
      const target = button(old, `第${n}版の写しを印刷する`)
      await target.scrollIntoViewIfNeeded()
      await expectSeen(`前の版 ${size.width}×${size.height}：`, [[`第${n}版のボタン`, target]])
    }
    expect(new Set(await buttonTops()).size, `帯 ${size.width}：ボタンが折れた`).toBe(1)
  }
  await m.setViewportSize(SIZES[0])
  await snap(m, 'documents-old-versions')

  // 本物の応答から、10枚の紙と、別の患者の値だった2件を作る
  type Page_ = Json & { lines: { label: string; text: string; isState: boolean }[] }
  type Paper = Json & { pageCount: number; pages: Page_[] }
  let copyPaper: Paper | null = null
  await m.route(new RegExp(`/documents/${documentId}/versions/`), async (route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { copyPaper: Paper; fields: (Json & { fieldKey: string; source: Json | null })[] }
    const weight = json.fields.find((f) => f.fieldKey === 'weight')!
    weight.source = { ...weight.source!, sourceState: 'unlinked' }
    Object.assign(json.fields.find((f) => f.fieldKey === 'hba1c')!, {
      value: '7.4', source: { ...weight.source, sourceKind: 'lab_result', sourceRowId: crypto.randomUUID(), sourceId: crypto.randomUUID(), itemName: 'HbA1c', value: '7.4', unit: '%', measuredAt: null, collectedOn: '2026-11-20', sourceState: 'unlinked' },
    })
    const page0 = json.copyPaper.pages[0]!
    const marked = page0.lines.flatMap((l) => (l.label === '体重' || l.label === 'HbA1c' ? [l, { label: '', text: '※別の患者の値だった', isState: true }] : [l]))
    json.copyPaper = { ...json.copyPaper, pageCount: 10, pages: Array.from({ length: 10 }, (_, i) => ({ ...page0, lines: marked, pageText: `${i + 1} / 10ページ` })) }
    copyPaper = json.copyPaper
    await route.fulfill({ response, json })
  })
  await button(m, COPY).click()
  const dialog = window_(m)
  await expect(dialog).toContainText('刷る内容（全 10枚）')
  const content = dialog.getByRole('region', { name: '写しの内容' })
  const measure = async (time: string, cancel: RegExp, action: string | RegExp, more: [string, Locator][]) => {
    for (const size of SIZES) {
      await m.setViewportSize(size)
      const at = `写しの窓 ${time} ${size.height}：`
      const items: [string, Locator][] = [...patientOf(dialog, v.name, v.number, LONG_BIRTH), ['版の状態', dialog.getByText('最新', { exact: true })], ['やめる側のボタン', dialog.getByRole('button', { name: cancel })], ['実行のボタン', button(dialog, action)], ...more]
      expect.soft(await content.evaluate((e) => e.clientHeight), `${at}内容の高さ`).toBeGreaterThanOrEqual(96)
      await expectSeen(at, items)
      await content.evaluate((e) => e.scrollTo({ top: e.scrollHeight }))
      await expectSeen(`${at}最後まで送った後 `, items)
      await expectSeen(`${at}最後まで送った後 `, [['印刷の設定の文', content.getByText(/^印刷の画面で、用紙「A4」/)]])
      await content.evaluate((e) => e.scrollTo({ top: 0 }))
    }
    await m.setViewportSize(SIZES[0])
  }
  await measure('開いた直後', /^やめる$/, COPY, [['印刷できない理由', dialog.getByText(/^印刷できない理由：/)]])
  await snap(m, 'document-copy-unlinked')
  await dialog.getByRole('radio', { name: '開示の求め' }).check()
  await expect(dialog.getByRole('checkbox')).toHaveCount(2)
  const checkAll = async () => {
    for (const box of await dialog.getByRole('checkbox').all()) await box.check()
  }
  await checkAll()

  // 応答が届かない（送っている間 → 結果が分からない）
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  const printUrl = /\/prints$/
  await m.route(printUrl, async (route) => {
    await gate
    await route.abort()
  })
  await button(dialog, COPY).click()
  await measure('送っている間', /^閉じる$/, /印刷を記録しています/, [['進み具合', dialog.getByRole('status')]])
  release()
  const UNKNOWN = '印刷の記録ができたか分かりません。紙は出ていません。'
  await expect(dialog).toContainText(UNKNOWN)
  await measure('結果が分からない間', /^閉じる$/, 'もう一度試す', [['知らせ', dialog.getByText(UNKNOWN)]])
  await snap(m, 'document-copy-unknown')
  await m.unroute(printUrl)

  // 確かめ直すと、印が4件変わった紙が届く
  const STATES = ['※出所が訂正された', '※取り込めていない訂正あり', '※写した元が訂正された', '※新しい版に変わった']
  await m.route(printUrl, async (route) => {
    const paper = structuredClone(copyPaper!)
    const reference = `${documentId.slice(0, 8)}-${documentId.slice(-4)}-9`.toUpperCase()
    paper.pages.forEach((p, i) => {
      Object.assign(p, { referenceText: reference, issuedText: '出力 2026/12/30 10:20' })
      if (i === 0) p.lines = p.lines.flatMap((l) => (l.label.startsWith('達成の目標') ? [l, ...STATES.map((text) => ({ label: '', text, isState: true }))] : [l]))
    })
    await route.fulfill({ status: 200, json: { printId: crypto.randomUUID(), printNumber: 9, printedAt: new Date().toISOString(), paper } })
  })
  await button(dialog, 'もう一度試す').click()
  const changed = dialog.getByText(/^変わった印：.*達成の目標に「※出所が訂正された」が付きました。.*ほか 2件。/)
  await expect(changed).toBeVisible()
  await expect(dialog.getByRole('checkbox', { checked: true })).toHaveCount(0)
  await measure('印が3件以上変わった後', /^やめる$/, COPY, [['変わった印', changed], ['続きの文', dialog.getByText(/もう一度確かめて、写しが要るなら印刷してください。/)], ['印刷できない理由', dialog.getByText(/^印刷できない理由：/)]])
  await snap(m, 'document-copy-many-marks')
  await expect(m.locator('#document-print')).toBeEmpty()
  await button(dialog, 'やめる').click()
  await expect(button(m, COPY), '窓を閉じたら、押したボタンへ戻る').toBeFocused()

  // 前の版が3つある文書の、今の版の体重が後から訂正された：文書を開き直した直後（右の面を送らない）
  await m.unroute(new RegExp(`/documents/${documentId}/versions/`))
  await m.unroute(printUrl)
  const again = await staffPage(browser, 'dev-nurse')
  await correctWeight(again.page, v, 58.4)
  await again.close()
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await expect(old.getByRole('button')).toHaveCount(3)
  const mark = detail(m).getByText(/^出所が訂正された：.*今の値：58\.4 kg/)
  for (const size of [...SIZES].reverse()) {
    await m.setViewportSize(size)
    await expectSeen(`右の面 ${size.width}×${size.height}：`, [['今の版の知らせ', mark], ['紙の中身の1行目', detail(m).getByRole('table').getByRole('row').first()]])
    expect(await detail(m).evaluate((e) => [e, ...e.querySelectorAll('*')].every((x) => x.scrollTop === 0)), '測る前に右の面が送られていた').toBe(true)
    await snap(m, `documents-old-versions-and-mark-${size.height}`)
  }
  await doctor.close()
})

test('DOC-V15（写しの紙の分）：写し・訂正版・氏名と生年月日の登録の変化の文が全部出て、氏名が2行になる紙でも、本文は38段で、頭・本文・足のどの字も切れず、紙の外に出ない', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const register = async (clerk: Page, patientId: string, change: Json) => {
    const now = await apiOk(clerk, 'GET', `/api/patients/${patientId}`)
    await apiOk(clerk, 'POST', `/api/patients/${patientId}/demographics-versions`, {
      expectedVersionId: (now.demographicsVersion as Json).versionId, reason: '架空の登録の直し', name: now.name, nameKana: now.nameKana, birthDate: now.birthDate, sex: now.sex, postalCode: now.postalCode, address: now.address, phone: now.phone, ...change,
    })
  }
  const { v, doctor, documentId, versionId } = await finalized(browser, async (clerk) => {
    const made = await prepareLongPatient(clerk)
    const name = '架空 長名前春子左衛門尉之介長政ノ守藤原朝臣架空ノ末子ノ三代目'
    await register(clerk, made.patientId, { name })
    return { ...made, name }
  }, '架空の目標の文')
  const m = doctor.page
  const second = await secondVersion(m, v, documentId, versionId, Array.from({ length: 60 }, (_, i) => `架空の目標${i + 1}`).join('\n'))
  await secondVersion(m, v, documentId, second)
  const clerk = await staffPage(browser, 'dev-clerk')
  await register(clerk.page, v.patientId, { name: '架空 改姓春子', birthDate: '1958-03-15' })
  await clerk.close()

  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await button(m, '第2版の写しを印刷する').click()
  await window_(m).getByRole('radio', { name: '紹介・情報提供' }).check()
  const { paper } = await runCopy(m)
  await expect.poll(() => prints(m)).toBe(1)
  const first = paper.pages[0]!
  expect(first.patientNameLines, 'この試験の前提：氏名が2行').toHaveLength(2)
  expect(paper.pageCount).toBeGreaterThan(1)
  for (const p of paper.pages) expect(p).toMatchObject({ copyText: expect.stringContaining('訂正済み（第3版に置き換え）'), registrationChangeText: '※確定の後に、氏名と生年月日の登録が変わった', correctionText: expect.stringContaining('訂正版') })
  expect(first.lines, '本文の段の数（20.11）').toHaveLength(38)

  await m.emulateMedia({ media: 'print' })
  const measured = await m.locator('#document-print').evaluate((root) =>
    [...root.children].map((sheet) => {
      const s = sheet.getBoundingClientRect()
      const [head, body, foot] = [...sheet.children] as HTMLElement[]
      const mm = (px: number) => Math.round((px * 254) / 96) / 10
      return {
        head: mm(head!.getBoundingClientRect().height), body: mm(body!.clientHeight), lines: mm(body!.scrollHeight), foot: mm(s.bottom - foot!.getBoundingClientRect().bottom),
        cut: [head!, body!, foot!, ...body!.querySelectorAll<HTMLElement>('span'), ...head!.querySelectorAll<HTMLElement>('p')].filter((e) => e.scrollWidth > e.clientWidth + 1 && e.clientWidth > 0 || e.getBoundingClientRect().right > s.right + 1).map((e) => (e.textContent ?? '').slice(0, 30)),
      }
    }),
  )
  for (const page_ of measured) {
    expect(page_.cut, '列か紙からはみ出した字').toEqual([])
    expect(page_.lines, '本文の段が枠からあふれた').toBeLessThanOrEqual(page_.body)
    expect(page_.foot, '足が紙の下の余白に入った').toBeGreaterThanOrEqual(11.9)
  }
  await closePrint(m)
  await doctor.close()
})

test('HZ-588・DOC-V20（写した元の分。訂正と取消の組だけ）：A から B、B から C へ写した計画で、B が訂正され A が取消されると、C の写しの窓の「確定の後に変わったこと」に、本物のサーバーの知らせが2つとも、1回ずつ出る', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const { v, doctor, template, documentId: a, versionId: a1 } = await finalized(browser, (clerk) => prepareVisit(clerk, '架空 連写子', '1957-05-06', uniqueKana()), '架空の写す目標')
  const m = doctor.page
  /** sourceVersionId の版の目標を写した計画を確定する。 */
  const copiedPlan = async (sourceVersionId: string) => {
    const { documentId, revision } = await apiOk(m, 'POST', `/api/encounters/${v.encounterId}/documents`, { requestId: crypto.randomUUID(), patientId: v.patientId, templateId: template.templateId })
    const numbers = { ...own(v), versionNumber: 1, attemptNumber: 1 }
    const empty = (fieldKey: string) => ({ fieldKey, value: null, valueDate: null, source: null })
    const saved = await apiOk(m, 'PUT', `/api/documents/${String(documentId)}/draft`, {
      ...numbers, expectedRevision: revision, entryDate: isoToday(), planRound: { kind: 'initial', number: null }, correctionReason: null,
      fields: [{ fieldKey: 'main_disease', selected: [] }, empty('weight'), empty('hba1c'), { fieldKey: 'goal', text: '' }, { fieldKey: 'behavior_goal', text: '' }, { fieldKey: 'achievement', text: '' }],
    })
    const copied = await apiOk(m, 'POST', `/api/documents/${String(documentId)}/draft/copies`, { ...numbers, expectedRevision: saved.revision, sourceVersionId, fieldKeys: ['goal'], overwrite: [] })
    expect(copied.notCopied).toEqual([])
    const done = await apiOk(m, 'POST', `/api/documents/${String(documentId)}/finalize`, { ...numbers, requestId: crypto.randomUUID(), expectedRevision: copied.revision, acknowledged: [] })
    return { documentId: String(documentId), versionId: String(done.versionId) }
  }
  const b = await copiedPlan(a1)
  const c = await copiedPlan(b.versionId)
  await secondVersion(m, v, b.documentId, b.versionId)
  await apiOk(m, 'POST', `/api/documents/${a}/cancellation`, { ...own(v), requestId: crypto.randomUUID(), versionId: a1, reason: '架空の取消の理由' })

  await openCounter(m, v)
  await list(m).locator(`[data-document="${c.documentId}"]`).getByRole('button', { name: '療養計画書' }).click()
  await expect(detail(m)).toContainText('架空の写す目標')
  await button(m, COPY).click()
  const changes = window_(m).getByRole('region', { name: '確定の後に変わったこと' })
  await expect(changes.getByText(/^写した元が訂正された：.* の療養計画書は第2版になりました。$/)).toHaveCount(1)
  await expect(changes.getByText(/^写した元の療養計画書（.*）が取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。$/)).toHaveCount(1)
  await expect(changes, '直接の元の同じ知らせを、もう1回出している').not.toContainText('に訂正されました')
  for (const state of ['※写した元が訂正された', '※写した元が取消された']) await expect(window_(m)).toContainText(state)
  await snap(m, 'document-copy-chained')
  await doctor.close()
})
