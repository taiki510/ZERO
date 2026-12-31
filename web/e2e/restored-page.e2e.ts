// 実装前の受入テスト（#1402。リスクA。テスト担当）の通し試験：「戻る」で離れた画面が「進む」でブラウザの記憶から復元されたとき（bfcache）。NFR-012・HZ-112。
//   - 復元の後、セッションを確かめ終わるまで、前の利用者の患者と入力が、ページの文字（innerText・題名）と欄の値に見えない（応答が遅い・サーバーに届かないときも）
//   - 別の利用者がログインしていた・ログアウトされていたら、残らない。同じ利用者なら、確かめている表示のままにならない
//
// Playwright は既定で bfcache を止める（--disable-back-forward-cache。#1385 の動作確認の E1）。止まったままだと「進む」はふつうの読み込みになり、
// 患者が見えないので、何も直さなくても通ってしまう。そこで、このファイルだけ：
//   1. フル版の Chromium（channel: 'chromium'）を、その指定を外して起動する（playwright.config.ts は変えない）
//   2. どの試験も、pageshow の persisted が真だったこと（復元が起きたこと）を先に照らす（untilRestored）。ブラウザは、離れた画面を記憶から捨てることがある
//      （手元で3回に1回ほど。ブラウザの答えた理由は IgnoreEventAndEvict。画面の作りでなく道具の側の事情と見ているが、原因は確かめていない）ので、
//      起きなかった回は、何も照らさずに新しいタブで場面を作り直す。8回とも起きなければ落とす。復元が起きた回の失敗は、やり直さない
// 見ていないもの：復元の瞬間に描かれる絵。ブラウザは、離れる前に最後に描いた絵を一瞬出すことがあり、ページの中からは読めない
// （PR #1413 の動作確認の M1。その絵に患者が出る作りの版でも、ここの4件は通った）。そちらは leave-cover.e2e.ts が、離れる前に描くコマが覆われていることで守る。
// 画面の状態の組み合わせ（ロック中・別の医療機関・遅れて届く答え・順番の入れ替え）は web/src/shell/restoredPage.acceptance.test.tsx。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e restored-page（CI は ci.yml の e2e）。
import type { Browser, Page } from '@playwright/test'
import { apiHeaders, appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { apiOk, band, button, main, nav, openExam, prepareVisit, rowOf, sameDay, staffPage, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 }, channel: 'chromium', launchOptions: { ignoreDefaultArgs: ['--disable-back-forward-cache'] } })

const typed = '架空の書きかけ'
const loginForm = (page: Page) => page.getByRole('form', { name: 'ログイン' })
const checking = (page: Page) => page.getByText('ログインの状態を確かめています…')
const patientTexts = (v: Visit) => [v.name, v.kana, v.number, typed]

type Seen = { /** 復元された回数（この URL の画面だけ）。 */ restored: number; /** 復元の後に、ページの文字を読んだコマの数。 */ frames: number; /** 復元の後に、ページの文字か欄の値として見えた患者の文字・入力と、最初に見えたコマ。 */ leaks: Record<string, number> }
const storeKey = 'zero-test-1402'

/**
 * 復元の後の、ページの文字（innerText・題名）と欄の値を、コマごとに読む（描かれた絵は読まない）。ページを開く前に呼ぶ。
 * 応答が速いと、復元の後に見えている時間は0.05秒ほどなので、外から見に行く方法（getByText など）では見逃す。
 * 記録は sessionStorage に置く：直し方が「ページを読み込み直す」でも、読み込み直した後のページから読めるように。
 */
