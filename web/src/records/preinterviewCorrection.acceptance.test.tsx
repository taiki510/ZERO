// #531（予診の訂正・取消の画面。リスクA）の受入テスト（実装前。テスト担当）：訂正の窓。
// docs/specs/preinterview.md 15.3・15.5・15.6 と、確かめの表の V-PI-4・V-PI-8〜12・V-PI-14（訂正の側）。部品と偽のサーバーは preinterviewEditKit.test.tsx。架空の患者だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import type { Call, Json } from '../questionnaires/testkit.test'
import {
  button, card, cardButton, cardShown, chooseReason, clockAt, confirmBox, corrections, correctionPath, correctionTitle, dialogClosed, dialogOf, dietitian, dietitianA, expectSays, field, focusKept, holder, jstAt, locked, loseAnswer, nowText, nurseA, once, openCorrection, openH, openHistoryOfP1,
  openP, openVersions, preinterview, press, problem, queryRow, reasonBox, reply, resendName, row, says, screenSays, servePreinterviews, settle, show, standardItems, submitName, textOf, type, versionsTitle, wholeText, type Item, type ItemId, type Kit,
} from './preinterviewEditKit.test'

const submit = submitName.correction
const interview = '低血糖の症状はなし。\n食事は間食が増えた。'
const measuredAt = '2026-12-17T10:03:27'
let kit: Kit

/** 本日の受付 e-1 に、自分の予診を1件（脈拍 72・体温 33.0・体重 584.0・聞き取り）。 */
function start(items: Item[] = standardItems()): void {
  clockAt('2026-12-17T10:12:00')
  kit = servePreinterviews([preinterview('pi-a', 'e-1', measuredAt, { 'i-pulse': '72', 'i-temp': '33.0', 'i-weight': '584.0' }, { interview })], { items })
}
const ranged = (ranges: Partial<Record<ItemId, readonly [string, string]>>): Item[] => standardItems().map((i) => ({ ...i, rangeLow: ranges[i.itemId]?.[0] ?? null, rangeHigh: ranges[i.itemId]?.[1] ?? null }))
/** 体重を直し、理由を入れた窓（あとは押すだけ）。 */
async function readyToSend(id = 'pi-a'): Promise<HTMLElement> {
  const dialog = await openCorrection(id)
  type(field(dialog, '体重'), '58.4')
  type(reasonBox(dialog), '体重の小数点の打ち忘れ')
  return dialog
}
const openNurseP = async () => {
  show(nurseA)
  await openP('e-1')
}
const sent = (n: number): Json => corrections(kit)[n]!.body
const sentValues = (n: number) => Object.fromEntries((sent(n).measurements as Json[]).map((m) => [m.itemId, m.value]))
const confirmed = (n: number) => (sent(n).measurements as Json[]).filter((m) => m.confirmOutOfRange === true).map((m) => m.itemId)
const weightsStored = (id = 'pi-a') => kit.of(id).versions.map((v) => v.values['i-weight'])
/** 記録できていないと言い切る文。 */
const denies = /していません|できませんでした/

