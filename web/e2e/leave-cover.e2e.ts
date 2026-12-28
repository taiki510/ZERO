// #1402（リスクA）の実装の通し試験：ページを離れ始めたら、離れる前に覆いが描かれる（web-shell.md 2.3節）。NFR-012・HZ-112。
// ブラウザは、記憶から復元した直後に「最後に描いた絵」を一瞬出すことがある。これはページの中からは見えず（restored-page.e2e.ts は
// ページの文字を見る）、出ない回もあるので、ここでは毎回同じになる手前の条件を照らす：離れる前の最後のコマが、患者の画面でなく覆いであること。
// 画面のメモリを外から読んだ実測は PR #1413 にある。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e leave-cover（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { loginByScreen } from './support/devApp.ts'
import { band, button, nav, prepareVisit, rowOf, sameDay, staffPage, uniqueKana, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

// 復元を有効にする（restored-page.e2e.ts と同じ）。戻る先も記憶から出るので、離れるまでが最も短い。
test.use({ viewport: { width: 1366, height: 768 }, channel: 'chromium', launchOptions: { ignoreDefaultArgs: ['--disable-back-forward-cache'] } })

const typed = '架空の書きかけ'
const storeKey = 'zero-test-leave-cover'
const cover = '[data-leave-cover]'
/** 離れ始めてから描いたコマの順。o は画面の全体が覆われていたコマ、x はそうでないコマ、| は pagehide。 */
type Frames = string

/** 離れ始めてから描くコマを、順に記録する。戻った先の画面から読めるように、sessionStorage に置く。 */
const watchLeaving = (page: Page) =>
  page.addInitScript(
    ({ key, selector }) => {
      if (location.search !== '') return // 戻った先の画面（/?before）は数えない
      let turn = 0
      window.addEventListener('beforeunload', () => {
        const mine = ++turn // とどまった後にもう一度離れたら、前の回は数え終える
        let seen = ''
        sessionStorage.setItem(key, seen)
        window.addEventListener('pagehide', () => void (mine === turn && sessionStorage.setItem(key, (seen += '|'))), { once: true })
        const look = () => {
          if (mine !== turn) return
          const points = [0.01, 0.5, 0.99].flatMap((x) => [0.01, 0.5, 0.99].map((y) => [innerWidth * x, innerHeight * y] as const))
          seen += points.every(([x, y]) => document.elementFromPoint(x, y)?.matches(selector) === true) ? 'o' : 'x'
          sessionStorage.setItem(key, seen)
          requestAnimationFrame(look)
        }
        requestAnimationFrame(look)
      })
    },
    { key: storeKey, selector: cover },
  )
const framesOf = (page: Page) => page.evaluate((key) => sessionStorage.getItem(key) ?? '', storeKey) as Promise<Frames>

async function openPreinterview(page: Page, v: Visit) {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(band(page), '予診を開く').click()
  const box = page.getByRole('textbox', { name: '聞き取り' })
  await box.click()
  return box
}
const goBack = (page: Page) => page.evaluate(() => void setTimeout(() => history.back(), 0))

test('#1402 受入条件1・HZ-112：患者を開いて「戻る」で離れると、離れる前に描かれるコマは、どれも画面の全体が覆われている（入力なし・あり）。離れるのをやめると、覆いは外れて入力とフォーカスが残る', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 復元子', '1959-07-08', uniqueKana())
  await clerk.close()
  await watchLeaving(page)
  await page.goto('/?before')
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')
  let stay = true
  page.on('dialog', (d) => void (stay ? d.dismiss() : d.accept()))

  /** 「戻る」で離れ、離れるまでに描いたコマを照らす。 */
  const leaveAndCheck = async (when: string) => {
    await goBack(page)
    await expect.poll(() => new URL(page.url()).search).toBe('?before')
    const frames = await framesOf(page)
    // pagehide の後は、覆いが「ログインの状態を確かめています…」の表示に替わる
    expect(frames, `${when}：離れる前に、覆いが描かれていない（o は覆われたコマ、x は覆われていないコマ、| は pagehide）`).toMatch(/^o+\|/)
  }

  await test.step('入力なし', async () => {
    await openPreinterview(page, v)
    await leaveAndCheck('入力なし')
  })

  await test.step('入力あり', async () => {
    await page.goto('/')
    const box = await openPreinterview(page, v)
    await page.keyboard.type(typed)
    const asked = page.waitForEvent('dialog')
    await goBack(page)
    await asked // とどまる
    await expect(page.locator(cover), 'とどまったのに、覆いが残っている').toHaveCount(0)
    await expect(box).toHaveValue(typed)
    await expect(box).toBeFocused()
    await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(v.number)
    await expect.poll(() => framesOf(page), { message: '準備：とどまるまでの間に、覆いが出ていない' }).toMatch(/^o+x/)
    stay = false
    await leaveAndCheck('入力あり')
  })
})
