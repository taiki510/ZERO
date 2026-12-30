// #777：日付・時刻の欄は、端末の表示言語と時間帯によらず YYYY/MM/DD・24時間制の HH:MM で出て、その形で受ける（VD-5-9・UW-4-7）。
// ほかの通し試験はすべて ja-JP・Asia/Tokyo の枠なので、ここだけ英語（en-US）・ニューヨークの枠を作る。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e date-fields
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { apiOk, button, expectSeen, main, nav, prepareVisit, rowOf, sameDay, staffPage, uniqueKana, type Visit } from './support/nutrition.ts'

async function openPreinterview(page: Page, v: Visit): Promise<void> {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(page.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  await expect(main(page).getByLabel('脈拍')).toBeVisible()
  await expect(page.getByText('予診を読み込んでいます…')).toHaveCount(0)
}

test('#777・UW-4-7（表示言語 en-US・時間帯 New York）：予診の「測った日」「時刻」と過去の記録の診療の日が、YYYY/MM/DD・HH:MM で出て、受け、日本時間の時点で保存される。誤りの文が出ても押せるものが動かない', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'en-US', timezoneId: 'America/New_York' })
  try {
    await restrictToApp(context)
    context.setDefaultTimeout(20_000)
    const v = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', uniqueKana())
    const nurse = await context.newPage()
    await nurse.goto('/')
    await loginByScreen(nurse, 'dev-nurse', { exact: true })
    await openPreinterview(nurse, v)

    const date = main(nurse).getByLabel('測った日', { exact: true })
    const time = main(nurse).getByLabel('時刻', { exact: true })
    const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
    await expect(date).toHaveAttribute('type', 'text')
    await expect(time).toHaveAttribute('type', 'text')
    await expect(date).toHaveValue(today.replaceAll('-', '/'))
    await expect(time).toHaveValue(/^([01]\d|2[0-3]):[0-5]\d$/)
    await expect(nurse.getByText('24時間制。例：09:55')).toBeVisible()

    // 誤りが日付だけ・時刻だけ・両方のどれでも、2つの欄は横にも縦にも動かない（VD-5-16）
    const dateBox = (await date.boundingBox())!
    const timeBox = (await time.boundingBox())!
    const now = await time.inputValue()
    for (const [typedDate, typedTime, message] of [
      ['12/15', now, '測った日は 2026/12/15 の形で入れてください。'],
      [today, '955', '時刻は 24時間制の 09:55 の形で入れてください。'],
      ['12/15', '955', '測った日は 2026/12/15、時刻は 24時間制の 09:55 の形で入れてください。'],
    ] as const) {
      await date.fill(typedDate)
      await time.fill(typedTime)
      await time.blur()
      await expect(nurse.getByText(message, { exact: true })).toBeVisible()
      expect(await date.boundingBox(), `「${message}」で日付の欄が動かない`).toEqual(dateBox)
      expect(await time.boundingBox(), `「${message}」で時刻の欄が動かない`).toEqual(timeBox)
    }
    // 読めない字で送る：欄の下に文が出て違う欄へ移り、ボタンは動かず、何も記録しない
    await main(nurse).getByLabel('脈拍').fill('72')
    const record = button(nurse, '予診を記録する')
    const before = (await record.boundingBox())!
    const dateTop = (await main(nurse).getByLabel('脈拍').boundingBox())!.y
    await date.fill('12/15')
    await time.fill('955')
    await record.click()
    const wrong = nurse.getByText('測った日は 2026/12/15、時刻は 24時間制の 09:55 の形で入れてください。')
    await expect(wrong).toBeVisible()
    await expect(date).toBeFocused()
    await expectSeen('誤りを出した後：', [['誤りの文', wrong], ['時刻の欄', time], ['［予診を記録する］', record]])
    expect((await record.boundingBox())!.y, '誤りが出てもボタンは動かない').toBe(before.y)
    expect((await main(nurse).getByLabel('脈拍').boundingBox())!.y, '誤りが出ても測定の欄は動かない').toBe(dateTop)

    // 全角と区切りなしを受け、欄を離れたら形を直す。午前0時は入れた日付の始まり
    await date.fill(today.replaceAll('-', ''))
    await time.fill('００００')
    await record.click()
    await expect(nurse.getByText('予診を記録しました。受付の状態：予診済み')).toBeVisible()
    const saved = await apiOk(nurse, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)
    const measuredAt = String((saved.preinterviews as { measuredAt: string }[])[0]!.measuredAt)
    expect(new Date(measuredAt).toISOString()).toBe(new Date(`${today}T00:00:00+09:00`).toISOString())

    // 過去の記録の診療の日
    await button(nav(nurse), '過去の記録').click()
    const from = main(nurse).getByLabel('診療の日（から）', { exact: true })
    const to = main(nurse).getByLabel('診療の日（まで）', { exact: true })
    await expect(from).toHaveAttribute('type', 'text')
    const apply = button(nurse, '絞り込む')
    const applyBox = (await apply.boundingBox())!
    const applied = main(nurse).getByText('一覧の絞り込み：なし（すべての記録）')
    const appliedTop = (await applied.boundingBox())!.y
    await from.fill('2026/02/30')
    // 欄を離れて文が出る瞬間に、下や横の押せるものが動かない（VD-5-16）：誤った字のまま［絞り込む］の上でマウスを下げて上げる
    await nurse.mouse.move(applyBox.x + applyBox.width / 2, applyBox.y + applyBox.height / 2)
    await nurse.mouse.down()
    await expect(nurse.getByText('診療の日（から）は 2026/12/15 の形で入れてください。')).toBeVisible()
    await nurse.mouse.up()
    await expect(from, '押した［絞り込む］が働いて、違う欄へ戻る').toBeFocused()
    expect((await apply.boundingBox())!, '誤りの文でボタンが動かない').toEqual(applyBox)
    expect((await applied.boundingBox())!.y, '誤りの文で下の表示が動かない').toBe(appliedTop)
    await from.fill(today.replaceAll('-', ''))
    await to.fill(today)
    await to.press('Enter')
    const shown = today.replaceAll('-', '/')
    await expect(main(nurse).getByText(`一覧の絞り込み：診療の日 ${shown}〜${shown}`)).toBeVisible()
    await expect(from).toHaveValue(shown)
    await expect(to).toHaveValue(shown)
  } finally {
    await context.close()
    await clerk.close()
  }
})
