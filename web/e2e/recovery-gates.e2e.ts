// #1643（リスクA：復元した環境の記録と、職員を入れる門・患者番号の門）の、画面の大きさと書きかけの分。1366×660 で全部が見えるか。
// 【実装前の受入テスト】qa が実装より先に、実装者とは別に書いた。実装がないので、今は失敗する。
// 照らしたもの：#1643 の【画面の設計】7節の E-1・E-3・E-5・E-6（1人分）・E-7 と、【画面の設計の確かめ】（architect）。
// 通し試験は1つのDBを分け合うので、DB を本当に「戻した環境」にはできない（ほかの試験がログインできなくなる）。そのため、
//   セッションの environment、ログインの 403、登録の 409 だけを page.route で差し替える。サーバーが本当にそう答えることは
//   tests/Zero.Api.Tests/Access/Issue1643*.cs、状態ごとの文の出し分けは web/src/shell/recoveryGates.issue1643.acceptance.test.tsx。
// 架空のデータだけを使う。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'
import { button, expectSeen, main, nav, openExam, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, wordsSeen } from './support/nutrition.ts'

const small = { width: 1366, height: 660 }
const RESTORED_TO = '2026-12-30T17:00:00Z'
const T_TEXT = '2026/12/31 02:00' // 日本時間では翌日
const OPEN_BADGE = `戻した環境：${T_TEXT} の時点`
const REVIEW_BADGE = '使い始める前の確かめ中'
const NOT_OPEN = [
  'いまは、確かめを行う管理者だけがログインできます。この ZERO は、使い始める前の確かめが終わっていません。いつ使えるようになるかは、管理者に尋ねてください。',
  '確かめを行う管理者は、パスワードとワンタイムコードを入れ直してください。',
]
const OPEN_WINDOW = [
  `この ZERO は、${T_TEXT} の時点の内容に戻した環境です。`,
  'この時刻より後に入れた内容は、戻したときに失われました。記録、処方、アレルギー、検査結果、予約、患者の登録などです。見えるのは、その後に入れ直したものだけです。',
  'この時刻より後に直した内容は、直す前に戻りました。取消した記録や処方、中止した薬、取り消した検査結果の結び付けが、有効なものとして見えることがあります。',
  'この時刻より後に渡した処方箋は、まだ刷っていないように見えます。',
  'この時刻より後の受診があった患者は、紙の控えも確かめてください。控えの場所は、管理者に尋ねてください。',
]
/** 見直し中の窓の文の全体（出る順）。T が分からないときは、時刻の代わりの文と、止まりの文が加わる。 */
const reviewWindow = (known: boolean) => [
  'いまは、職員と権限の見直しだけができます。患者の画面は開けません。ほかの職員はログインできません。',
  known ? `戻した時点：${T_TEXT}` : '戻した時点：分かっていません',
  known ? 'この時刻より後に' : '戻した時点より後に',
  '行った職員の変更は、元に戻っています。無効・利用停止、職種の変更、パスワードと認証アプリの鍵の再設定です。後から登録した職員は、いなくなっています。画面では見分けられません。人事の記録などと照らして、［職員の管理］で直してください。',
  '直せない職種があるときは、その職員の利用を停止してください。1人でできます。承認できる管理者がそろってから、職種を直して停止を解除します。管理者が1人だけのときは、運用者に伝えてください。運用者の操作で、1人でも直せるようになります。',
  ...(known ? [] : ['この状態では、運用者も始める操作ができません。先に運用者に伝えてください。']),
  '済んだら、ZERO を動かしている運用者に伝えてください。運用者の操作で、全員がログインできるようになります。この画面も終わり、ログインし直します。',
]
const CLOSED_ON_OPEN = [
  'いまは、新しい患者を登録できません。これまでに渡した患者番号の確かめが終わっていないためです。',
  '新しい患者は紙で受け付け、管理者に知らせてください。登録済みの患者の受付と診療は続けられます。',
]
const CLOSED_ON_SEND = [
  '登録していません。いまは新しい患者を登録できません。これまでに渡した患者番号の確かめが終わっていないためです。',
  'この患者は紙で受け付け、管理者に知らせてください。登録済みの患者の受付と診療は続けられます。',
  '入力は残っていますが、画面がロックされると消えます。紙に控えてください。登録できるようになったら、［登録する］を押してください。',
]

type Environment = { phase: 'reviewing' | 'open'; restoredTo: string | null } | null
const problemBody = (type: string, more: object = {}) => ({ contentType: 'application/problem+json', body: JSON.stringify({ type: `urn:zero:problem:${type}`, title: '架空の答え', ...more }) })

