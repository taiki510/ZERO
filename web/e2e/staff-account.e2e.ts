// #84 実装G2（自分のアカウント SM7・P7。リスクA）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/staff-administration.md 20.2・20.9・20.13・20.14 と、#84 の【画面の設計】実装G2 のコメントの7節。
//   - 本物のサーバー：知らせを読んで記録する、自分のパスワードを変える、無操作のロック（SM-V10）
//   - 決まった応答：帯1の段（SM-V9 の後半）、書きかけの記録が残る（SM-V9 の前半）、2度押し（SM-V14）、見え方（7節の2行）
// ほかの状態は画面の試験（web/src/staff/account*.acceptance.test.tsx）と API の試験（Issue84NoticeTests.cs・PasswordTests.cs）。職員・患者はすべて架空。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e staff-account
import type { Browser, Locator, Page } from '@playwright/test'
import { unlockByScreen, type DevUserId } from './support/devApp.ts'
import { loginAs, makeStaff, retire } from './support/madeStaff.ts'
import { api, apiOk, button, main, prepareVisit, sameDay, staffPage, suffix, uniqueKana, type Json, type Staff } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const accountButton = (page: Page) => page.getByRole('banner').getByRole('button', { name: /^自分のアカウント/ })
const account = (page: Page) => page.getByRole('dialog', { name: '自分のアカウント' })
const recordButtons = (page: Page) => account(page).getByRole('button', { name: /^この日の\d+件を確かめたと記録する$/ })
const focused = (page: Page) => page.evaluate(() => document.activeElement?.tagName)
async function openAccount(page: Page): Promise<Locator> {
  await accountButton(page).click()
  await expect(account(page)).toBeVisible()
  await expect(account(page)).not.toContainText('知らせを読み込んでいます…')
  return account(page)
}
async function openPassword(page: Page): Promise<{ current: Locator; next: Locator; submit: Locator }> {
  await button(account(page), 'パスワードを変える').click()
  const current = account(page).getByLabel('今のパスワード', { exact: true })
  await expect(current).toBeFocused()
  return { current, next: account(page).getByLabel(/^新しいパスワード/), submit: account(page).getByRole('button', { name: '変える', exact: true }) }
}
/** 使い終わったら必ず閉じる、職員ごとのブラウザの枠。 */
async function withStaff(browser: Browser, run: (open: (user: DevUserId, clientNow?: Date) => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user, clientNow) => {
      const staff = await staffPage(browser, user, clientNow)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

/** 入れたパスワードが、画面・欄の値・ブラウザの保存領域・アドレスのどこにもない。 */
async function nothingLeft(page: Page, when: string, ...secrets: string[]): Promise<void> {
  const places = await page.evaluate(() => ({
    画面: document.documentElement.outerHTML, 欄の値: Array.from(document.querySelectorAll('input, textarea')).map((e) => (e as HTMLInputElement).value).join('\n'),
    保存領域: JSON.stringify([{ ...localStorage }, { ...sessionStorage }]), アドレス: location.href + JSON.stringify(history.state),
  }))
  for (const [place, text] of Object.entries(places)) for (const secret of secrets) expect(text.includes(secret), `${when}：${place}にパスワードが残っている`).toBe(false)
}

// ---- 決まった応答 ----

const person = (userId: string, displayName: string) => ({ userId, displayName })
const mamoru = person('mamoru', '架空 守')
let made = 0
const notice = (occurredAt: string, over: Json = {}): Json => ({
  kind: 'password_reset', id: `00000000-0000-4000-8000-${String(++made).padStart(12, '0')}`, action: null, occurredAt, audience: 'self', actorKind: 'user', performedBy: mamoru, requestedBy: null, approvedBy: null,
  target: person('dev-doctor', '架空 医師'), before: null, after: null, settingKey: null, reason: null, trustedSource: null, acknowledged: false, ...over,
})
/** 知らせの3つの口だけを決まった中身にする。記録の応答は delay だけ遅らせる。 */
async function serveNotices(page: Page, items: Json[], delay = 0): Promise<{ acks: Json[] }> {
  const sent = { acks: [] as Json[] }
  await page.unrouteAll({ behavior: 'ignoreErrors' })
  await page.route(/\/api\/auth\/notices(\/count|\/ack)?$/, async (route) => {
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/count')) return route.fulfill({ json: { unacknowledged: items.filter((i) => i.acknowledged !== true).length, pendingApprovals: null } })
    if (!path.endsWith('/ack')) return route.fulfill({ json: { items } })
    const body = route.request().postDataJSON() as { items: { id: string }[] }
    sent.acks.push(body)
    for (const i of items) if (body.items.some((b) => b.id === i.id)) i.acknowledged = true
    if (delay > 0) await new Promise((r) => setTimeout(r, delay))
    return route.fulfill({ json: { acknowledged: body.items.length } })
  })
  return sent
}

test('SM-V9（本物のサーバー）：登録された医師のログインの直後に、帯1に知らせの件数が出る。だれが行ったかを読み、記録すると0件になって、読み直しても戻らない。同じ画面で自分のパスワードを変えると、ほかの端末のログインだけが終わる', async ({ browser }) => {
  test.setTimeout(240_000)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const [first, second, third] = [1, 2, 3].map((n) => `Kakuu-Pass-${suffix()}${n}a`) as [string, string, string]
    const doctor = await makeStaff(admin, 'account', '架空 知新', ['physician'])
    const sessions: Staff[] = []
    try {
      const mine = await loginAs(browser, doctor, first)
      sessions.push(mine)
      const page = mine.page
      await expect(accountButton(page)).toHaveText('自分のアカウント（知らせ 3件）')
      await expect(page.getByRole('dialog')).toHaveCount(0)
      const box = await openAccount(page)
      await expect(box).toContainText(doctor.userId)
      for (const text of ['架空 管理者（dev-admin）が、あなたの仮のパスワードを出しました。', '架空 管理者（dev-admin）が、あなたの認証アプリを登録しました。', 'あなたの職種が変わりました：職種なし → 医師（申請と承認：架空 管理者（dev-admin））。', '理由：架空の着任'])
        expect((await box.innerText()).replace(/\s/g, '')).toContain(text.replace(/\s/g, ''))

      // 日付をまたぐと2日分になるので、残りがなくなるまで1日ずつ押す
      for (let left = await recordButtons(page).count(); left > 0; left--) {
        await expect(recordButtons(page)).toHaveCount(left)
        await page.waitForTimeout(700) // 2度押しを受けない間
        await recordButtons(page).first().click()
        await expect(recordButtons(page)).toHaveCount(left - 1)
      }
      await expect(box).toContainText('件を確かめたと記録しました（')
      await expect(box).toContainText('確かめていない知らせはありません。')
      await expect(accountButton(page)).toHaveText('自分のアカウント')
      expect((await apiOk(page, 'GET', '/api/auth/notices/count')).unacknowledged).toBe(0)
      await page.reload()
      await expect(accountButton(page)).toHaveText('自分のアカウント')

      // ほかの人（登録した管理者）には、この医師の知らせは出ない
      await openAccount(admin)
      await expect(account(admin)).not.toContainText(doctor.userId)

      const other = await loginAs(browser, { ...doctor, password: first })
      sessions.push(other)
      await openAccount(page)
      const fields = await openPassword(page)
      await fields.current.fill(third)
      await fields.next.fill(second)
      await fields.submit.click()
      await expect(account(page)).toContainText('パスワードを変えられませんでした。今のパスワードが違うか、失敗が続いたため、今は変えられません。')
      await expect(fields.current).toBeFocused()
      await nothingLeft(page, '断られた後', second, third)
      expect((await api(other.page, 'GET', '/api/auth/session')).status, '断られたのに、ほかの端末のログインが終わった').toBe(200)

      await fields.current.fill(first)
      await fields.next.fill(second)
      await fields.submit.click()
      await expect(account(page)).toContainText('ほかの端末のログインは終わりました。')
      await expect(fields.current).toHaveCount(0)
      expect(await focused(page)).not.toBe('BODY')
      await nothingLeft(page, '変えた後', first, second)
      expect((await api(other.page, 'GET', '/api/auth/session')).status).toBe(401)
      expect((await api(page, 'GET', '/api/auth/session')).status, '自分のこの画面は続けて使える').toBe(200)
      expect((await api(page, 'POST', '/api/auth/password', { currentPassword: second, newPassword: third })).status, '画面で入れた新しいパスワードに変わっている').toBe(204)
    } finally {
      for (const s of sessions) await s.close()
      await retire(admin, doctor.userId)
    }
  })
})