describe('V-PI-4（画面P と過去の記録。診察画面は通し試験）・PI-H1：体重の打ち間違い（584.0 → 58.4）を訂正する', () => {
  beforeEach(async () => {
    start()
    await openNurseP()
  })

  it('窓に、版の番号と、別の患者の予診なら［取消にする］を使う案内が出る。変えた行だけに「変更あり」が付き、押す前に変更の一覧が出る', async () => {
    const dialog = await openCorrection('pi-a')
    expect(says(dialog, '訂正後の内容を第2版として記録します。第1版は「訂正済み」として残ります。別の患者の予診だったときは、訂正でなく［取消にする］を使ってください。')).toBe(true)
    expect(within(dialog).getAllByRole('rowheader').map(textOf)).toEqual(['測った時刻', '血圧（上）', '血圧（下）', '脈拍', '体温', '身長', '体重', 'SpO2', '聞き取り'])
    expect(nowText(dialog, '身長')).toBe('記録なし')
    expect(textOf(row(dialog, '脈拍'))).toContain('回/分')
    expect(textOf(row(dialog, '脈拍'))).not.toContain('/min')
    expect(field(dialog, '聞き取り').value).toBe(interview)
    type(field(dialog, '体重'), '58.4')
    type(field(dialog, '脈拍'), '')
    type(reasonBox(dialog), '架空の理由')
    expect(says(row(dialog, '体重'), '変更あり')).toBe(true)
    expect(says(row(dialog, '脈拍'), '値をなくす')).toBe(true)
    expect(says(row(dialog, '体温'), '変更あり')).toBe(false)
    expect(says(dialog, '変更 2件：脈拍（値をなくす）、体重')).toBe(true)
    expect(button(dialog, submit).disabled).toBe(false)
  })

  it('訂正すると、新しい値だけが並びに出て、完了の知らせにフォーカスが移る。前の値と理由は版の窓だけに出る。過去の記録にも新しい値だけが出る', async () => {
    press(await readyToSend(), submit)
    await dialogClosed(correctionTitle)
    await expectSays('予診を訂正しました（10:12）。前の版は［古い版を見る］で読めます。医師には自動で知らせません。診察が始まっているときは、医師に伝えてください。')
    await waitFor(() => expect(textOf(document.activeElement)).toContain('予診を訂正しました'))
    await focusKept()
    expect(sentValues(0)).toEqual({ 'i-pulse': 72, 'i-temp': 33, 'i-weight': 58.4 })
    const now = textOf(card('pi-a'))
    expect(now).toContain('58.4kg')
    expect(now).toContain('訂正あり（第2版）')
    expect(now).not.toContain('584.0')
    expect(now).not.toContain('体重の小数点の打ち忘れ')

    const versions = await openVersions('pi-a')
    await expectSays('第1版　訂正済み（第2版に置き換え）', versions)
    const text = textOf(versions)
    expect(text.indexOf('第2版最新（訂正あり）')).toBeGreaterThanOrEqual(0)
    expect(text.indexOf('第2版最新（訂正あり）')).toBeLessThan(text.indexOf('第1版訂正済み'))
    for (const part of ['58.4kg', '584.0kg', '体重の小数点の打ち忘れ', '低血糖の症状はなし。']) expect(text).toContain(part)
    press(versions, '閉じる')
    await dialogClosed(versionsTitle)
    await focusKept()
    await openH()
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.4kg'))
    expect(textOf(card('pi-a'))).not.toContain('584.0')
  })

  it('前の日の受付を過去の記録から訂正すると、知らせは「この予診を引用した記録があるときは」になる', async () => {
    kit.pis.push(preinterview('pi-past', 'e-9', '2026-11-14T09:41:10', { 'i-weight': '712.0' }))
    await openH()
    press(await readyToSend('pi-past'), submit)
    await expectSays('医師には自動で知らせません。この予診を引用した記録があるときは、医師に伝えてください。')
    expect(screenSays('診察が始まっているときは')).toBe(false)
  })
})

