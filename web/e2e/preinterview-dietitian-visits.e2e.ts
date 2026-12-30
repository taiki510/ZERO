// #531 の「管理栄養士が画面P（予診）に入る入口」の受入テスト（通し試験。リスクA。REQ-306 の4）。実装者とは別に qa が、設計（docs/specs/preinterview.md 15.2・15.13 の V-PI-17）から書いた。
// 本物のサーバーで確かめる：同じ患者に本日の受付が2つあり（午前の受付と再受付）、それぞれで出した依頼が栄養指導の一覧に2行並ぶとき、選んだ行の受付に身長・体重が残る。
// 患者が同じなので、サーバーの照合（患者と受付の組）では取り違えが止まらない（HZ-131）。受付は「受付済み」のままで、看護師の受付一覧から消えない・進まない。
// 1366×660 で送らずに見えるかは、氏名14字・カナ22字・同じ読みの印・アレルギーありの患者で測る（15.13 の最も長い患者）。
// 確かめないもの：同じ読みの別の患者を続けて開く流れは preinterview-dietitian.e2e.ts、予約の行からの入口は画面の試験（preinterviewDietitianVisits.acceptance）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-dietitian-visits
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import {
  addAllergy, addEncounter, apiOk, band, button, expectSeen, expectText, finalizeRequest, main, nav, prepareVisit, requestHeading, rowOf, sameDay, short, staffPage, suffix, uniqueKana, type Staff, type Visit,
} from './support/nutrition.ts'

type Row = { interview?: string | null; profession: string; measurements: { standardKind: string | null; value: string; unit: string }[] }
const recorded = async (staff: Page, v: Visit) =>
  ((await apiOk(staff, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Row[]).map((r) => [r.profession, r.interview, ...r.measurements.map((m) => `${m.standardKind} ${m.value}${m.unit}`)])

/** 一覧で、依頼の目的で見分けた行を選び、患者を開いて、左の列の［予診］を押す。 */
async function openByPurpose(dietitian: Page, v: Visit, purpose: string): Promise<void> {
  await button(nav(dietitian), /^栄養指導の一覧/).click()
  await button(dietitian, '一覧を読み直す').click()
  const row = rowOf(dietitian, v).filter({ hasText: purpose })
  await expect(row, `目的「${purpose}」の行`).toHaveCount(1)
  await row.click()
  await button(band(dietitian), '患者を開いて依頼を見る').click()
  await expect(requestHeading(dietitian, v)).toBeVisible()
  await expect(main(dietitian)).toContainText(purpose)
  await button(nav(dietitian), '予診').click()
  await expect(dietitian.getByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID\\s*${v.number}`) })).toBeVisible()
}

test('V-PI-17（HZ-131。同じ患者の本日の受付が2つ）：管理栄養士が一覧の2つの行から順に開いて身長・体重を記録すると、それぞれの行の受付にだけ残り、2つの受付は「受付済み」のまま', async ({ browser, page: clock }) => {
  await sameDay(clock, 180_000)
  const opened: Staff[] = []
  const as = async (user: 'dev-clerk' | 'dev-doctor' | 'dev-dietitian' | 'dev-nurse') => {
    const staff = await staffPage(browser, user)
    opened.push(staff)
    return staff.page
  }
  try {
    const clerk = await as('dev-clerk')
    const doctor = await as('dev-doctor')
    const kana = uniqueKana(18)
    const name = '架空 長名前春子左衛門尉之子'
    expect([name.length, kana.length]).toEqual([14, 22])
    await prepareVisit(clerk, '架空 長名前花子左衛門尉之子', '1957-02-03', kana)
    const morning = await prepareVisit(clerk, name, '1958-03-14', kana)
    const again: Visit = { ...morning, encounterId: await addEncounter(clerk, morning.patientId, true) }
    await addAllergy(doctor, morning)
    const mark = suffix()
    await finalizeRequest(doctor, morning, short(`午前${mark}`))
    await finalizeRequest(doctor, again, short(`再受付${mark}`))

    const page = await as('dev-dietitian')
    await page.setViewportSize({ width: 1366, height: 660 })
    const form = page.getByRole('form', { name: '予診を記録する' })
    const height = form.getByLabel(/^身長/)
    const weight = form.getByLabel(/^体重/)

    // 後の受付から始める（一覧の並びの先頭が選ばれるだけの作りでも通らないように）
    await openByPurpose(page, again, `再受付${mark}の目的`)
    await expectText(page, 'この受付に、身長・体重の記録はまだありません。')
    await expectSeen('開いた直後（1366×660）：', [
      ['身長の欄', height],
      ['体重の欄', weight],
      ['測った日の欄', form.getByLabel('測った日', { exact: true })],
      ['時刻の欄', form.getByLabel('時刻', { exact: true })],
      ['［予診を記録する］', button(page, '予診を記録する')],
      ['［栄養指導の一覧に戻る］', button(main(page), '栄養指導の一覧に戻る')],
    ])
    // マウスを使わずに記録する
    await height.focus()
    await page.keyboard.type('158.2')
    await page.keyboard.press('Tab')
    await expect(weight).toBeFocused()
    await page.keyboard.type('59.1')
    // 欄の Enter では記録されない（#1362）。Tab でボタンに着いてからの Enter で記録する
    await page.keyboard.press('Enter')
    await page.waitForTimeout(1_000) // 送っていれば、この間に届く
    expect(await recorded(doctor, again), '体重の欄の Enter で記録された').toEqual([])
    const tabs = 10 // 体重の欄からボタンまでの、押してよい Tab の上限（間にあるのは一覧に戻るボタンなど）
    for (let i = 0; i < tabs && !(await button(page, '予診を記録する').evaluate((el) => el === document.activeElement)); i++) await page.keyboard.press('Tab')
    await expect(button(page, '予診を記録する'), `体重の欄から Tab ${tabs}回までで着かない`).toBeFocused()
    await page.keyboard.press('Enter')
    await expectText(page, '予診を記録しました。受付の状態：受付済み')

    await openByPurpose(page, morning, `午前${mark}の目的`)
    await expectText(page, 'この受付に、身長・体重の記録はまだありません。')
    await expect(main(page)).not.toContainText('59.1')
    await expect(weight).toHaveValue('')
    await weight.fill('58.4')
    await button(page, '予診を記録する').click()
    await expectText(page, '予診を記録しました。受付の状態：受付済み')

    // 保存された中身は、絞られずに全部を読む医師で照らす
    expect(await recorded(doctor, again)).toEqual([['dietitian', null, 'body_height 158.2cm', 'body_weight 59.1kg']])
    expect(await recorded(doctor, morning)).toEqual([['dietitian', null, 'body_weight 58.4kg']])
    for (const v of [morning, again]) expect((await apiOk(clerk, 'GET', `/api/encounters/${v.encounterId}`)).status).toBe('accepted')

    // 看護師の受付一覧でも2つとも「受付済み」で、［予診を開く］が残る（血圧などの予診が抜けない）
    const nurse = await as('dev-nurse')
    await button(nav(nurse), '受付一覧').click()
    const rows = rowOf(nurse, morning)
    await expect(rows).toHaveCount(2)
    for (const i of [0, 1]) {
      await expect(rows.nth(i)).toContainText('受付済み')
      await rows.nth(i).click()
      await expect(button(band(nurse), '予診を開く')).toBeVisible()
    }
  } finally {
    for (const s of opened) await s.close()
  }
})