test('SM-V9（1366×660。医師、知らせ2件、SOAP を書きかけ）：診察画面で開いて閉じても、画面は移らず、書きかけの記録が残る', async ({ browser, page: idle }) => {
  await sameDay(idle, 180_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const visit = await prepareVisit(clerk, '架空 記録子', '1961-05-06', uniqueKana())
    const doctor = await open('dev-doctor')
    await doctor.setViewportSize({ width: 1366, height: 660 })
    await serveNotices(doctor, [notice('2026-12-25T09:20:00+00:00'), notice('2026-12-25T09:24:00+00:00')])
    await doctor.reload()
    const row = doctor.getByRole('row').filter({ hasText: visit.number })
    await row.click()
    await row.press('Enter')
    await button(doctor.locator('body'), '診察を始める').click()
    const subjective = doctor.getByRole('region', { name: '記録（SOAP）' }).getByRole('textbox', { name: /^S（/ })
    await expect(subjective).toBeFocused()
    await subjective.fill('架空の訴えの書きかけ')
    await expect(accountButton(doctor)).toHaveText('自分のアカウント（知らせ 2件）')
    expect(await hiddenBecause(accountButton(doctor))).toBeNull()
    for (const how of ['閉じる', 'Escape'] as const) {
      const box = await openAccount(doctor)
      await expect(box).toContainText('確かめていない知らせ（2件）')
      if (how === 'Escape') await doctor.keyboard.press('Escape')
      else await button(box, how).click()
      await expect(doctor.getByRole('dialog'), '保存していない入力の確かめも出ない').toHaveCount(0)
      await expect(subjective).toHaveValue('架空の訴えの書きかけ')
      await expect(accountButton(doctor)).toBeFocused()
    }
    await expect(doctor.getByRole('banner')).toContainText(visit.name)
  })
})