describe('V-PI-10：押せないときと、送る測った日時（REQ-106 の4）', () => {
  const env = (globalThis as unknown as { process: { env: { TZ?: string } } }).process.env
  const zone = env.TZ
  afterEach(() => {
    if (zone === undefined) delete env.TZ
    else env.TZ = zone
  })

  it('変えていない・全部なくなる・理由が空か空白だけ・理由が200文字を超える、のときは押せず、理由が出る', async () => {
    start()
    await openNurseP()
    const dialog = await openCorrection('pi-a')
    const blocked = (why: string) => {
      expect(button(dialog, submit).disabled, why).toBe(true)
      expect(says(dialog, why), `「${why}」が出ない`).toBe(true)
    }
    type(reasonBox(dialog), '架空の理由')
    blocked('訂正するところがありません。')
    type(field(dialog, '脈拍'), '73')
    expect(button(dialog, submit).disabled).toBe(false)
    type(field(dialog, '脈拍'), '72')
    blocked('訂正するところがありません。')
    for (const name of ['脈拍', '体温', '体重', '聞き取り']) type(field(dialog, name), '')
    blocked('内容がすべてなくなります。予診をなくすときは、［やめる］で閉じて［取消にする］を使ってください。')
    type(field(dialog, '体重'), '58.4')
    expect(button(dialog, submit).disabled).toBe(false)
    for (const blank of ['', '　 ']) {
      type(reasonBox(dialog), blank)
      blocked('訂正の理由を入れると［訂正を記録する］を押せます。')
    }
    // 200文字を超える：欄が200文字までしか受けないか、超えた間は押せない
    expect(within(dialog).getByLabelText(/訂正の理由（200文字まで）/)).toBeTruthy()
    if (reasonBox(dialog).maxLength !== 200) {
      type(reasonBox(dialog), 'あ'.repeat(201))
      expect(button(dialog, submit).disabled).toBe(true)
    }
    type(reasonBox(dialog), 'あ'.repeat(200))
    expect(button(dialog, submit).disabled).toBe(false)
    expect(corrections(kit)).toHaveLength(0)
  })

  it.each(['UTC', 'America/New_York'])('端末の時間帯 %s：時刻を触らなければ秒まで元の測った日時を送り、触れば受付の日（日本時間）のその時刻を送る。前の日の受付なら前の日の日付のまま', async (tz) => {
    env.TZ = tz
    start()
    kit.pis.push(preinterview('pi-past', 'e-9', '2026-11-14T09:41:10', { 'i-weight': '712.0' }))
    await openNurseP()
    press(await readyToSend(), submit)
    await dialogClosed(correctionTitle)
    expect(new Date(String(sent(0).measuredAt)).toISOString()).toBe(jstAt(measuredAt))
    await openH()
    const dialog = await openCorrection('pi-past')
    expect(nowText(dialog, '測った時刻')).toBe('09:41')
    expect(field(dialog, '測った時刻').value).toBe('09:41')
    type(field(dialog, '測った時刻'), '08:05')
    expect(says(row(dialog, '測った時刻'), '変更あり')).toBe(true)
    type(reasonBox(dialog), '時刻の打ち間違い')
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(new Date(String(sent(1).measuredAt)).toISOString()).toBe(jstAt('2026-11-14T08:05:00'))
    expect(sent(1).encounterId).toBe('e-9')
  })

  it('今より後の時刻・小数の桁の多い値は記録されず、誤りが出る。入力は残り、直せば記録できる', async () => {
    start()
    await openNurseP()
    const dialog = await openCorrection('pi-a')
    type(reasonBox(dialog), '架空の理由')
    const refuse = async (message: RegExp) => {
      if (!button(dialog, submit).disabled) press(dialog, submit)
      await waitFor(() => expect(textOf(dialog)).toMatch(message))
      expect(kit.of('pi-a').versions).toHaveLength(1)
      expect(within(dialog).queryByRole('button', { name: resendName })).toBeNull()
    }
    type(field(dialog, '測った時刻'), '23:30')
    await refuse(/今より後の時刻は入れられません。/)
    expect(field(dialog, '測った時刻').value).toBe('23:30')
    type(field(dialog, '測った時刻'), '09:58')
    type(field(dialog, '体重'), '58.45')
    await refuse(/正しくありません/)
    expect(field(dialog, '体重').value).toBe('58.45')
    type(field(dialog, '体重'), '58.4')
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(weightsStored()).toEqual(['584.0', '58.4'])
  })
})

