// #531（予診の訂正・取消の画面。リスクA）の受入テスト（実装前。テスト担当）：どの患者・どの予診への操作か。
// docs/specs/preinterview.md 15.2・15.4・15.6・15.7 と、確かめの表の V-PI-5・V-PI-7・V-PI-13。部品と偽のサーバーは preinterviewEditKit.test.tsx。架空の患者だけを使う。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { openFromReception } from '../questionnaires/testkit.test'
import {
  button, card, cardButton, cardShown, clockAt, corrections, correctionPath, correctionTitle, dialogClosed, dialogOf, dietitian, dietitianA, expectSays, field, findCard, holder, jstAt, locked, nowText, nurseA, nurseB, once, openCorrection,
  openH, openHistoryOfP1, openP, openVersions, openVoid, physicianA, preinterview, press, problem, queryRow, reasonBox, resendName, says, screenSays, servePreinterviews, settle, show, showVoided, submitName, textOf, type, versionsTitle, voidingBy, voidPath, voids, voidTitle,
  wholeText, type Kit, type Pi, type Values,
} from './preinterviewEditKit.test'
import type { Call, Json } from '../questionnaires/testkit.test'

const noon = '2026-12-17T14:30:00'
/** 同じ患者 P1 の予診4件（同じ受付に2件、同じ日の別の受付に1件、前の日の受付に1件）と、P2 の予診1件。どの値も、ほかの予診と重ならない。 */
const pis = (): Pi[] => [
  preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' }, { interview: '春子の聞き取りA（架空）' }),
  preinterview('pi-c', 'e-1', '2026-12-17T10:08:05', { 'i-weight': '586.5' }),
  preinterview('pi-d', 'e-3', '2026-12-17T14:05:40', { 'i-weight': '587.5' }, { interview: '春子の聞き取りD（架空）' }),
  preinterview('pi-past', 'e-9', '2026-11-14T09:41:10', { 'i-pulse': '66', 'i-weight': '712.0' }, { interview: '春子の聞き取りP（架空）' }),
  preinterview('pi-x', 'e-2', '2026-12-17T10:25:00', { 'i-weight': '61.3' }, { interview: '栄子の聞き取り（架空）' }),
]
const targets = [
  { id: 'pi-a', encounterId: 'e-1', date: '2026/12/17', measuredAt: jstAt('2026-12-17T10:03:27'), interview: '春子の聞き取りA（架空）', others: { 'i-pulse': 72 }, own: '584.0' },
  { id: 'pi-c', encounterId: 'e-1', date: '2026/12/17', measuredAt: jstAt('2026-12-17T10:08:05'), interview: null, others: {}, own: '586.5' },
  { id: 'pi-d', encounterId: 'e-3', date: '2026/12/17', measuredAt: jstAt('2026-12-17T14:05:40'), interview: '春子の聞き取りD（架空）', others: {}, own: '587.5' },
  { id: 'pi-past', encounterId: 'e-9', date: '2026/11/14', measuredAt: jstAt('2026-11-14T09:41:10'), interview: '春子の聞き取りP（架空）', others: { 'i-pulse': 66 }, own: '712.0' },
] as const
const weights = targets.map((t) => t.own)

const units: Record<string, string> = { 'i-pulse': '/min', 'i-weight': 'kg' }
/** 送った本文を、省いてよい書き方（interview の null・confirmOutOfRange の false）と並びによらない形にする。 */
const sentBody = (c: Call | undefined): Json => ({
  ...c?.body, requestId: typeof c?.body.requestId, interview: c?.body.interview ?? null, measuredAt: new Date(String(c?.body.measuredAt)).toISOString(),
  measurements: ((c?.body.measurements ?? []) as Json[]).map((m): Json => ({ ...m, confirmOutOfRange: m.confirmOutOfRange === true })).sort((a, b) => String(a.itemId).localeCompare(String(b.itemId))),
})
/** 窓に、どの患者のどの予診かが出ている（15.7 の6）。 */
function expectIdentity(dialog: HTMLElement, date: string, version: number): void {
  for (const text of ['架空　春子', 'カクウ　ハルコ', '0000101', '1958/03/14', '満68歳', '女', `${date} の受付の予診`, `第${version}版`]) expect(says(dialog, text), `窓に「${text}」がない：${dialog.textContent}`).toBe(true)
  expect(says(dialog, '架空　栄子')).toBe(false)
}