test('SM-V9（帯1。1366、知らせ2件）：ふつうの氏名なら1段に入り、氏名が20字・40字で職種が3つでは氏名と職種の文字だけが折り返し、文字もボタンも切れない。知らせがあるときだけ注意の形（2px の破線）', async ({ browser }) => {
  await withStaff(browser, async (open) => {
    const page = await open('dev-doctor')
    const names = ['システムの状態', /^自分のアカウント/, 'ロック', 'ログアウト'] as const
    const buttons = () => names.map((name) => page.getByRole('banner').getByRole('button', typeof name === 'string' ? { name, exact: true } : { name }))
    const product = page.getByRole('banner').getByText('ZERO（試作・架空データ専用）')
    /** 文字の行の数。 */
    const lines = (target: Locator) =>
      target.evaluate((el) => {
        const range = document.createRange()
        range.selectNodeContents(el)
        return new Set(Array.from(range.getClientRects()).filter((r) => r.width > 0).map((r) => Math.round(r.top / 4))).size
      })
    const border = () => accountButton(page).evaluate((el) => [getComputedStyle(el).borderTopStyle, getComputedStyle(el).borderTopWidth])
    const twenty = '架空　長名前左衛門尉子孫太郎兵衛之助右衛'
    const forty = '架空　長名前左衛門尉子孫太郎兵衛之助右衛門佐渡守春日之丞権兵衛宗右衛門弥次郎左近'
    expect([[...twenty].length, [...forty].length]).toEqual([20, 40])
    for (const [name, roles, count] of [['架空 医師', ['physician'], 2], ['架空 医師', ['physician'], 0], [twenty, ['physician', 'nurse', 'clerk'], 2], [forty, ['physician', 'nurse', 'clerk'], 2]] as const) {
      const at = `${name.length}字・${roles.length}職種・${count}件`
      await serveNotices(page, Array.from({ length: count }, () => notice('2026-12-25T09:20:00+00:00')))
      await page.route('**/api/auth/session', async (route) => {
        const response = await route.fetch()
        await route.fulfill({ response, json: { ...((await response.json()) as Json), displayName: name, roles } })
      })
      await page.reload()
      await expect(accountButton(page)).toHaveText(count === 0 ? '自分のアカウント' : `自分のアカウント（知らせ ${count}件）`)
      await expect(page.getByRole('banner')).toContainText(name)
      for (const b of buttons()) {
        expect.soft(await hiddenBecause(b), `${at}：${await b.innerText()} が切れている`).toBeNull()
        expect.soft(await lines(b), `${at}：${await b.innerText()} が折り返している`).toBe(1)
      }
      expect.soft(await lines(product), `${at}：「試作・架空データ専用」が折り返している`).toBe(1)
      for (const text of [name, ...(roles.length === 3 ? ['医師', '看護師', '医事職員'] : ['医師'])]) expect.soft(await unseen(page.getByRole('banner'), text), `${at}：「${text}」の全部が見えない`).toBeNull()
      expect.soft(await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth), `${at}：横にはみ出している`).toBeLessThanOrEqual(0)
      const xs = await Promise.all(buttons().map(async (b) => (await b.boundingBox())!))
      expect.soft(xs.map((x) => x.x), `${at}：ボタンの並び`).toEqual(xs.map((x) => x.x).toSorted((a, b) => a - b))
      if (roles.length === 1) {
        const middles = [...xs, (await product.boundingBox())!, (await page.getByRole('banner').getByText(`利用者：${name}`).boundingBox())!].map((x) => x.y + x.height / 2)
        expect.soft(Math.max(...middles) - Math.min(...middles), `${at}：1段に入っていない`).toBeLessThanOrEqual(8)
      }
      if (count > 0) expect.soft(await border(), at).toEqual(['dashed', '2px'])
      else expect.soft((await border())[0], at).not.toBe('dashed')
    }
  })
})

