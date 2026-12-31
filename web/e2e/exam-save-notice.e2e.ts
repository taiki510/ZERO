// #1361（リスクA）の受入テスト（実装前。テスト担当）の通し試験：診察の記録の保存が失敗した後に保存できたら、前の失敗の知らせが消える（UI-4-7）。
// 画面の試験（web/src/records/examSaveNotice.acceptance.test.tsx）では確かめられないこと、つまり、本物のブラウザのフォーカスの行き先（UI-7-6）、
// 知らせに押されていた A・P の欄の高さが戻ること、業務画面を通して別の患者へ移ったときの見え方、サーバーに残った文を確かめる。
// 通信の失敗は、保存の要求をブラウザの側で切って起こす。架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-save-notice（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 }, actionTimeout: 20_000 })

type Json = Record<string, unknown>

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return JSON.parse(await response.text()) as Json
}

function uniqueKana(): string {
  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホ'
  return `カクウ ${Array.from({ length: 7 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`
}

test('UI-4-7・UI-7-6（診察の記録の保存。#1361）：通信が切れて保存に失敗した後、手動でも自動でも保存できたら失敗の知らせが消え、A・P の欄の高さが戻り、フォーカスは body に落ちない。別の患者の診察画面に知らせは残らない', async ({ page }) => {
  // 本日の受付一覧から開くので、日付の変わる前は、変わるまで待つ（caseClock.ts）
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(150_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')

  // 準備（API）：架空の患者2人と受付
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const accept = async (name: string) => {
    const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: uniqueKana(), birthDate: '1971-02-03', sex: 'female', postalCode: null, address: null, phone: null })
    const encounter = await apiOk(page, 'POST', '/api/encounters', {
      requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
      attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
    })
    return { number: String(patient.patientNumber).padStart(7, '0'), encounterId: String(encounter.encounterId) }
  }
  const first = await accept('試験 保存一')
  const second = await accept('試験 保存二')
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor', { exact: true })

  const toReception = page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' })
  const recordPane = page.getByRole('region', { name: '記録（SOAP）' })
  const box = (letter: 'S' | 'O' | 'A' | 'P') => recordPane.getByRole('textbox', { name: new RegExp(`^${letter}（`) })
  const start = async (number: string) => {
    const row = page.getByRole('row').filter({ hasText: number })
    await row.click()
    await row.press('Enter')
    await page.getByRole('button', { name: '診察を始める' }).click()
    await expect(box('S')).toBeFocused()
  }

  const save = page.getByRole('button', { name: '下書きを保存する' })
  // 通信が切れたときは、サーバーで保存し終わっていることがあるので「できませんでした」と言い切らない（#1521）
  const failure = recordPane.getByRole('alert').filter({ hasText: '保存できたか確かめられませんでした' })
  const failedAnywhere = page.getByText(/保存できませんでした|保存できたか確かめられませんでした|保存できたか不明/)
  const saved = page.locator('footer').getByText(/^保存しました（\d\d:\d\d）$/)
  const activeTag = () => page.evaluate(() => document.activeElement?.tagName ?? 'BODY')
  /** 押せなくなったボタンからブラウザがフォーカスを外すのは、次に描いた後なので、描き直しを2回待ってから見る。 */
  const frames = () => page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
  const expectSaved = async () => {
    await expect(saved).toBeVisible()
    await expect(failedAnywhere).toHaveCount(0)
    await frames()
    expect(await activeTag(), '保存の後のフォーカス').not.toBe('BODY')
  }

  /** 下書きの保存の要求を、放すまですべて切る（欄を離れたときと押したときの両方が失敗する）。 */
  const cut = async () => {
    const url = '**/api/records/*/draft'
    await page.route(url, (route) => route.abort('connectionfailed'))
    return () => page.unroute(url)
  }
  /** サーバーに残っている自分の下書き（S・O・A・P）。 */
  const drafts = async (encounterId: string) =>
    ((await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)).myDrafts as { subjective: string; objective: string; assessment: string; plan: string }[]).map((d) => [d.subjective, d.objective, d.assessment, d.plan])
  /** A・P の欄の、記録の面の中で見えている高さ。 */
  const visibleHeights = () =>
    Promise.all(
      (['A', 'P'] as const).map((letter) =>
        box(letter).evaluate((el) => {
          let { top, bottom } = el.getBoundingClientRect()
          for (let parent = el.parentElement; parent !== null; parent = parent.parentElement) {
            if (!/auto|scroll|hidden/.test(getComputedStyle(parent).overflowY)) continue
            const outer = parent.getBoundingClientRect()
            top = Math.max(top, outer.top)
            bottom = Math.min(bottom, outer.bottom)
          }
          return Math.max(0, Math.round(bottom - top))
        }),
      ),
    )

  await start(first.number)
  await box('S').fill('架空の訴え')
  await save.click()
  await expect(saved).toBeVisible()
  await expect(save).toBeDisabled()
  await frames()
  const heights = await visibleHeights()

  await test.step('手動：通信が切れて失敗し、つながってから押し直すと、知らせが消えて A・P の欄の高さが戻る', async () => {
    const connect = await cut()
    await box('O').fill('架空の所見')
    await save.click()
    await expect(failure).toHaveCount(1)
    await expect(page.getByText('保存しています…')).toHaveCount(0)
    await expect(saved).toHaveCount(0)
    expect(await activeTag(), '失敗の後のフォーカス').not.toBe('BODY')
    await connect()
    await save.click()
    await expectSaved()
    await expect.poll(visibleHeights).toEqual(heights)
    expect(await drafts(first.encounterId)).toEqual([['架空の訴え', '架空の所見', '', '']])
  })

  await test.step('キーボードで［下書きを保存する］へ移って Enter：失敗して押し直しても、フォーカスは body に落ちない', async () => {
    const connect = await cut()
    await box('A').fill('架空の評価')
    await save.focus()
    await page.keyboard.press('Enter')
    await expect(failure).toHaveCount(1)
    await expect(page.getByText('保存しています…')).toHaveCount(0)
    expect(await activeTag(), '失敗の後のフォーカス').not.toBe('BODY')
    await connect()
    await save.focus()
    await page.keyboard.press('Enter')
    await expectSaved()
  })

  await test.step('自動：欄で打ち続けているとき、3秒後の保存の失敗と成功で知らせが出て消え、フォーカスは欄に残る', async () => {
    const connect = await cut()
    await box('P').click()
    await page.keyboard.type('架空の計画')
    await expect(failure).toHaveCount(1)
    await expect(box('P')).toBeFocused()
    await connect()
    await page.keyboard.type('の続き')
    await expectSaved()
    await expect(box('P')).toBeFocused()
    expect(await drafts(first.encounterId)).toEqual([['架空の訴え', '架空の所見', '架空の評価', '架空の計画の続き']])
  })

  await test.step('失敗の知らせの文を押したとき：欄を離れた保存が成功して知らせが消えても、フォーカスは body に落ちない', async () => {
    const connect = await cut()
    await box('P').fill('架空の計画を直す')
    await expect(failure).toHaveCount(1)
    await connect()
    await failure.click()
    await expectSaved()
  })

  await test.step('失敗の知らせが出たまま、確かめの窓の［このまま移る］で別の患者の診察画面へ移る（通信が切れた保存は、届いたか分からない。#1521）：前の患者の知らせは出ない', async () => {
    const connect = await cut()
    await box('O').fill('捨てる所見')
    await save.click()
    await expect(failure).toHaveCount(1)
    await toReception.click()
    await page.getByRole('dialog').getByRole('button', { name: 'このまま移る' }).click()
    await start(second.number)
    await expect(failedAnywhere).toHaveCount(0)
    await connect()
    await box('S').fill('次の患者の訴え')
    await save.click()
    await expect(saved).toBeVisible()
    await expect(failedAnywhere).toHaveCount(0)
    expect(await drafts(second.encounterId)).toEqual([['次の患者の訴え', '', '', '']])
    expect(await drafts(first.encounterId)).toEqual([['架空の訴え', '架空の所見', '架空の評価', '架空の計画を直す']])
  })
})