describe('V-PI-5・15.7 の1〜3・6（患者の識別）：過去の記録で行を選んで訂正・取消すると、その行の患者・受付・予診・版だけに書く', () => {
  let kit: Kit
  beforeEach(() => {
    clockAt(noon)
    kit = servePreinterviews(pis())
  })

  it.each(targets)('訂正：$id（$date）の窓にはその予診の今の版だけが出て、送る本文と口がその行のもの。ほかの予診・P2 の予診は変わらない', async (t) => {
    await openHistoryOfP1()
    const dialog = await openCorrection(t.id)
    expectIdentity(dialog, t.date, 1)
    expect(nowText(dialog, '体重')).toBe(`${t.own}kg`)
    for (const w of weights) if (w !== t.own) expect(says(dialog, w), `別の予診の値 ${w} が窓にある`).toBe(false)
    type(field(dialog, '体重'), '58.4')
    type(reasonBox(dialog), '体重の小数点の打ち忘れ')
    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)

    expect(corrections(kit).map((c) => c.path)).toEqual([`/api/preinterviews/${t.id}/corrections`])
    expect(sentBody(corrections(kit)[0])).toEqual({
      requestId: 'string', patientId: 'p-1', encounterId: t.encounterId, expectedVersionNumber: 1, reason: '体重の小数点の打ち忘れ', measuredAt: t.measuredAt, interview: t.interview,
      measurements: [...Object.entries(t.others), ['i-weight', 58.4] as const].map(([itemId, value]) => ({ itemId, unit: units[itemId], value, confirmOutOfRange: false })),
    })
    for (const p of kit.pis) expect([p.id, p.versions.length, p.voiding], '訂正した予診だけが第2版になる').toEqual([p.id, p.id === t.id ? 2 : 1, null])
    await waitFor(() => expect(textOf(card(t.id))).toContain('58.4kg'))
    expect(says(card(t.id), '訂正あり（第2版）')).toBe(true)
    expect(says(card(t.id), t.own)).toBe(false)
  })

  it.each(targets)('取消：$id（$date）の窓にはその予診の今の版だけが出て、送る本文と口がその行のもの。ほかの予診・P2 の予診は変わらない', async (t) => {
    await openHistoryOfP1()
    const dialog = await openVoid(t.id)
    expectIdentity(dialog, t.date, 1)
    expect(says(dialog, `体重 ${t.own} kg`)).toBe(true)
    if (t.interview !== null) expect(says(dialog, t.interview)).toBe(true)
    for (const w of weights) if (w !== t.own) expect(says(dialog, w), `別の予診の値 ${w} が窓にある`).toBe(false)
    type(reasonBox(dialog), '別の患者の予診だった')
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)

    expect(voids(kit).map((c) => c.path)).toEqual([`/api/preinterviews/${t.id}/void`])
    const { requestId, ...rest } = voids(kit)[0]!.body
    expect(typeof requestId).toBe('string')
    expect(rest).toEqual({ patientId: 'p-1', encounterId: t.encounterId, expectedVersionNumber: 1, reason: '別の患者の予診だった' })
    for (const p of kit.pis) expect([p.id, p.versions.length, p.voiding !== null], '選んだ予診だけが取消になる').toEqual([p.id, 1, p.id === t.id])
    // 過去の記録は、取消を既定で出さない。ほかの行は残る
    await waitFor(() => expect(findCard(t.id)).toBeNull())
    for (const other of targets) if (other.id !== t.id) expect(findCard(other.id)).not.toBeNull()
  })

  it('訂正した後に続けて訂正すると、今出ている版（第2版）の番号を送る。画面P からでも同じ', async () => {
    kit.correctedElsewhere('pi-a', { 'i-weight': '583.0' })
    show(nurseA)
    await openP('e-1')
    for (const [version, weight] of [[2, '58.4'], [3, '58.5']] as const) {
      const dialog = await openCorrection('pi-a')
      expectIdentity(dialog, '2026/12/17', version)
      type(field(dialog, '体重'), weight)
      type(reasonBox(dialog), `理由${version}`)
      press(dialog, submitName.correction)
      await dialogClosed(correctionTitle)
      await waitFor(() => expect(textOf(card('pi-a'))).toContain(`${weight}kg`))
    }
    expect(corrections(kit).map((c) => [c.path, c.body.expectedVersionNumber, c.body.encounterId])).toEqual([['/api/preinterviews/pi-a/corrections', 2, 'e-1'], ['/api/preinterviews/pi-a/corrections', 3, 'e-1']])
  })
})