describe('V-PI-9（REQ-106 の3(b)、HZ-132、PI-H4）：範囲の外の値は、確かめた項目だけに印を付けて送る', () => {
  it('範囲の外は、触っていない行も含めて確かめるまで押せない。値を変えると確かめが外れる。確かめた項目だけに confirmOutOfRange が付き、記録した後に印を付けない', async () => {
    start(ranged({ 'i-pulse': ['30', '200'], 'i-temp': ['34.0', '42.0'] }))
    await openNurseP()
    const dialog = await openCorrection('pi-a')
    type(reasonBox(dialog), '架空の理由')
    // 体温 33.0 は触っていないが、今の範囲の外
    expect(says(row(dialog, '体温'), '33.0 ℃は、範囲（34.0〜42.0 ℃）の外です。')).toBe(true)
    expect(confirmBox(dialog, '脈拍')).toBeNull()
    type(field(dialog, '脈拍'), '720')
    expect(says(row(dialog, '脈拍'), '入力の確かめ')).toBe(true)
    expect(says(row(dialog, '脈拍'), '720 回/分は、範囲（30〜200 回/分）の外です。')).toBe(true)
    fireEvent.click(confirmBox(dialog, '体温')!)
    expect(button(dialog, submit).disabled).toBe(true)
    expect(says(dialog, '脈拍の値を確かめていません。')).toBe(true)
    fireEvent.click(confirmBox(dialog, '脈拍')!)
    expect(button(dialog, submit).disabled).toBe(false)
    type(field(dialog, '脈拍'), '730')
    expect(confirmBox(dialog, '脈拍')!.checked).toBe(false)
    expect(confirmBox(dialog, '体温')!.checked).toBe(true)
    expect(button(dialog, submit).disabled).toBe(true)
    fireEvent.click(confirmBox(dialog, '脈拍')!)
    expect(textOf(dialog)).not.toMatch(/異常|高値|低値|基準値/)
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(confirmed(0)).toEqual(['i-pulse', 'i-temp'])
    expect(sentValues(0)).toEqual({ 'i-pulse': 730, 'i-temp': 33, 'i-weight': 584 })
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('730回/分'))
    expect(textOf(card('pi-a'))).not.toMatch(/範囲|確かめ|異常|高値|低値/)
  })

  it('範囲の中へ直したら確かめは消え、印を付けずに送る', async () => {
    start(ranged({ 'i-pulse': ['30', '200'], 'i-temp': ['34.0', '42.0'] }))
    await openNurseP()
    const dialog = await openCorrection('pi-a')
    fireEvent.click(confirmBox(dialog, '体温')!)
    type(field(dialog, '体温'), '36.5')
    expect(confirmBox(dialog, '体温')).toBeNull()
    type(reasonBox(dialog), '架空の理由')
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(confirmed(0)).toEqual([])
  })

  it('窓を開いた後に範囲が狭くなった：422 では何も記録せず、応答の範囲で確かめを出し直す。ほかの項目の確かめは変えない。確かめると記録できる', async () => {
    start(ranged({ 'i-temp': ['34.0', '42.0'] }))
    await openNurseP()
    const dialog = await readyToSend()
    fireEvent.click(confirmBox(dialog, '体温')!)
    kit.items = ranged({ 'i-temp': ['34.0', '42.0'], 'i-weight': ['60.0', '200.0'] })
    press(dialog, submit)
    await expectSays('58.4 kgは、範囲（60.0〜200.0 kg）の外です。', dialog)
    expect(kit.of('pi-a').versions).toHaveLength(1)
    expect(confirmBox(dialog, '体重')!.checked).toBe(false)
    expect(field(dialog, '体重').value).toBe('58.4')
    expect(button(dialog, submit).disabled).toBe(true)
    fireEvent.click(confirmBox(dialog, '体重')!)
    if (!confirmBox(dialog, '体温')!.checked) fireEvent.click(confirmBox(dialog, '体温')!)
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(confirmed(1)).toEqual(['i-temp', 'i-weight'])
    expect(kit.of('pi-a').versions.map((v) => v.confirmed)).toEqual([[], ['i-temp', 'i-weight']])
  })
})