async function watchRestores(page: Page, texts: string[]): Promise<void> {
  await page.addInitScript(
    ({ key, words }) => {
      if (location.search !== '') return // 戻った先の画面（/?before）の復元は数えない
      const read = () => JSON.parse(sessionStorage.getItem(key) ?? '{"restored":0,"frames":0,"leaks":{}}') as Seen
      const look = () => {
        const seen = read()
        seen.frames += 1
        // innerText は、描かれていない（display: none・visibility: hidden）文字を含まない
        const boxes = [...document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')].filter((b) => b.checkVisibility({ visibilityProperty: true }))
        const shown = `${document.title}\n${document.body?.innerText ?? ''}\n${boxes.map((b) => b.value).join('\n')}`
        for (const word of words) if (shown.includes(word)) seen.leaks[word] ??= seen.frames
        sessionStorage.setItem(key, JSON.stringify(seen))
        requestAnimationFrame(look)
      }
      window.addEventListener('pageshow', (event) => {
        if (!event.persisted) return
        const seen = read()
        sessionStorage.setItem(key, JSON.stringify({ ...seen, restored: seen.restored + 1 }))
        requestAnimationFrame(look)
      })
      if (read().restored > 0) requestAnimationFrame(look) // 復元の後に読み込み直したページ
    },
    { key: storeKey, words: texts },
  )
}
const seenOf = (page: Page) => page.evaluate((key) => JSON.parse(sessionStorage.getItem(key) ?? '{"restored":0,"frames":0,"leaks":{}}') as Seen, storeKey)

/** 「進む」の後に、復元が本当に起きたか。起きていなければ、続きの「見えない」は何も確かめないことになる。 */
const wasRestored = (page: Page): Promise<boolean> =>
  expect.poll(() => seenOf(page).then((s) => s.restored).catch(() => 0), { timeout: 3000 }).toBeGreaterThan(0).then(() => true, () => false)
/** 場面を新しいタブで作り、復元が起きた回で最後まで確かめる。scene は、復元が起きなかったら false を返して何も照らさない。 */
async function untilRestored(browser: Browser, scene: (page: Page) => Promise<boolean>): Promise<void> {
  for (let attempt = 1; attempt <= 8; attempt++) {
    const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
    await restrictToApp(context)
    context.setDefaultTimeout(20_000)
    const done = await scene(await context.newPage())
    await context.close()
    if (done) return
  }
  throw new Error('画面がブラウザの記憶から一度も復元されなかった（pageshow の persisted が真にならない。bfcache が無効か、画面が記憶に入らない作り）。この試験は何も確かめていない')
}
/** 復元の後に読んだどのコマでも、患者も入力も、ページの文字と欄の値に見えていない。描かれた絵は見ていないので、復元の瞬間に古い絵が出ても、ここでは落ちない（leave-cover.e2e.ts）。 */
async function expectNeverShown(page: Page, when: string): Promise<void> {
  await expect.poll(() => seenOf(page).then((s) => s.frames).catch(() => 0), { message: `${when}：ページの文字を読んでいない` }).toBeGreaterThan(5)
  expect((await seenOf(page)).leaks, `${when}：復元の後に、前の患者か入力が、ページの文字か欄の値に見えた（値は、最初に見えたコマ）`).toEqual({})
}
/** 画面のどこにも（隠した所にも）、保存領域・URL・履歴にも残っていない。 */
async function expectNothingLeft(page: Page, v: Visit): Promise<void> {
  const left = await page.evaluate(
    () => document.title + document.body.textContent + [...document.querySelectorAll('input, textarea')].map((e) => (e as HTMLInputElement).value).join() + JSON.stringify([decodeURIComponent(location.href), history.state, { ...localStorage }]),
  )
  for (const text of [...patientTexts(v), v.patientId, v.encounterId]) expect(left, `前の利用者の「${text}」が残っている`).not.toContain(text)
}

/** 戻る先のある履歴（/?before → /）で、ログイン画面を開く。別のタブも、ログインの前からログイン画面を開いておく。 */
async function openTwoTabs(page: Page, v: Visit): Promise<Page> {
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(loginForm(other)).toBeVisible()
  await watchRestores(page, patientTexts(v))
  await page.goto('/?before')
  await expect(loginForm(page)).toBeVisible()
  await page.goto('/')
  return other
}
const openPreinterview = async (page: Page, v: Visit) => {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(band(page), '予診を開く').click()
  const box = page.getByRole('textbox', { name: '聞き取り' })
  await box.click()
  await page.keyboard.type(typed)
  await expect(box).toHaveValue(typed)
  return box
}
/** 「戻る」で離れる。確かめの窓（#1363）が出たら「離れる」を選ぶ。出た窓は、試験の終わりまで数える。 */
async function goBack(page: Page): Promise<void> {
  await page.evaluate(() => void setTimeout(() => history.back(), 0))
  await expect.poll(() => new URL(page.url()).search).toBe('?before')
}
const goForward = async (page: Page): Promise<void> => {
  await page.evaluate(() => void setTimeout(() => history.forward(), 0))
  await expect.poll(() => new URL(page.url()).search).toBe('')
}
/**
 * セッションの問い合わせの応答を、release まで止める。asked は問い合わせの回数。
 * everyApi は、ほかの API の応答も一緒に止める（サーバー全体が遅い場面）。別の利用者がログインした後は、これが要る：復元された業務画面は、
 * 見えなくしたままでも読み直すことがあり（離れる前の読みが終わっていない・前の読みから15秒以上）、その要求をサーバーが別の利用者のものとして
 * 断ると、画面はセッションの答えを待たずにログイン画面になる（session-user-match.md 4.2）。確かめ中の表示を待つ間に、そうならないようにする（#1531）。
 */
async function holdSession(page: Page, options: { everyApi?: boolean } = {}): Promise<{ asked: () => number; release: () => void }> {
  let release: () => void = () => undefined
  let gate: Promise<void> | null = new Promise((resolve) => (release = resolve))
  let asked = 0
  const held = (path: string) => (options.everyApi === true ? path.startsWith('/api/') : path === '/api/auth/session')
  await page.route((url) => held(url.pathname), async (route) => {
    if (new URL(route.request().url()).pathname === '/api/auth/session') asked += 1
    if (gate !== null) await gate
    await route.fallback().catch(() => undefined)
  })
  return {
    asked: () => asked,
    release: () => {
      gate = null
      release()
    },
  }
}
const countDialogs = (page: Page): string[] => {
  const asked: string[] = []
  page.on('dialog', (d) => {
    asked.push(d.type())
    void d.accept()
  })
  return asked
}
const visitFor = async (clerk: Page) => prepareVisit(clerk, '架空 復元子', '1959-07-08', uniqueKana())

test('#1402 受入条件1（ページの文字と欄の値だけ。復元の瞬間に描かれる絵は見ない）・2・4（別の利用者。予診の入力あり、応答が遅い）・HZ-112：「戻る」で離れ、別のタブで医師がログインした後に「進む」で記憶から復元されても、看護師の患者と入力は、その後のどのコマの文字と欄の値にも見えず、確かめた後も残らない', async ({ browser, page: clock }) => {
  await sameDay(clock, 480_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await visitFor(clerk.page)
  await clerk.close()
  await untilRestored(browser, async (page) => {
    const other = await openTwoTabs(page, v)
    await loginByScreen(page, 'dev-nurse')
    const asked = countDialogs(page)
    await openPreinterview(page, v)
    await goBack(page)
    expect(asked, '準備：入力があるので、離れる前の確かめが1回出る').toEqual(['beforeunload'])
    await loginByScreen(other, 'dev-doctor')

    await page.bringToFront()
    const session = await holdSession(page, { everyApi: true })
    await goForward(page)
    if (!(await wasRestored(page))) return false
    await expect(checking(page)).toBeVisible()
    await page.waitForTimeout(1500)
    await expectNeverShown(page, '応答を待つ間')
    expect(session.asked(), 'セッションを尋ね直していない').toBeGreaterThan(0)

    session.release()
    await expect(checking(page)).toHaveCount(0)
    // ログイン画面（利用者が替わった知らせ）か、読み込み直した医師の業務画面。どちらでも、前の患者は残らない
    await expect(loginForm(page).or(page.getByRole('banner').filter({ hasText: '医師' }))).toBeVisible()
    await page.waitForTimeout(1000)
    await expectNeverShown(page, '確かめた後')
    await expectNothingLeft(page, v)
    expect(asked, '復元の後に、ブラウザの確かめが出た').toEqual(['beforeunload'])
    // 医師の画面は使え続け、看護師の書きかけは記録されていない
    expect(((await apiOk(other, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Json[]).length).toBe(0)
    await expect(other.getByRole('banner')).toContainText('医師')
    return true
  })
})

test('#1402 受入条件1（ページの文字と欄の値だけ。復元の瞬間に描かれる絵は見ない）・2・4（未ログイン。診察を開いただけ、応答は速い）・HZ-112：別のタブでログアウトした後に「進む」で復元されても、医師の患者は、その後のどのコマの文字と欄の値にも見えず、ログイン画面になる', async ({ browser, page: clock }) => {
  await sameDay(clock, 480_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  await untilRestored(browser, async (page) => {
    const v = await visitFor(clerk.page) // 診察は1つの受付で1回しか始められないので、場面ごとに作る
    const other = await openTwoTabs(page, v)
    await loginByScreen(page, 'dev-doctor')
    await startExamination(page, v)
    await openExam(page, v)
    await expect(main(page)).toContainText(v.name)
    await goBack(page)
    const out = await other.request.post('/api/auth/logout', { headers: { ...(await apiHeaders(other)), 'Content-Type': 'application/json' }, data: '{}' })
    expect(out.status(), '準備：ログアウト').toBeLessThan(300)

    await goForward(page)
    if (!(await wasRestored(page))) return false
    await expect(loginForm(page)).toBeVisible()
    await page.waitForTimeout(500)
    await expectNeverShown(page, 'ログイン画面になるまでと、その後')
    await expectNothingLeft(page, v)
    return true
  })
  await clerk.close()
})

test('#1402 受入条件1（ページの文字と欄の値だけ。復元の瞬間に描かれる絵は見ない）・4（別の利用者。サーバーに届かない）・HZ-112：確かめられないまま「進む」で復元されても、前の利用者の患者と入力は、文字と欄の値に見えないまま。何も出ない画面にもならない', async ({ browser, page: clock }) => {
  await sameDay(clock, 480_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await visitFor(clerk.page)
  await clerk.close()
  await untilRestored(browser, async (page) => {
    const other = await openTwoTabs(page, v)
    await loginByScreen(page, 'dev-nurse')
    countDialogs(page)
    await openPreinterview(page, v)
    await goBack(page)
    await loginByScreen(other, 'dev-doctor')

    await page.bringToFront()
    await page.route((url) => url.pathname.startsWith('/api/'), (route) => route.abort('connectionrefused'))
    await goForward(page)
    if (!(await wasRestored(page))) return false
    await page.waitForTimeout(3000)
    await expectNeverShown(page, 'サーバーに届かない間')
    expect((await page.evaluate(() => document.body.innerText)).trim(), '何も出ない画面になった').not.toBe('')
    return true
  })
})

test('#1402 受入条件1（ページの文字と欄の値だけ。復元の瞬間に描かれる絵は見ない）・3・4（同じ利用者。残すか読み直すかは web-shell.md に書く）：確かめ終わるまでは文字と欄の値に見えず、確かめた後は業務画面が使える。患者と入力は、両方残るか両方残らない。残るなら、正しい受付に1回だけ記録できる', async ({ browser, page: clock }) => {
  await sameDay(clock, 480_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await visitFor(clerk.page)
  await clerk.close()
  await untilRestored(browser, async (page) => {
    await (await openTwoTabs(page, v)).close()
    await loginByScreen(page, 'dev-nurse')
    const asked = countDialogs(page)
    const box = await openPreinterview(page, v)
    await goBack(page)

    const session = await holdSession(page)
    await goForward(page)
    if (!(await wasRestored(page))) return false
    await expect(checking(page)).toBeVisible()
    await page.waitForTimeout(500)
    await expectNeverShown(page, '応答を待つ間')
    session.release()

    await expect(checking(page)).toHaveCount(0)
    await expect(page.getByRole('banner')).toContainText('看護師')
    await expect(nav(page)).toBeVisible()
    expect(asked, '復元の後に、ブラウザの確かめが出た').toEqual(['beforeunload'])
    const preinterviews = async () => ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Json[]).length
    if ((await box.count()) === 0) {
      // 残さない作り：受付一覧から始まり、患者も入力も残らない
      await expect(page.getByRole('heading', { name: '受付一覧', exact: true })).toBeVisible()
      await expect(page.getByRole('region', { name: '開いている患者' })).not.toContainText(v.number)
      expect(await page.evaluate(() => document.body.textContent + [...document.querySelectorAll('input, textarea')].map((e) => (e as HTMLInputElement).value).join())).not.toContain(typed)
      expect(await preinterviews()).toBe(0)
      return true
    }
    await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(v.number)
    await expect(box).toHaveValue(typed)
    // ボタンは form の外の、本体の下に留めた帯にある（#1362）
    await button(page.getByRole('group', { name: '予診の記録の操作' }), /記録する$/).click()
    await expect.poll(preinterviews, { message: '残った入力を、その受付に記録できない' }).toBe(1)
    return true
  })
})