/** セッションの応答（問い合わせとログイン）の environment だけを差し替える。ほかは本物のサーバーの答え。 */
async function pretend(page: Page, environment: Environment): Promise<void> {
  await page.route(/\/api\/auth\/(session|login)$/, async (route) => {
    const response = await route.fetch()
    const text = await response.text()
    if (!response.ok() || !text.startsWith('{')) return route.fulfill({ response, body: text })
    await route.fulfill({ response, json: { ...(JSON.parse(text) as object), environment } })
  })
}
/** 文が全部、画面の中にあり、何にも覆われていない。 */
async function expectWords(root: Locator, words: readonly string[]): Promise<void> {
  for (const text of words) expect.soft(await wordsSeen(root, text), text).toBe(true)
}
/** words が窓の文の全体か（段落と箇条書きをつなぐと words になる）を照らしてから、全部が見えるかを見る。文を足したのに、ここへ足し忘れると落ちる。 */
async function expectWholeWindow(dialog: Locator, words: readonly string[]): Promise<void> {
  expect((await dialog.locator('p, li').allTextContents()).join(''), '窓の文の全体').toBe(words.join(''))
  await expectWords(dialog, words)
}
const badgeOf = (page: Page, name: string) => page.getByRole('banner').getByRole('button', { name, exact: true })

test('#1643 E-1：「セッションが終了しました」と出ている状態で、ログインが 403 environment-not-open になっても、理由の2段落と［ログイン］の全部が 1366×660 で見える', async ({ page }) => {
  await page.setViewportSize(small)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await page.route('**/api/**', (route) =>
    route.request().url().endsWith('/api/auth/login') ? route.fulfill({ status: 403, ...problemBody('environment-not-open') }) : route.fulfill({ status: 401, body: '' }))
  await button(nav(page), '受付一覧').click()
  const form = page.getByRole('form', { name: 'ログイン' })
  await expect(form).toBeVisible()
  await expect(page.getByText('セッションが終了しました')).toBeVisible()
  for (const [label, value] of [['医療機関コード', 'kakuu-01'], ['利用者ID', 'dev-clerk'], ['パスワード', 'Kakuu-Pass-1643'], ['ワンタイムコード', '123456']] as const) await form.getByLabel(label).fill(value)
  await form.getByRole('button', { name: 'ログイン', exact: true }).click()

  const body = page.locator('body')
  await expect(body).toContainText(NOT_OPEN[0]!)
  await expect(form.getByLabel('パスワード')).toBeFocused()
  await expectWords(body, NOT_OPEN)
  await expectSeen('E-1 ', [['［ログイン］', form.getByRole('button', { name: 'ログイン', exact: true })]])
})

test('#1643 E-3：全員が使う段（open）では、医師・看護師・管理栄養士・医事職員・管理者の帯1に、T の入った札が全部見える。医師は受付一覧と診察画面の両方。environment が null なら出ない', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '試験 札子', '1961-05-06', uniqueKana())
  await expect(clerk.page.getByRole('banner')).not.toContainText('戻した環境') // 始めからの環境（差し替えなし）
  for (const userId of ['dev-doctor', 'dev-nurse', 'dev-dietitian', 'dev-clerk', 'dev-admin'] as DevUserId[]) {
    const staff = userId === 'dev-clerk' ? clerk : await staffPage(browser, userId)
    await pretend(staff.page, { phase: 'open', restoredTo: RESTORED_TO })
    await staff.page.setViewportSize(small)
    await staff.page.reload()
    await expectSeen(`${userId} `, [['札', badgeOf(staff.page, OPEN_BADGE)]])
    if (userId === 'dev-doctor') {
      await startExamination(staff.page, v)
      await openExam(staff.page, v)
      await expectSeen('診察画面 ', [['札', badgeOf(staff.page, OPEN_BADGE)]])
    }
    if (staff !== clerk) await staff.close()
  }
  await clerk.close()
})

test('#1643 E-5：診察の記録を書きかけたまま、札をキーボードで押すと、窓の文の全体と［閉じる］が 1366×660 で見える。書きかけは残り、閉じると札にフォーカスが戻る', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '試験 書子', '1962-06-07', uniqueKana())
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await pretend(doctor.page, { phase: 'open', restoredTo: RESTORED_TO })
  await doctor.page.setViewportSize(small)
  await doctor.page.reload()
  await startExamination(doctor.page, v)
  await openExam(doctor.page, v)
  const subjective = doctor.page.getByLabel('S（患者の訴え）')
  await subjective.fill('架空の訴え（書きかけ）')

  const badge = badgeOf(doctor.page, OPEN_BADGE)
  await badge.focus()
  await doctor.page.keyboard.press('Enter')
  const dialog = doctor.page.getByRole('dialog', { name: '戻した環境について' })
  await expect(dialog).toBeVisible()
  await expectWholeWindow(dialog, OPEN_WINDOW)
  await expectSeen('E-5 ', [['［閉じる］', button(dialog, '閉じる')]])
  await button(dialog, '閉じる').press('Enter')
  await expect(dialog).toHaveCount(0)
  await expect(badge).toBeFocused()
  await expect(subjective).toHaveValue('架空の訴え（書きかけ）')
  await doctor.close()
})