describe('V-PI-12：別の画面で先に訂正されていた（409 version-not-latest）', () => {
  const conflictText = 'この予診は、別の画面であなたが先に訂正しています（今は第2版）。この訂正はまだ記録していません。入力は残っています。左の「今の版」と見比べて、もう一度［訂正を記録する］を押してください。'

  it('何も記録せず、触った欄は入力を残し、触っていない欄は今の値になる。替わった欄の「この値を確かめた」は外れる。次は今の版の番号と新しい requestId で送る', async () => {
    start(ranged({ 'i-temp': ['34.0', '42.0'] }))
    await openNurseP()
    const dialog = await readyToSend()
    fireEvent.click(confirmBox(dialog, '体温')!)
    kit.correctedElsewhere('pi-a', { 'i-pulse': '76', 'i-temp': '33.5' }, { interview: '別の画面で直した聞き取り（架空）' })
    press(dialog, submit)
    await expectSays(conflictText, dialog)
    expect(kit.of('pi-a').versions).toHaveLength(2)
    expect([field(dialog, '体重').value, field(dialog, '脈拍').value, field(dialog, '体温').value, field(dialog, '聞き取り').value]).toEqual(['58.4', '76', '33.5', '別の画面で直した聞き取り（架空）'])
    expect(reasonBox(dialog).value).toBe('体重の小数点の打ち忘れ')
    expect([nowText(dialog, '体重'), nowText(dialog, '脈拍'), nowText(dialog, '体温')]).toEqual(['584.0kg', '76回/分', '33.5℃'])
    expect(confirmBox(dialog, '体温')!.checked).toBe(false)
    expect(button(dialog, submit).disabled).toBe(true)
    fireEvent.click(confirmBox(dialog, '体温')!)
    expect(says(dialog, '変更 1件：体重')).toBe(true)
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(sent(1)).toMatchObject({ expectedVersionNumber: 2, interview: '別の画面で直した聞き取り（架空）' })
    expect(sent(1).requestId).not.toBe(sent(0).requestId)
    expect(sentValues(1)).toEqual({ 'i-pulse': 76, 'i-temp': 33.5, 'i-weight': 58.4 })
    expect(weightsStored()).toEqual(['584.0', '584.0', '58.4'])
  })

  it('今の版が入力と同じ内容なら、閉じるだけにする（同じ中身の第3版を作らせない）', async () => {
    start()
    await openNurseP()
    const dialog = await readyToSend()
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.4' })
    press(dialog, submit)
    await expectSays('この予診は、今は第2版です。内容は、あなたの入力と同じです。', dialog)
    for (const name of [submit, resendName]) expect(within(dialog).queryByRole('button', { name })).toBeNull()
    expect(textOf(dialog)).not.toMatch(denies)
    press(dialog, '閉じる')
    await dialogClosed(correctionTitle)
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.4kg'))
    expect(corrections(kit)).toHaveLength(1)
    expect(kit.of('pi-a').versions).toHaveLength(2)
  })

  it('セキュリティの推奨 R1（15.2・15.6）：開く理由を求める設定で、前の日の予診が 409 になっても「権限がない」と言わず、理由を選べば（または選ばずに）今の版を読み直せる', async () => {
    start()
    kit.reasonRequired = true
    kit.pis.push(preinterview('pi-past', 'e-9', '2026-11-14T09:41:10', { 'i-pulse': '66', 'i-weight': '712.0' }))
    await openHistoryOfP1()
    const dialog = await readyToSend('pi-past')
    kit.correctedElsewhere('pi-past', { 'i-pulse': '67' })
    press(dialog, submit)
    await waitFor(() => expect(screenSays('（今は第2版）') || screen.queryByRole('dialog', { name: /この患者を開く理由を選んでください/ }) !== null).toBe(true))
    if (!screenSays('（今は第2版）')) await chooseReason()
    await expectSays('（今は第2版）')
    expect(screenSays('権限がありません')).toBe(false)
    const open = dialogOf(correctionTitle)!
    expect([field(open, '体重').value, field(open, '脈拍').value, nowText(open, '脈拍')]).toEqual(['58.4', '67', '67回/分'])
  })
})

describe('15.6：版の窓の 403 access-reason-required', () => {
  it('開く理由を求める設定で、前の日の予診の版を開くと、「権限がない」と言わず、理由を選べば（または選ばずに）版が読める', async () => {
    start()
    kit.reasonRequired = true
    kit.pis.push(preinterview('pi-past', 'e-9', '2026-11-14T09:41:10', { 'i-weight': '712.0' }))
    kit.correctedElsewhere('pi-past', { 'i-weight': '71.2' })
    await openHistoryOfP1()
    await cardShown('pi-past')
    fireEvent.click(cardButton('pi-past', '古い版を見る')!)
    const reasonAsked = () => screen.queryByRole('dialog', { name: /この患者を開く理由を選んでください/ }) !== null
    await waitFor(() => expect(screenSays('712.0 kg') || reasonAsked()).toBe(true))
    if (reasonAsked()) await chooseReason()
    await expectSays('第1版　訂正済み（第2版に置き換え）')
    await expectSays('体重 712.0 kg')
    expect(screenSays('権限がありません')).toBe(false)
  })
})

