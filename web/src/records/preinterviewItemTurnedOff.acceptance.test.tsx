// #531 の実装前の受入テスト（リスクA。REQ-106）。qa が書いた。PR #1259 の臨床安全 R2（「項目を「使わない」にできる設定の画面の PR まで」）：
// 予診の訂正の窓で触っている項目を、管理者が「使わない」にし、別のタブの訂正で 409 になると、その欄が消えて入力も消えるのに
// 「あなたが直したところは、今の版と同じです」「内容は、あなたの入力と同じです」と出る（記録していない値を、記録済みと読む）。
// 設計の文は決まっていない（docs/specs/preinterview.md 15.6）ので、誤った文が出ないことと、消える項目の名前が出ることを見る。
// 前からある訂正の窓の試験は preinterviewCorrection.acceptance.test.tsx。患者・項目・値は架空。
import { describe, expect, it } from 'vitest'
import {
  clockAt, corrections, expectSays, field, focusKept, jstAt, nurseA, openCorrection, openP, preinterview, press, queryRow, reasonBox, screenSays, servePreinterviews, settle, show, standardItems, submitName, type, type Item, type Kit,
} from './preinterviewEditKit.test'

const waist: Item = { itemId: 'i-waist', code: 'i-waist', standardKind: null, name: '腹囲', unit: 'cm', decimalPlaces: 1, rangeLow: null, rangeHigh: null, displayOrder: 80, active: true, revision: 1 }

/** 脈拍・体重だけの予診の訂正の窓を開き、腹囲に 88.5 を入れる。その後、管理者が腹囲を「使わない」にし、別のタブが先に訂正する。 */
async function start(): Promise<{ kit: Kit; dialog: HTMLElement }> {
  clockAt('2026-12-17T10:12:00')
  const kit = servePreinterviews([preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '58.4' })], { items: [...standardItems(), { ...waist }] })
  show(nurseA)
  await openP('e-1')
  const dialog = await openCorrection('pi-a')
  type(field(dialog, '腹囲'), '88.5')
  type(reasonBox(dialog), '書き忘れのため') // 項目の名前を入れない（下の「腹囲」の照らしが、理由の文に当たって空振りするため）
  kit.items.find((i) => i.itemId === 'i-waist')!.active = false
  return { kit, dialog }
}

describe('訂正の窓で触っている項目が「使わない」になったとき、記録していない値を記録したと読ませない（PR #1259 の臨床安全 R2）', () => {
  it('その項目だけを直していた：409 の後、「今の版と同じ」と書かず、腹囲が記録されていないと分かる。値はどの版にも入らない', async () => {
    const { kit, dialog } = await start()
    kit.correctedElsewhere('pi-a', { 'i-pulse': '80' })
    press(dialog, submitName.correction)
    await expectSays('第2版')
    await settle()
    expect(screenSays('今の版と同じです')).toBe(false)
    expect(screenSays('あなたの入力と同じです')).toBe(false)
    await expectSays('腹囲')
    expect(corrections(kit)).toHaveLength(1)
    expect(kit.of('pi-a').versions.some((v) => v.values['i-waist'] !== undefined)).toBe(false)
    await focusKept()
  })

  it('ほかの項目（体重）も直していた：体重の入力は残り、腹囲が消えることを黙って済ませない', async () => {
    const { kit, dialog } = await start()
    type(field(dialog, '体重'), '58.9')
    kit.correctedElsewhere('pi-a', { 'i-pulse': '80' })
    press(dialog, submitName.correction)
    await expectSays('今は第2版')
    await settle()
    expect(field(dialog, '体重').value).toBe('58.9')
    // 欄を残すか、知らせで名前を出すかは、どちらでもよい
    await expectSays('腹囲', dialog)
    if (queryRow(dialog, '腹囲') !== null) expect(field(dialog, '腹囲').value).toBe('88.5')
    expect(corrections(kit)).toHaveLength(1)
    expect(kit.of('pi-a').versions.at(-1)!.measuredAt).toBe(jstAt('2026-12-17T10:03:27'))
  })
})