const todayBefore = '別の患者の予診だったときは、取消の後、正しい患者の本日の受付を開いて、新しく記録してください（値は写りません）。'
const pastBefore = '前の日の受付には、新しく記録できません。別の患者の予診だったときも、正しい患者の本日の受付に入れないでください（今日の値として読まれます）。残す必要があれば、医師に伝えてください。'
const todayAfter = '別の患者の予診だったときは、正しい患者の本日の受付を開いて、新しく記録してください。'
const pastAfter = '別の患者の予診だったときも、値を正しい患者の本日の受付に入れないでください。残す必要があれば、医師に伝えてください。'
const env = (globalThis as unknown as { process: { env: { TZ?: string } } }).process.env

describe('V-PI-5・15.4・15.6・PI-H6（HZ-131・HZ-181）：取消の窓と完了の知らせの文は、受付の日が本日か前の日かで分ける（日付は日本時間）', () => {
  let zone: string | undefined
  beforeEach(() => {
    zone = env.TZ
  })
  afterEach(() => {
    if (zone === undefined) delete env.TZ
    else env.TZ = zone
  })
  const early = () => [...pis(), preinterview('pi-early', 'e-1', '2026-12-17T08:10:00', { 'i-weight': '588.5' })]

  it.each([
    ['UTC', noon, 'pi-d', 'today'],
    ['UTC', noon, 'pi-past', 'past'],
    ['UTC', '2026-12-17T23:59:30', 'pi-a', 'today'],
    ['UTC', '2026-12-18T00:00:30', 'pi-a', 'past'],
    // 日本時間の朝は、協定世界時・米国東部では前の日。端末の時間帯で数えると、本日の受付が「前の日」になる
    ['UTC', '2026-12-17T08:30:00', 'pi-early', 'today'],
    ['America/New_York', '2026-12-17T08:30:00', 'pi-early', 'today'],
    ['America/New_York', '2026-12-18T00:00:30', 'pi-early', 'past'],
  ] as const)('端末の時間帯 %s・日本時間 %s に、過去の記録で %s を取消す：%s の文だけが出る', async (tz, now, id, kind) => {
    env.TZ = tz
    clockAt(now)
    servePreinterviews(early())
    await openHistoryOfP1()
    const dialog = await openVoid(id)
    expect(says(dialog, kind === 'today' ? todayBefore : pastBefore)).toBe(true)
    expect(says(dialog, kind === 'today' ? '前の日の受付には' : '新しく記録してください')).toBe(false)
    type(reasonBox(dialog), '別の患者の予診だった')
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    await expectSays('予診を取消しました（')
    await expectSays(kind === 'today' ? todayAfter : pastAfter)
    expect(screenSays(kind === 'today' ? pastAfter : '新しく記録してください')).toBe(false)
    expect(screenSays('取消した予診は、［取消を表示］に印を付けると見られます。')).toBe(true)
  })

  it('画面P を日付をまたいで開いたまま取消す：窓を開いた時点で前の日になっていれば、前の日の文が出る', async () => {
    clockAt('2026-12-17T23:58:00')
    servePreinterviews(pis())
    show(nurseA)
    await openP('e-1')
    await cardShown('pi-a')
    clockAt('2026-12-18T00:01:00')
    const dialog = await openVoid('pi-a')
    expect(says(dialog, pastBefore)).toBe(true)
    expect(says(dialog, '新しく記録してください')).toBe(false)
  })

  it('窓を開いてから取消すまでに日付が変わったら、完了の知らせは前の日の文になる', async () => {
    clockAt('2026-12-17T23:59:50')
    servePreinterviews(pis())
    await openHistoryOfP1()
    const dialog = await openVoid('pi-a')
    expect(says(dialog, todayBefore)).toBe(true)
    type(reasonBox(dialog), '別の患者の予診だった')
    clockAt('2026-12-18T00:00:10')
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    await expectSays(pastAfter)
    expect(screenSays(todayAfter)).toBe(false)
  })
})