test('SM-V10・ロックの後に秘密の値が残らない（本物のサーバー）：パスワードを入れかけのまま放置すると、60秒ごとの件数の読み直しが続いていても、決まった時間でロックされる。読み直さずに解いても、対話は閉じ、欄は空', async ({ browser }) => {
  test.setTimeout(180_000)
  await withStaff(browser, async (open) => {
    const page = await open('dev-nurse', new Date())
    let polls = 0
    page.on('response', (r) => {
      if (new URL(r.url()).pathname === '/api/auth/notices/count') polls++
    })
    await openAccount(page)
    const fields = await openPassword(page)
    const [current, next] = ['Kakuu-Pass-Mae71', 'Kakuu-Pass-Ato82']
    await fields.current.fill(current)
    await fields.next.fill(next)
    const seconds = Number((await apiOk(page, 'GET', '/api/auth/session')).idleTimeoutSeconds)
    const lock = page.getByRole('dialog', { name: '画面ロック' })
    // 一度に飛ばすと、読み直しの刻みがまとまって1回になる。読み直しの間隔ずつ進め、その間に読み直しが起きたことも照らす
    let minutes = 0
    for (; (minutes + 1) * 60 < seconds; minutes++) {
      const before = polls
      await page.clock.runFor(60_000)
      await expect.poll(() => polls, { message: `${minutes + 1}分めに件数を読み直していない` }).toBeGreaterThan(before)
      await expect(lock).toHaveCount(0)
    }
    expect(minutes, '読み直しを1回も挟まずにロックした').toBeGreaterThan(0)
    await page.clock.runFor(65_000)
    await expect(lock).toBeVisible()
    await expect(account(page)).toHaveCount(0)
    await nothingLeft(page, 'ロックの後', current, next)
    await expect.poll(async () => (await apiOk(page, 'GET', '/api/auth/session')).locked).toBe(true)

    await unlockByScreen(page, 'dev-nurse')
    await expect(lock).toHaveCount(0)
    await expect(account(page)).toHaveCount(0)
    await openAccount(page)
    const again = await openPassword(page)
    await expect(again.current).toHaveValue('')
    await expect(again.next).toHaveValue('')
    await nothingLeft(page, '解いた後', current, next)
  })
})