describe('V-PI-11・15.6（HZ-104、PI-H7）：結果が分からないときは、同じ本文・同じ requestId の送り直しだけを出し、二重に記録しない', () => {
  const unknownText = '訂正を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には記録しません。'
  const bare = (status: number) => reply({ title: 'x', status }, status)
  beforeEach(async () => {
    start()
    await openNurseP()
  })
  const sendUnknown = async (): Promise<HTMLElement> => {
    const dialog = await readyToSend()
    press(dialog, submit)
    await expectSays(unknownText, dialog)
    return dialog
  }

  it.each([
    ['応答がない（サーバーには届いていない）', () => Promise.reject(new TypeError('offline'))],
    ['5xx', () => bare(503)],
    ['符号のない 400', () => bare(400)],
  ] as const)('%s：欄と理由は読むだけになり、送り直すと同じ本文を送って第2版が1つだけできる', async (_, answer) => {
    once(kit.server, 'POST', correctionPath, answer)
    const dialog = await sendUnknown()
    for (const f of [field(dialog, '体重'), field(dialog, '測った時刻'), field(dialog, '聞き取り'), reasonBox(dialog)]) expect(locked(f)).toBe(true)
    expect(within(dialog).queryByRole('button', { name: submit })).toBeNull()
    expect(button(dialog, 'やめる').disabled).toBe(false)
    press(dialog, resendName)
    await dialogClosed(correctionTitle)
    await expectSays('予診を訂正しました（')
    expect(corrections(kit)).toHaveLength(2)
    expect(sent(1)).toEqual(sent(0))
    expect(weightsStored()).toEqual(['584.0', '58.4'])
  })

  it('サーバーには届いていて応答だけがない：送り直しても第2版は1つだけで、完了と出る', async () => {
    loseAnswer(kit, correctionPath)
    press(await sendUnknown(), resendName)
    await dialogClosed(correctionTitle)
    await expectSays('予診を訂正しました（')
    expect(sent(1)).toEqual(sent(0))
    expect(weightsStored()).toEqual(['584.0', '58.4'])
  })

  it.each([
    ['403（権限）', () => bare(403)],
    ['403 not-preinterview-author', () => problem(403, 'not-preinterview-author')],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
    ['5xx', () => bare(500)],
    ['符号のない 400', () => bare(400)],
    ['応答がない', () => Promise.reject(new TypeError('offline'))],
    ['409 version-not-latest', null],
  ] as const)('送り直しが %s でも、「していません」「できませんでした」と言い切らず、完了とも出さない', async (_, answer) => {
    once(kit.server, 'POST', correctionPath, () => Promise.reject(new TypeError('offline')))
    const dialog = await sendUnknown()
    expect(wholeText(), 'この試験の前提：送り直す前の画面に、言い切る文がない').not.toMatch(denies)
    if (answer === null) kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    else once(kit.server, 'POST', correctionPath, answer)
    press(dialog, resendName)
    await waitFor(() => expect(corrections(kit)).toHaveLength(2))
    await settle()
    expect(wholeText()).not.toMatch(denies)
    expect(screenSays('予診を訂正しました（')).toBe(false)
  })

  it('分からないまま［やめる］：並びを読み直し、版と内容で確かめるよう知らせる。届いていれば新しい版が見える', async () => {
    loseAnswer(kit, correctionPath)
    const dialog = await sendUnknown()
    press(dialog, 'やめる')
    await dialogClosed(correctionTitle)
    await expectSays('前の訂正が記録されたかは、下の予診の版と内容で確かめてください。')
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.4kg'))
    expect(screenSays('予診を訂正しました（')).toBe(false)
    await focusKept()
    expect(corrections(kit)).toHaveLength(1)
  })

  it.each([
    ['取消された', () => kit.voidedElsewhere('pi-a'), '訂正は第2版として記録されていますが、この予診は取消されています。'],
    ['さらに訂正された', () => kit.correctedElsewhere('pi-a', { 'i-pulse': '76' }), '訂正は第2版として記録されています。今は第3版です。'],
  ] as const)('応答が届かない間に、別の画面で%s：送り直しが 200 でも完了と出さず、今の状態を知らせる', async (_, meanwhile, text) => {
    loseAnswer(kit, correctionPath)
    const dialog = await sendUnknown()
    meanwhile()
    press(dialog, resendName)
    await expectSays(text)
    expect(screenSays('予診を訂正しました（')).toBe(false)
  })

  it('記録はできたが並びを読み直せない：完了の知らせに、読み込めなかったことと［もう一度読み込む］が出る', async () => {
    const dialog = await readyToSend()
    once(kit.server, 'GET', /^\/api\/encounters\/e-1\/preinterviews$/, () => bare(500))
    press(dialog, submit)
    await expectSays('予診を訂正しました（')
    await expectSays('今の並びを読み込めませんでした。')
    fireEvent.click(screen.getByRole('button', { name: 'もう一度読み込む' }))
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.4kg'))
  })
})