describe('V-PI-13・15.7 の3〜5（HZ-131、PI-H8）：遅れて届いた応答を、別の患者・別の予診・消えた画面に当てない', () => {
  let kit: Kit
  beforeEach(() => {
    clockAt(noon)
    kit = servePreinterviews(pis())
    kit.correctedElsewhere('pi-a', { 'i-weight': '583.0' }, { interview: '春子の版の聞き取り（架空）' })
    kit.correctedElsewhere('pi-c', { 'i-weight': '585.5' })
  })
  const isList = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1/preinterviews'
  /** 最初の1回だけ応答を止める。サーバーの処理は、届いた時点で済ませる。 */
  const holdNext = (match: (c: Call) => boolean) => {
    const held = holder()
    const before = kit.server.first
    let used = false
    let made: Response | undefined
    kit.server.first = (c) => {
      if (used || !match(c)) return before(c)
      used = true
      made = kit.respond(c)
      return held.hold(c)
    }
    return { arrived: () => waitFor(() => expect(held.pending).toHaveLength(1)), deliver: () => held.deliver(0, () => made!) }
  }
  const expectOnlyP2 = async () => {
    await waitFor(() => expect(textOf(card('pi-x'))).toContain('61.3kg'))
    for (const id of ['pi-a', 'pi-c']) expect(findCard(id)).toBeNull()
    for (const text of ['春子の聞き取り', '春子の版の聞き取り', '583.0', '58.4kg', '予診を訂正しました', '予診を取消しました']) expect(wholeText(), `P2 の画面に「${text}」が出た`).not.toContain(text)
    expect(screen.queryByRole('dialog')).toBeNull()
  }

  it.each(['correction', 'void'] as const)('%s の後の読み直しが遅れている間に P2 の予診を開くと、後から届いても P2 の画面に P1 の値も知らせも出ない', async (kind) => {
    show(nurseA)
    await openP('e-1')
    const dialog = await (kind === 'correction' ? openCorrection('pi-a') : openVoid('pi-a'))
    if (kind === 'correction') type(field(dialog, '体重'), '58.4')
    type(reasonBox(dialog), '架空の理由')
    const held = holdNext(isList)
    press(dialog, submitName[kind])
    await held.arrived()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await openP('e-2')
    await expectOnlyP2()
    await held.deliver()
    await settle()
    await expectOnlyP2()
  })

  it('版の読みが遅れている間に窓を閉じて P2 を開くと、後から届いても P1 の版は出ない', async () => {
    show(nurseA)
    await openP('e-1')
    const held = holdNext((c) => c.path === '/api/preinterviews/pi-a/versions')
    const dialog = await openVersions('pi-a')
    await held.arrived()
    press(dialog, '閉じる')
    await dialogClosed(versionsTitle)
    await openP('e-2')
    await held.deliver()
    await settle()
    await expectOnlyP2()
  })

  it('同じ患者の別の予診：pi-a の版の読みが遅れている間に pi-c の版を開くと、pi-a の版が後から届いても pi-c の窓に出ない', async () => {
    show(nurseA)
    await openP('e-1')
    const held = holdNext((c) => c.path === '/api/preinterviews/pi-a/versions')
    press(await openVersions('pi-a'), '閉じる')
    await held.arrived()
    await dialogClosed(versionsTitle)
    const dialog = await openVersions('pi-c')
    await expectSays('585.5', dialog)
    await held.deliver()
    await settle()
    const text = textOf(dialogOf(versionsTitle))
    expect(text).toContain('585.5')
    expect(text).toContain('586.5')
    for (const wrong of ['583.0', '584.0', '春子の聞き取りA', '春子の版の聞き取り']) expect(text).not.toContain(wrong)
  })

  it('pi-a を訂正した後の読み直しが遅れている間に pi-c の訂正の窓を開いて書くと、届いた後も窓の中身・入力・フォーカスは変わらない（15.7 の3）', async () => {
    show(nurseA)
    await openP('e-1')
    const first = await openCorrection('pi-a')
    type(field(first, '体重'), '58.4')
    type(reasonBox(first), '架空の理由')
    const held = holdNext(isList)
    press(first, submitName.correction)
    await held.arrived()
    await dialogClosed(correctionTitle)
    const dialog = await openCorrection('pi-c')
    const weight = field(dialog, '体重')
    weight.focus()
    fireEvent.change(weight, { target: { value: '58.6' } })
    await held.deliver()
    await settle()
    expect(dialogOf(correctionTitle)).toBe(dialog)
    expect(nowText(dialog, '体重')).toBe('585.5kg')
    expect(field(dialog, '体重').value).toBe('58.6')
    expect(document.activeElement).toBe(field(dialog, '体重'))
    type(reasonBox(dialog), '架空の理由C')
    press(dialog, submitName.correction)
    await waitFor(() => expect(corrections(kit)).toHaveLength(2))
    expect(corrections(kit)[1]).toMatchObject({ path: '/api/preinterviews/pi-c/corrections', body: { patientId: 'p-1', encounterId: 'e-1', expectedVersionNumber: 2 } })
  })

  it.each([
    ['訂正の応答', (c: Call) => correctionPath.test(c.path), 'correction'],
    ['取消の応答', (c: Call) => voidPath.test(c.path), 'void'],
    ['訂正の後の読み直し', isList, 'correction'],
    ['取消の後の読み直し', isList, 'void'],
  ] as const)('%s が届く前に画面が消えたら（ロックなど）、届いた後に要求を1つも送らない', async (_, match, kind) => {
    show(nurseA)
    await openP('e-1')
    const dialog = await (kind === 'correction' ? openCorrection('pi-a') : openVoid('pi-a'))
    if (kind === 'correction') type(field(dialog, '体重'), '58.4')
    type(reasonBox(dialog), '架空の理由')
    const held = holdNext(match)
    press(dialog, submitName[kind])
    await held.arrived()
    await settle()
    cleanup()
    const before = kit.server.calls.length
    await held.deliver()
    await settle()
    expect(kit.server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual([])
  })
})

describe('15.6（取り違えの未遂。REQ-204 の4）：409 preinterview-context-mismatch では読むだけにし、送り直しの操作を置かない', () => {
  it.each([['correction', correctionPath, correctionTitle], ['void', voidPath, voidTitle]] as const)('%s', async (kind, path, title) => {
    clockAt(noon)
    const kit = servePreinterviews(pis())
    show(nurseA)
    await openP('e-1')
    const dialog = await (kind === 'correction' ? openCorrection('pi-a') : openVoid('pi-a'))
    if (kind === 'correction') type(field(dialog, '体重'), '58.4')
    type(reasonBox(dialog), '架空の理由')
    once(kit.server, 'POST', path, () => problem(409, 'preinterview-context-mismatch'))
    press(dialog, submitName[kind])
    await expectSays('この画面は、開いている患者・受付と合いません。記録していません。受付一覧から開き直してください。')
    const open = dialogOf(title)
    if (open !== null) {
      expect(within(open).queryByRole('button', { name: resendName })).toBeNull()
      const submit = within(open).queryByRole<HTMLButtonElement>('button', { name: submitName[kind] })
      expect(submit === null || submit.disabled).toBe(true)
      const box = within(open).queryByLabelText<HTMLTextAreaElement>(/^(訂正|取消)の理由/)
      expect(box === null || locked(box)).toBe(true)
      if (kind === 'correction' && queryRow(open, '体重') !== null) expect(locked(field(open, '体重'))).toBe(true)
    }
    expect([...corrections(kit), ...voids(kit)]).toHaveLength(1)
    expect(kit.of('pi-a')).toMatchObject({ voiding: null, versions: [{ versionNumber: 1 }] })
  })
})

describe('V-PI-7・15.2：［訂正する］［取消にする］を出す・出さない組（職種ごとの場所。医事職員は画面P・H に入れないので組に入れない）', () => {
  const authorOnly = '訂正・取消は、記録した職員だけができます。'
  const weight: Values = { 'i-weight': '58.4' }
  const mine = (by: { staffId: string; displayName: string }, profession: string) => [
    preinterview('own', 'e-1', '2026-12-17T10:01:00', weight, { by, profession }),
    preinterview('own-voided', 'e-1', '2026-12-17T10:02:00', weight, { by, profession, voiding: voidingBy(by, '2026-12-17T10:05:00', '架空の理由') }),
    preinterview('other', 'e-1', '2026-12-17T10:03:00', weight, { by: nurseB }),
    preinterview('other-voided', 'e-1', '2026-12-17T10:04:00', weight, { by: nurseB, voiding: voidingBy(nurseB, '2026-12-17T10:06:00', '架空の理由') }),
  ]
  const buttons = (id: string) => [cardButton(id, '訂正する') !== null, cardButton(id, '取消にする') !== null]
  function expectAuthorButtons(): void {
    expect({ own: buttons('own'), voided: buttons('own-voided'), other: buttons('other'), otherVoided: buttons('other-voided') }).toEqual({ own: [true, true], voided: [false, false], other: [false, false], otherVoided: [false, false] })
    expect(says(card('other'), authorOnly)).toBe(true)
    expect(says(card('own'), authorOnly)).toBe(false)
  }
  const nurseStaff = { staffId: 'n-1', displayName: '架空 看子' }
  const doctorStaff = { staffId: 'd-1', displayName: '架空 一郎' }

  it.each([['看護師', nurseA, nurseStaff, 'nurse'], ['医師', physicianA, doctorStaff, 'physician']] as const)('%s：画面P と過去の記録では、自分の取消していない予診にだけ出る。ほかの職員の予診には、できない理由が出る', async (_, session, staff, profession) => {
    clockAt(noon)
    servePreinterviews(mine(staff, profession), { me: staff })
    show(session)
    await openP('e-1')
    await cardShown('own')
    expectAuthorButtons()
    await openH()
    await showVoided()
    await cardShown('own-voided')
    expectAuthorButtons()
  })

  it('医師：診察画面では、自分の予診にも［訂正する］［取消にする］を出さない。版は開ける', async () => {
    clockAt(noon)
    const kit = servePreinterviews(mine(doctorStaff, 'physician'), { me: doctorStaff })
    kit.correctedElsewhere('own', { 'i-weight': '58.5' })
    show(physicianA)
    await openFromReception('e-1', '診察画面を開く')
    await cardShown('own')
    for (const id of ['own', 'own-voided', 'other', 'other-voided']) expect(buttons(id)).toEqual([false, false])
    expect(cardButton('own', '古い版を見る')).not.toBeNull()
  })

  it('管理栄養士：過去の記録で、自分の身長・体重の予診にだけ出る', async () => {
    clockAt(noon)
    servePreinterviews(mine(dietitian, 'dietitian'), { me: dietitian, scope: 'height-weight' })
    await openHistoryOfP1(dietitianA)
    await showVoided()
    await cardShown('own-voided')
    expectAuthorButtons()
  })

  it('［古い版を見る］は、第2版以降か取消した予診にだけ出る', async () => {
    clockAt(noon)
    const kit = servePreinterviews(mine(nurseStaff, 'nurse'))
    kit.correctedElsewhere('other', { 'i-weight': '58.5' })
    show(nurseA)
    await openP('e-1')
    await cardShown('own')
    expect(['own', 'own-voided', 'other', 'other-voided'].map((id) => cardButton(id, '古い版を見る') !== null)).toEqual([false, true, true, true])
    expect(button(await openVersions('other'), '閉じる')).toBeTruthy()
  })
})