for (const [name, restoredTo] of [
  ['T あり', RESTORED_TO],
  ['T 不明', null],
] as [string, string | null][]) {
  // 見直し役の権限に絞ったセッションは作れないので、ここで確かめるのは窓の大きさと始まる画面だけ（左の列と読む口は画面の試験）。
  test(`#1643 E-5・E-6（1人分）：見直し中（${name}）は「職員の管理」から始まり、札の窓の文の全体と［閉じる］が 1366×660 で見える`, async ({ browser }) => {
    const admin = await staffPage(browser, 'dev-admin')
    await pretend(admin.page, { phase: 'reviewing', restoredTo })
    await admin.page.setViewportSize(small)
    await admin.page.reload()
    await expect(admin.page.getByRole('heading', { level: 1 })).toContainText('職員の管理')
    const badge = badgeOf(admin.page, REVIEW_BADGE)
    await expectSeen('E-6 ', [['札', badge]])
    await badge.focus()
    await admin.page.keyboard.press('Enter')
    const dialog = admin.page.getByRole('dialog', { name: '使い始める前の確かめ' })
    await expect(dialog).toBeVisible()
    await expectWholeWindow(dialog, reviewWindow(restoredTo !== null))
    await expectSeen('E-5 ', [['［閉じる］', button(dialog, '閉じる')]])
    await button(dialog, '閉じる').press('Enter')
    await expect(badge).toBeFocused()
    await admin.close()
  })
}

test('#1643 E-7：開いた時点の知らせと、全部の欄を埋めた 409 の後・［別人として登録する］からの 409 の後の知らせの全体と［登録する］が 1366×660 で見え、入力が残る', async ({ page }) => {
  await page.setViewportSize(small)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const candidate = { patientId: '00000000-0000-4000-8000-000000001643', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false, lastVisitDate: null }
  const answers = [
    problemBody('patient-number-not-confirmed'),
    problemBody('duplicate-candidates', { candidates: [candidate], truncated: false, visitInfoAvailable: false }),
    problemBody('patient-number-not-confirmed'),
  ]
  await page.route('**/api/patients/registration-status', (route) => route.fulfill({ json: { accepting: false } }))
  await page.route('**/api/patients', (route) => (route.request().method() === 'POST' ? route.fulfill({ status: 409, ...answers.shift()! }) : route.fallback()))
  await button(nav(page), '新しい患者を登録する').click()
  const area = main(page)
  await expect(area).toContainText(CLOSED_ON_OPEN[0]!)
  await expectWords(area, CLOSED_ON_OPEN)

  const typed: [string, string][] = [['氏名（漢字またはアルファベット）*', '試験 花子'], ['氏名（カナ）*', 'シケン ハナコ'], ['生年月日*', '19900202'], ['郵便番号', '0000000'], ['住所', '架空県架空市花見台九丁目八番七号 架空ハイツ第二別館 一〇二号室'], ['電話番号', '00000000000']]
  for (const [label, value] of typed) await area.getByLabel(label, { exact: true }).fill(value)
  await area.getByRole('radio', { name: '女' }).check()
  const kept = await Promise.all(typed.map(([label]) => area.getByLabel(label, { exact: true }).inputValue()))
  const submit = button(area, '登録する')
  const expectStopped = async (at: string) => {
    await expect(area).toContainText(CLOSED_ON_SEND[0]!)
    await expectWords(area, CLOSED_ON_SEND)
    await expect(area.getByText('新しい患者を登録できません'), `${at}：知らせは1つ`).toHaveCount(1)
    await expectSeen(at, [['［登録する］', submit]])
    for (const [i, [label]] of typed.entries()) expect.soft((await area.getByLabel(label, { exact: true }).inputValue()).replace(/[-/\s]/g, ''), `${at}：${label}`).toBe(kept[i]!.replace(/[-/\s]/g, ''))
    await expect(area.getByRole('radio', { name: '女' })).toBeChecked()
  }
  await submit.click()
  await expectStopped('409 の後 ')
  await submit.click()
  // 候補の画面が出た直後1秒の押しは受けない（#820 の画面の設計6節）ので、読む間を置いてから押す（patients.e2e.ts と同じ）。
  await expect(button(page, '別人として登録する')).toBeVisible()
  await page.waitForTimeout(1200)
  await button(page, '別人として登録する').click()
  await expectStopped('候補を見た後の 409 の後 ')
})