describe('15.6：送っている間・断られたとき・入力を捨てるとき', () => {
  beforeEach(async () => {
    start()
    await openNurseP()
  })

  it('送っている間は、欄と両方のボタンを押せず、Esc でも閉じない。続けて2回押しても1回だけ送る', async () => {
    const dialog = await readyToSend()
    const held = holder()
    once(kit.server, 'POST', correctionPath, (c: Call) => held.hold(c))
    const target = button(dialog, submit)
    fireEvent.click(target)
    fireEvent.click(target)
    await expectSays('訂正を記録しています…', dialog)
    expect(button(dialog, 'やめる').disabled).toBe(true)
    expect(locked(field(dialog, '体重'))).toBe(true)
    expect(locked(reasonBox(dialog))).toBe(true)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(dialogOf(correctionTitle)).toBe(dialog)
    expect(held.pending).toHaveLength(1)
    await held.deliver(0, (c) => kit.respond(c)!)
    await dialogClosed(correctionTitle)
    expect(corrections(kit)).toHaveLength(1)
    expect(kit.of('pi-a').versions).toHaveLength(2)
  })

  it('別の画面で取消されていた（409 preinterview-voided）：読むだけにして［閉じる］だけを出し、閉じると取消の札になる', async () => {
    const dialog = await readyToSend()
    kit.voidedElsewhere('pi-a')
    press(dialog, submit)
    await expectSays('この予診は、すでに取消されています。', dialog)
    for (const name of [submit, resendName]) expect(within(dialog).queryByRole('button', { name })).toBeNull()
    press(dialog, '閉じる')
    await dialogClosed(correctionTitle)
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('取消した内容を開く'))
    expect(kit.of('pi-a').versions).toHaveLength(1)
  })

  it.each([
    ['書いた職員でない', () => problem(403, 'not-preinterview-author'), '訂正・取消は、記録した職員だけができます。'],
    ['権限がない', () => reply({ title: 'x', status: 403 }, 403), 'この予診を訂正する権限がありません。'],
  ] as const)('%s（1回目の 403）：何も記録されず、その旨が出る', async (_, answer, text) => {
    const dialog = await readyToSend()
    once(kit.server, 'POST', correctionPath, answer)
    press(dialog, submit)
    await expectSays(text)
    expect(kit.of('pi-a').versions).toHaveLength(1)
    expect(screenSays('予診を訂正しました（')).toBe(false)
  })

  it.each(['やめる', 'Esc'])('入力があって%s：捨ててよいかを窓の中で確かめ、最初のフォーカスは［閉じずに戻る］。戻れば入力が残り、捨てれば何も送らずに閉じる', async (how) => {
    const dialog = await readyToSend()
    const leave = () => (how === 'Esc' ? fireEvent.keyDown(dialog, { key: 'Escape' }) : press(dialog, 'やめる'))
    leave()
    await expectSays('記録していない訂正があります。入力を捨てて閉じますか。', dialog)
    await waitFor(() => expect(document.activeElement).toBe(button(dialog, '閉じずに戻る')))
    press(dialog, '閉じずに戻る')
    expect(field(dialog, '体重').value).toBe('58.4')
    expect(reasonBox(dialog).value).toBe('体重の小数点の打ち忘れ')
    leave()
    press(dialog, '入力を捨てて閉じる')
    await dialogClosed(correctionTitle)
    await focusKept()
    expect(corrections(kit)).toHaveLength(0)
    // もう一度開くと、捨てた入力は残っていない
    expect(field(await openCorrection('pi-a'), '体重').value).toBe('584.0')
  })

  it('何も書いていなければ、［やめる］ですぐ閉じ、フォーカスは画面に残る', async () => {
    press(await openCorrection('pi-a'), 'やめる')
    await dialogClosed(correctionTitle)
    await focusKept()
  })

  it('項目を読めないときは、古い値の欄を出さず、［もう一度読み込む］で読み直す', async () => {
    once(kit.server, 'GET', /^\/api\/measurement-items$/, () => reply({ title: 'x', status: 500 }, 500))
    fireEvent.click(within(card('pi-a')).getByRole('button', { name: '訂正する' }))
    const dialog = await screen.findByRole('dialog', { name: correctionTitle })
    await expectSays('予診を読み込めませんでした。', dialog)
    // 理由の欄は出ていてもよい。値と聞き取りの欄がないことだけを見る
    expect(within(dialog).queryAllByRole('textbox').filter((e) => e !== within(dialog).queryByLabelText(/^訂正の理由/))).toHaveLength(0)
    press(dialog, 'もう一度読み込む')
    await within(dialog).findByRole('table')
    expect(field(dialog, '体重').value).toBe('584.0')
  })
})