/** 1回目の押しから gap ms を過ぎ、押した日が消えて次の日のボタンが先頭に来たら、すぐその中央を押す（覆いがあれば覆いに当たる）。経過の時間を返す。 */
const pressNextDay = (page: Page, gap: number) =>
  page.evaluate(
    (wanted) =>
      new Promise<number>((done) => {
        const buttons = () => Array.from(document.querySelectorAll<HTMLButtonElement>('[role="dialog"] button, dialog button')).filter((b) => /この日の\d+件を確かめたと記録する/.test(b.textContent ?? ''))
        const before = buttons().length
        document.addEventListener(
          'click',
          () => {
            const start = performance.now()
            const look = () => {
              const now = buttons()
              if (performance.now() - start < wanted || now.length === 0 || now.length >= before) return void requestAnimationFrame(look)
              const r = now[0]!.getBoundingClientRect()
              ;(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2) as HTMLElement | null)?.click()
              done(performance.now() - start)
            }
            requestAnimationFrame(look)
          },
          { capture: true, once: true },
        )
        document.documentElement.dataset.e2eReady = 'yes'
      }),
    gap,
  )

test('SM-V14（知らせの記録。3日分、100ms・200ms の間隔で2回）：応答が先に返っても後に返っても、次の日の知らせを、見ないまま記録しない。次の日のボタンが押した場所に来た場合も同じ。フォーカスは body に落ちない', async ({ browser }) => {
  await withStaff(browser, async (open) => {
    const page = await open('dev-doctor')
    const run = async (delay: number, press: (first: () => Promise<void>) => Promise<number>, when: string): Promise<number> => {
      const days = [notice('2026-12-25T09:20:00+00:00'), notice('2026-12-24T09:20:00+00:00'), notice('2026-12-23T09:20:00+00:00')]
      const sent = await serveNotices(page, days, delay)
      await page.reload()
      await openAccount(page)
      await expect(recordButtons(page)).toHaveCount(3)
      const at = (await recordButtons(page).first().boundingBox())!
      const elapsed = await press(() => page.mouse.click(at.x + at.width / 2, at.y + at.height / 2))
      if (elapsed > 300) return elapsed
      await expect(account(page), when).toContainText('2026/12/25（金）の1件を確かめたと記録しました（')
      await page.waitForTimeout(800)
      expect(sent.acks, when).toEqual([{ items: [{ kind: 'password_reset', id: days[0]!.id }] }])
      await expect(recordButtons(page)).toHaveCount(2)
      expect(await focused(page), when).not.toBe('BODY')
      return elapsed
    }
    // 同じ場所を2回
    for (const [delay, gap] of [[0, 100], [0, 200], [150, 100], [600, 200]] as const)
      await run(delay, async (first) => {
        await first()
        await page.waitForTimeout(gap)
        await first()
        return 0
      }, `同じ場所。応答 ${delay}ms・間隔 ${gap}ms`)
    // 知らせの文の長さによっては、次の日のボタンが、ちょうど押した場所に来る。配置によらずに確かめるため、応答が先に返った後の次の日のボタンの位置を押す
    for (const gap of [100, 200]) {
      let elapsed = Infinity
      // 混んでいて2度押しの間隔（300ms まで）に収まらなかった回は、数えずにやり直す
      for (let tries = 0; tries < 8 && elapsed > 300; tries++)
        elapsed = await run(0, async (first) => {
          const second = pressNextDay(page, gap)
          await page.waitForFunction(() => document.documentElement.dataset.e2eReady === 'yes')
          await first()
          return second
        }, `次の日のボタンの位置。間隔 ${gap}ms`)
      expect(elapsed, '2度押しの間隔に収まる回がなかった（この環境では確かめられない）').toBeLessThanOrEqual(300)
    }
  })
})