describe('15.3：使わない項目と、管理栄養士（V-PI-8）', () => {
  it('使わない項目は、今の版に値があるときだけ行を出し、空にすると入れ直せないことを示す。触らなければ値を持ち越す', async () => {
    const waist: Item = { ...standardItems()[4]!, itemId: 'i-waist', code: 'waist', standardKind: null, name: '腹囲', displayOrder: 80, active: false }
    start([...standardItems().map((i) => (i.itemId === 'i-spo2' ? { ...i, active: false } : i)), waist])
    kit.of('pi-a').versions[0]!.values['i-waist'] = '88.5'
    await openNurseP()
    const dialog = await readyToSend()
    expect(queryRow(dialog, 'SpO2')).toBeNull()
    expect(nowText(dialog, '腹囲')).toBe('88.5cm')
    expect(says(row(dialog, '腹囲'), '今は使わない項目です。空にして記録すると、入れ直せません。')).toBe(true)
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(sentValues(0)).toEqual({ 'i-pulse': 72, 'i-temp': 33, 'i-weight': 58.4, 'i-waist': 88.5 })
  })

  it('V-PI-8：管理栄養士の訂正の窓には身長・体重（と測った時刻）だけが出て、ほかを「ない」と読ませない', async () => {
    clockAt('2026-12-17T10:12:00')
    kit = servePreinterviews([preinterview('pi-d', 'e-1', measuredAt, { 'i-weight': '584.0' }, { by: dietitian, profession: 'dietitian' })], { me: dietitian, scope: 'height-weight' })
    await openHistoryOfP1(dietitianA)
    const dialog = await readyToSend('pi-d')
    expect(within(dialog).getAllByRole('rowheader').map(textOf)).toEqual(['測った時刻', '身長', '体重'])
    expect(says(dialog, '身長・体重のほかの値と聞き取りは、この画面では扱いません。')).toBe(true)
    press(dialog, submit)
    await dialogClosed(correctionTitle)
    expect(sent(0).interview ?? null).toBeNull()
    expect(sentValues(0)).toEqual({ 'i-weight': 58.4 })
    const versions = await openVersions('pi-d')
    await expectSays('訂正の理由と、身長・体重のほかの内容は、この画面では出しません。', versions)
  })
})