test('SM-V14（知らせの記録。1366×660、10日分）：上の2日を残して3日目を記録すると、次の日の知らせの文と理由まで見える所で止まる。Enter を約1.5秒押し続けても、次の日は記録されない', async ({ browser }) => {
  await withStaff(browser, async (open) => {
    const page = await open('dev-doctor')
    await page.setViewportSize({ width: 1366, height: 660 })
    const days = Array.from({ length: 10 }, (_, i) => notice(`2026-12-${25 - i}T09:20:00+00:00`, { reason: `架空の理由${i + 1}つ目` }))
    const sent = await serveNotices(page, days)
    await page.reload()
    await openAccount(page)
    await expect(recordButtons(page)).toHaveCount(10)
    await recordButtons(page).nth(2).focus()
    // 押している間、ブラウザは keydown（repeat）を出し続ける
    await page.keyboard.down('Enter')
    for (let i = 0; i < 45; i++) {
      await page.waitForTimeout(33)
      await page.keyboard.down('Enter')
    }
    await page.keyboard.up('Enter')
    await expect(account(page)).toContainText('2026/12/23（水）の1件を確かめたと記録しました（')
    expect(sent.acks, '押し続けただけで、次の日が記録された').toHaveLength(1)
    await expect(recordButtons(page).nth(2), '次に古い日のボタンへ移る').toBeFocused()
    for (const text of ['2026/12/22（火）', '架空の理由4つ目']) expect.soft(await unseen(account(page), text), `次の日の「${text}」が見えない`).toBeNull()
    expect.soft(await hiddenBecause(recordButtons(page).nth(2)), '次の日のボタンが切れている').toBeNull()
    await page.keyboard.press('Enter')
    await expect.poll(() => sent.acks.length, '離してから押し直した Enter は受ける').toBe(2)
  })
})

const uncertain = 'パスワードを変えられたか、確かめられませんでした。新しいパスワードに変わっているかもしれません。もう一度変えるときは、まず前のパスワードを「今のパスワード」に入れ、変えられなければ新しいほうを入れてください。'

test('7節（パスワードの節。1366×660、管理者、知らせ10件、最も長い失敗の文）：開いた直後も失敗の後も、注意・2つの欄・条件・失敗の文・［変える］が、送らずに同時に見える', async ({ browser }) => {
  await withStaff(browser, async (open) => {
    const page = await open('dev-admin')
    await page.setViewportSize({ width: 1366, height: 660 })
    await serveNotices(page, Array.from({ length: 10 }, (_, i) => notice(`2026-12-${25 - Math.floor(i / 2)}T09:2${i}:00+00:00`)))
    await page.route('**/api/auth/password', (route) => route.abort('connectionreset'))
    await page.reload()
    await expect(accountButton(page)).toHaveText('自分のアカウント（知らせ 10件）')
    await openAccount(page)
    const { current, next, submit } = await openPassword(page)
    const seen = async (when: string, ...texts: string[]) => {
      for (const [name, target] of [['今のパスワードの欄', current], ['新しいパスワードの欄', next], ['［変える］', submit], ['［やめる］', button(account(page), 'やめる')]] as const) expect.soft(await hiddenBecause(target), `${when}：${name}の全部が見えない`).toBeNull()
      for (const text of ['あなたが出した承認待ちの申請は、承認できなくなります。', '条件：8〜128文字で、英字と数字を含み、', ...texts]) expect.soft(await unseen(account(page), text), `${when}：「${text.slice(0, 16)}」の全部が見えない`).toBeNull()
    }
    await seen('開いた直後')
    await current.fill('Kakuu-Pass-Mae71')
    await next.fill('Kakuu-Pass-Ato82')
    await submit.click()
    await expect(account(page)).toContainText('確かめられませんでした。')
    await expect(current).toBeFocused()
    await seen('失敗の後', uncertain)
  })
})

test('7節（知らせの文。1366×660、氏名40字・利用者ID64字の行った人、理由500文字（改行あり）、IPv6 の接続元）：横に切れず、送れば最初から最後まで読める。改行も残る', async ({ browser }) => {
  await withStaff(browser, async (open) => {
    const page = await open('dev-doctor')
    await page.setViewportSize({ width: 1366, height: 660 })
    const long = person(`ck-${'nagai-riyousha-id.'.repeat(4)}`.slice(0, 64), '架空　長名前左衛門尉子孫太郎兵衛之助右衛門佐渡守春日之丞権兵衛宗右衛門弥次郎左近')
    const reason = `電話で確かめた。\n番号は台帳のもの。\n${'あ'.repeat(476)}ここまで`
    await serveNotices(page, [
      notice('2026-12-25T09:24:00+00:00', { kind: 'operator_account_action', action: 'unlocked', actorKind: 'operator', performedBy: null, trustedSource: '2001:db8:aaaa:bbbb::/64', reason }),
      notice('2026-12-25T09:20:00+00:00', { kind: 'user_usage_change', performedBy: long, before: { roles: null, usageStatus: 'active', selfApproval: null, settingValue: null }, after: { roles: null, usageStatus: 'suspended', selfApproval: null, settingValue: null }, reason }),
    ])
    await page.reload()
    const box = await openAccount(page)
    const items = box.getByRole('listitem')
    await expect(items).toHaveCount(2)
    for (const [n, texts] of [[0, ['接続元（インターネットの番地）2001:db8:aaaa:bbbb::/64を、ふだん使う接続元として認めました。', 'ここまで']], [1, [long.displayName, long.userId, 'ここまで']]] as const) {
      const item = items.nth(n)
      expect(await item.innerText(), `${n + 1}件目の改行`).toContain('電話で確かめた。\n番号は台帳のもの。\n')
      for (const text of texts) {
        // その文の最初の文字まで送ってから、全部の行が見えるか（縦）と、対話の幅からはみ出さないか（横）を見る
        await item.evaluate((el, wanted) => {
          const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
          for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
            const at = (node.textContent ?? '').indexOf(wanted.slice(0, 4))
            if (at < 0) continue
            const range = document.createRange()
            range.setStart(node, at)
            range.setEnd(node, at + 1)
            for (let p = node.parentElement; p !== null; p = p.parentElement) {
              if (p.scrollHeight <= p.clientHeight || !/(auto|scroll)/.test(getComputedStyle(p).overflowY)) continue
              p.scrollTop += range.getBoundingClientRect().top - p.getBoundingClientRect().top - 40
              return
            }
          }
        }, text)
        expect.soft(await unseen(item, text), `${n + 1}件目の「${text.slice(0, 12)}」の全部が見えない`).toBeNull()
      }
      const overflow = await item.evaluate((el) => {
        const range = document.createRange()
        range.selectNodeContents(el)
        let [left, right] = [0, window.innerWidth]
        for (let p: Element | null = el; p !== null && p !== document.documentElement; p = p.parentElement) {
          const r = p.getBoundingClientRect()
          if (getComputedStyle(p).overflowX !== 'visible' || p.getAttribute('role') === 'dialog') [left, right] = [Math.max(left, r.left), Math.min(right, r.right)]
        }
        return Array.from(range.getClientRects()).filter((r) => r.width > 0 && (r.left < left - 1 || r.right > right + 1)).length
      })
      expect.soft(overflow, `${n + 1}件目に、横にはみ出した行がある`).toBe(0)
    }
    await expect(main(page)).toHaveCount(1)
  })
})
