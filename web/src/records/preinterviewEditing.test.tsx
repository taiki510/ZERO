// #531（予診の訂正・取消の画面）の、実装者の試験。受入テスト（preinterview*.acceptance.test.tsx）が見ない、実装で決めた細部と、
// 実装前の確かめで臨床安全が推奨した3件（送り直しの 409 の後の続き、読み直しの途中で閉じる、取消の1回目の 403）を確かめる。
// 部品と偽のサーバーは preinterviewEditKit.test.tsx。架空の患者だけを使う。
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { MeasurementItem, PreinterviewRow } from './preinterview'
import { changesText, diffRows, isChanged, measurementsOf, touchedOnly } from './preinterviewEdit'
import {
  button, card, chooseReason, clockAt, correctionPath, corrections, correctionTitle, dialogClosed, dialogOf, dietitian, dietitianA, expectSays, field, focusKept, holder, nowText, nurseA, once, openCorrection, openH, openHistoryOfP1, openP, openVersions, openVoid,
  preinterview, press, problem, reasonBox, reply, resendName, says, screenSays, servePreinterviews, settle, show, submitName, textOf, type, voidPath, voids, voidTitle, wholeText, type Kit,
} from './preinterviewEditKit.test'

const offline = () => Promise.reject(new TypeError('offline'))
const denies = /していません|できませんでした/
let kit: Kit

beforeEach(() => {
  clockAt('2026-12-17T10:20:00')
  kit = servePreinterviews([
    preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' }),
    preinterview('pi-c', 'e-1', '2026-12-17T10:08:00', { 'i-weight': '586.5' }),
    preinterview('pi-x', 'e-2', '2026-12-17T10:25:00', { 'i-weight': '61.3' }),
  ])
})
async function openNurseP(): Promise<void> {
  show(nurseA)
  await openP('e-1')
}
async function readyToCorrect(id = 'pi-a', weight = '58.4'): Promise<HTMLElement> {
  const dialog = await openCorrection(id)
  type(field(dialog, '体重'), weight)
  type(reasonBox(dialog), '小数点の打ち間違い')
  return dialog
}
async function readyToVoid(id = 'pi-a'): Promise<HTMLElement> {
  const dialog = await openVoid(id)
  type(reasonBox(dialog), '別の患者の予診だった')
  return dialog
}

describe('15.6（HZ-104、PI-H7）：結果が分からない後の送り直しが 409 version-not-latest のとき、職員が今の版を見てから、もう一度押して続けられる', () => {
  it('訂正：言い切らない文で今の版に替わり、触った入力と理由が残り、［訂正を記録する］に戻る。勝手には送らず、押すと今の版の番号と新しい requestId で送る', async () => {
    await openNurseP()
    once(kit.server, 'POST', correctionPath, offline)
    const dialog = await readyToCorrect()
    press(dialog, submitName.correction)
    await expectSays('訂正を記録できたか、確かめられませんでした。', dialog)
    kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    press(dialog, resendName)
    await expectSays('この予診は、今は第2版です。入力は残っています。左の「今の版」を確かめ、直っていなければ、もう一度［訂正を記録する］を押してください。', dialog)
    expect(textOf(dialog)).not.toMatch(denies)
    expect(nowText(dialog, '脈拍')).toBe('76回/分')
    expect(field(dialog, '脈拍').value).toBe('76')
    expect(field(dialog, '体重').value).toBe('58.4')
    expect(reasonBox(dialog).value).toBe('小数点の打ち間違い')
    expect(within(dialog).queryByRole('button', { name: resendName })).toBeNull()
    await settle()
    expect(corrections(kit), '職員が押す前に、番号だけ替えて送らない').toHaveLength(2)

    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)
    const sent = corrections(kit).map((c) => c.body)
    expect(sent.map((b) => b.expectedVersionNumber)).toEqual([1, 1, 2])
    expect(sent[1]!.requestId).toBe(sent[0]!.requestId)
    expect(sent[2]!.requestId).not.toBe(sent[0]!.requestId)
    expect(kit.of('pi-a').versions[2]!.values).toEqual({ 'i-pulse': '76', 'i-weight': '58.4' })
  })

  it('取消：まだ有効だと知らせ、中身が今の版に替わり、理由が残り、［取消にする］に戻る。勝手には送らず、押すと今の版の番号と新しい requestId で送る', async () => {
    await openNurseP()
    once(kit.server, 'POST', voidPath, offline)
    const dialog = await readyToVoid()
    press(dialog, submitName.void)
    await expectSays('取消にできたか、確かめられませんでした。', dialog)
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.4' })
    press(dialog, resendName)
    await expectSays('この予診は、開いた後に訂正されています（今は第2版）。まだ有効な予診です。内容を確かめて、もう一度［取消にする］を押してください。', dialog)
    expect(says(dialog, '体重 58.4 kg')).toBe(true)
    expect(says(dialog, '584.0')).toBe(false)
    expect(reasonBox(dialog).value).toBe('別の患者の予診だった')
    await settle()
    expect(voids(kit)).toHaveLength(2)

    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    const sent = voids(kit).map((c) => c.body)
    expect(sent.map((b) => b.expectedVersionNumber)).toEqual([1, 1, 2])
    expect(sent[2]!.requestId).not.toBe(sent[0]!.requestId)
    expect(kit.of('pi-a').voiding).not.toBeNull()
  })
})

describe('15.6（HZ-104、V-PI-12）：409 の後、替わった中身を見る前に続けて押した2回目では送られない。間を置いて押せば送れる', () => {
  const kinds = {
    correction: { ready: readyToCorrect, title: correctionTitle, sent: () => corrections(kit), path: correctionPath, unknown: '訂正を記録できたか、確かめられませんでした。', first: '（今は第2版）', again: 'この予診は、今は第2版です。入力は残っています。' },
    void: { ready: readyToVoid, title: voidTitle, sent: () => voids(kit), path: voidPath, unknown: '取消にできたか、確かめられませんでした。', first: 'まだ取消していません。', again: 'まだ有効な予診です。' },
  } as const
  /** 押しの間を測る時計。実際の時間で測ると、混んだ所で「続けて」が「間を置いて」になり、落ちるため。 */
  let clock = 5_000
  beforeEach(() => {
    vi.spyOn(performance, 'now').mockImplementation(() => clock)
  })
  afterEach(() => {
    vi.restoreAllMocks()
  })
  /** マウスの押し（detail は続けて押した回数。間が OS の2度押しの長さを超えた2回目は、1 で届く）。 */
  const clickBy = (dialog: HTMLElement, name: string, detail: number) => fireEvent.click(button(dialog, name), { detail })

  /** 409 で第2版に替わった窓を作る。どの道でも、最後の押しは［訂正を記録する］［取消にする］と同じ場所。 */
  async function toReplaced(kind: keyof typeof kinds, way: '最初の送信' | '送り直し' | '［もう一度読み込む］'): Promise<HTMLElement> {
    const k = kinds[kind]
    await openNurseP()
    const dialog = await k.ready()
    if (way === '送り直し') {
      once(kit.server, 'POST', k.path, offline)
      clickBy(dialog, submitName[kind], 1)
      await expectSays(k.unknown, dialog)
    }
    kit.correctedElsewhere('pi-a', { 'i-pulse': '80' })
    if (way === '［もう一度読み込む］') once(kit.server, 'GET', /\/versions$/, offline)
    clickBy(dialog, way === '送り直し' ? resendName : submitName[kind], 1)
    if (way === '［もう一度読み込む］') {
      await waitFor(() => button(dialog, 'もう一度読み込む'))
      clickBy(dialog, 'もう一度読み込む', 1)
    }
    await expectSays(way === '送り直し' ? k.again : k.first, dialog)
    return dialog
  }

  it.each([
    ['correction', '最初の送信'],
    ['correction', '送り直し'],
    ['correction', '［もう一度読み込む］'],
    ['void', '最初の送信'],
    ['void', '送り直し'],
    ['void', '［もう一度読み込む］'],
  ] as const)('%s・%sの後：2回目（2度押しと数えられるもの・数えられないもの）では送らず、窓・入力・知らせが残る。間を置いた1回の押しでは、今の版の番号で送る', async (kind, way) => {
    const k = kinds[kind]
    const dialog = await toReplaced(kind, way)
    const before = k.sent().length
    const shown = textOf(dialog)
    clickBy(dialog, submitName[kind], 2)
    for (const ms of [0, 150, 350, 499]) {
      clock += ms // 替わってから 0・150・500・999 ミリ秒
      clickBy(dialog, submitName[kind], 1)
    }
    await settle()
    expect(k.sent(), '見ていない版へ送った').toHaveLength(before)
    expect(dialogOf(k.title)).toBe(dialog)
    expect(textOf(dialog)).toBe(shown)
    expect(reasonBox(dialog).value).not.toBe('')
    if (kind === 'correction') expect(field(dialog, '体重').value).toBe('58.4')
    expect([kit.of('pi-a').versions.length, kit.of('pi-a').voiding]).toEqual([2, null])

    clock += 200
    clickBy(dialog, submitName[kind], 2) // 連打が続いている間は、時間がたっても受けない
    await settle()
    expect(k.sent()).toHaveLength(before)
    clock += 1000 // 受けなかった最後の押しから1秒
    clickBy(dialog, submitName[kind], 1)
    await dialogClosed(k.title)
    expect(k.sent()).toHaveLength(before + 1)
    expect(k.sent().at(-1)!.body.expectedVersionNumber).toBe(2)
    expect(kind === 'correction' ? kit.of('pi-a').versions.length : kit.of('pi-a').voiding?.reason).toBe(kind === 'correction' ? 3 : '別の患者の予診だった')
  })

  // 替わった時から数えるだけだと、約600ミリ秒おきの3回目が「1秒を過ぎた押し」として通っていた（PR #1259 の動作確認 R3）
  it.each(['correction', 'void'] as const)('%s：受けなかった押しからも数え直す。600ミリ秒おきに何回押しても送らず、1秒あけた押しで送る', async (kind) => {
    const k = kinds[kind]
    const dialog = await toReplaced(kind, '最初の送信')
    const before = k.sent().length
    for (let i = 0; i < 4; i++) {
      clock += 600
      clickBy(dialog, submitName[kind], 1)
    }
    await settle()
    expect(k.sent(), '見ていない版へ送った').toHaveLength(before)
    expect(dialogOf(k.title)).toBe(dialog)
    clock += 1000
    clickBy(dialog, submitName[kind], 1)
    await dialogClosed(k.title)
    expect(k.sent()).toHaveLength(before + 1)
    expect(k.sent().at(-1)!.body.expectedVersionNumber).toBe(2)
  })

  it.each(['correction', 'void'] as const)('%s：409 がなければ、続けて押した2回目として届いた最初の押しも受ける（押せないボタンを押した直後など）', async (kind) => {
    await openNurseP()
    clickBy(await kinds[kind].ready(), submitName[kind], 2)
    await dialogClosed(kinds[kind].title)
    expect(kinds[kind].sent()).toHaveLength(1)
  })
})

describe('15.6：新しい版があると分かった後に、記録せずに閉じたら、並びを読み直す（古い値を札に残さない）', () => {
  const correctedNotice = 'この予診は、別の画面で先に訂正されています。'
  const listPath = /^\/api\/encounters\/e-1\/preinterviews$/
  const closeAfter = async (kind: 'correction' | 'void', dialog: HTMLElement) => {
    press(dialog, 'やめる')
    if (kind === 'correction') press(dialog, '入力を捨てて閉じる')
    await dialogClosed(kind === 'correction' ? correctionTitle : voidTitle)
  }
  const conflicted = async (kind: 'correction' | 'void'): Promise<HTMLElement> => {
    const dialog = await (kind === 'correction' ? readyToCorrect() : readyToVoid())
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.8' })
    press(dialog, submitName[kind])
    await expectSays('今は第2版', dialog)
    return dialog
  }

  it.each([
    ['correction', '画面P'],
    ['correction', '過去の記録'],
    ['void', '画面P'],
    ['void', '過去の記録'],
  ] as const)('%s・%s：札が今の値と「訂正あり」になり、完了の知らせは出ず、フォーカスは窓を開いたボタンに残る', async (kind, place) => {
    await (place === '画面P' ? openNurseP() : openHistoryOfP1())
    await closeAfter(kind, await conflicted(kind))
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.8kg'))
    expect(textOf(card('pi-a'))).toContain('訂正あり（第2版）')
    expect(textOf(card('pi-a'))).not.toContain('584.0')
    await settle()
    for (const text of ['予診を訂正しました（', '予診を取消しました（', correctedNotice, '読み直しています']) expect(screenSays(text)).toBe(false)
    expect(document.activeElement).toBe(within(card('pi-a')).getByRole('button', { name: kind === 'correction' ? '訂正する' : '取消にする' }))
  })

  it('今の版を読めない段（［もう一度読み込む］）で閉じても、並びを読み直す', async () => {
    await openNurseP()
    once(kit.server, 'GET', /\/versions$/, offline)
    const dialog = await readyToVoid()
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.8' })
    press(dialog, submitName.void)
    await waitFor(() => button(dialog, 'もう一度読み込む'))
    press(dialog, 'やめる')
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.8kg'))
  })

  it('409 がないまま［やめる］で閉じたときは、並びを読み直さない', async () => {
    await openNurseP()
    const dialog = await readyToVoid()
    const before = kit.server.calls.length
    press(dialog, 'やめる')
    await dialogClosed(voidTitle)
    await settle()
    expect(kit.server.calls.length).toBe(before)
  })

  it('並びも読めなかったら、先に訂正されていることと、読み直す操作を出す。読み直せたら今の値になり、フォーカスは body に落ちない', async () => {
    await openNurseP()
    const dialog = await conflicted('void')
    once(kit.server, 'GET', listPath, offline)
    await closeAfter('void', dialog)
    await expectSays(`${correctedNotice}今の並びを読み込めませんでした。`)
    const retry = screen.getByRole('button', { name: 'もう一度読み込む' })
    retry.focus()
    fireEvent.click(retry)
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.8kg'))
    await waitFor(() => expect(screenSays('今の並びを読み込めませんでした。')).toBe(false))
    await focusKept()
  })

  it.each(['画面P', '過去の記録'] as const)('%s：閉じるまでの間に取消されていたら、取消されていると知らせる', async (place) => {
    await (place === '画面P' ? openNurseP() : openHistoryOfP1())
    const dialog = await conflicted('correction')
    kit.voidedElsewhere('pi-a')
    await closeAfter('correction', dialog)
    await expectSays('この予診は、すでに取消されています。')
    await focusKept()
  })

  it('先に終えた別の予診の訂正の読み直しを待つ間に起きても、その訂正の完了の知らせは出る', async () => {
    await openNurseP()
    const held = holder()
    once(kit.server, 'GET', listPath, (c) => held.hold(c))
    press(await readyToCorrect('pi-c', '58.6'), submitName.correction)
    await dialogClosed(correctionTitle)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await closeAfter('void', await conflicted('void'))
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.8kg'))
    await held.deliver(0, (c) => kit.respond(c)!)
    await expectSays('予診を訂正しました（')
    expect(screenSays('予診を読み直しています')).toBe(false)
  })

  it('読み直しの途中で画面が消えたら（ロックなど）、届いた後に要求を1つも送らない', async () => {
    await openHistoryOfP1()
    const dialog = await conflicted('void')
    const held = holder()
    once(kit.server, 'GET', /^\/api\/record-history\/p-1$/, (c) => held.hold(c))
    kit.voidedElsewhere('pi-a') // 並びにないので、残っていれば版の読みへ続く
    await closeAfter('void', dialog)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = kit.server.calls.length
    await held.deliver(0, (c) => kit.respond(c)!)
    await settle()
    expect(kit.server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual([])
  })
})

describe('15.7 の3〜5（HZ-131、PI-H8）：409 の後の今の版の読み直しが遅れている間に窓を閉じても、後から届いた版を別の窓・別の患者に当てない', () => {
  /** 409 の後の、pi-a の版の読みを止める。 */
  const holdVersions = () => {
    const held = holder()
    once(kit.server, 'GET', /^\/api\/preinterviews\/pi-a\/versions$/, (c) => held.hold(c))
    return held
  }

  it.each(['correction', 'void'] as const)('%s：閉じて同じ患者の別の予診の窓を開くと、その窓の版・入力・ボタンは変わらない', async (kind) => {
    await openNurseP()
    const held = holdVersions()
    kit.correctedElsewhere('pi-a', { 'i-weight': '583.0' })
    const first = await (kind === 'correction' ? readyToCorrect() : readyToVoid())
    press(first, submitName[kind])
    await waitFor(() => expect(held.pending).toHaveLength(1))
    press(first, 'やめる')
    await dialogClosed(kind === 'correction' ? correctionTitle : voidTitle)

    const dialog = await readyToCorrect('pi-c', '58.6')
    await held.deliver(0, (c) => kit.respond(c)!)
    await settle()
    expect(dialogOf(correctionTitle)).toBe(dialog)
    expect(nowText(dialog, '体重')).toBe('586.5kg')
    expect(field(dialog, '体重').value).toBe('58.6')
    for (const wrong of ['583.0', '第2版です', '先に訂正しています']) expect(textOf(dialog)).not.toContain(wrong)
    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)
    expect(kit.of('pi-c').versions.map((v) => v.values['i-weight'])).toEqual(['586.5', '58.6'])
    expect(kit.of('pi-a').versions.map((v) => v.values['i-weight'])).toEqual(['584.0', '583.0'])
  })

  it('閉じて別の患者の予診の訂正の窓を開くと、P1 の版は出ず、P2 の予診にだけ書く', async () => {
    await openNurseP()
    const held = holdVersions()
    kit.correctedElsewhere('pi-a', { 'i-weight': '583.0' })
    const first = await readyToCorrect()
    press(first, submitName.correction)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    press(first, 'やめる')
    await dialogClosed(correctionTitle)
    await openP('e-2')
    const dialog = await readyToCorrect('pi-x', '61.5')
    await held.deliver(0, (c) => kit.respond(c)!)
    await settle()
    expect(nowText(dialog, '体重')).toBe('61.3kg')
    expect(wholeText()).not.toContain('583.0')
    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)
    expect(corrections(kit).map((c) => [c.path, c.body.patientId, c.body.encounterId])).toEqual([
      ['/api/preinterviews/pi-a/corrections', 'p-1', 'e-1'],
      ['/api/preinterviews/pi-x/corrections', 'p-2', 'e-2'],
    ])
  })
})

describe('15.7 の3〜5：守りを1つずつ外して落ちる試験がなかった所', () => {
  const versionsPath = /\/versions$/

  it.each(['correction', 'void'] as const)('%s：描き直しの前に2回目の押しが届いても、1回だけ送る', async (kind) => {
    await openNurseP()
    const dialog = await (kind === 'correction' ? readyToCorrect() : readyToVoid())
    const target = button(dialog, submitName[kind])
    await act(async () => {
      target.click()
      target.click()
    })
    await dialogClosed(kind === 'correction' ? correctionTitle : voidTitle)
    expect(kind === 'correction' ? corrections(kit) : voids(kit)).toHaveLength(1)
  })

  it('409 の後の今の版の読み直しの途中で画面が消えたら（ロックなど）、届いた後に要求を1つも送らない', async () => {
    await openNurseP()
    kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    const held = holder()
    once(kit.server, 'GET', versionsPath, (c) => held.hold(c))
    press(await readyToCorrect(), submitName.correction)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = kit.server.calls.length
    await held.deliver(0, (c) => kit.respond(c)!)
    await settle()
    expect(kit.server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual([])
  })

  /** 版の読みが、別の患者・別の予診の版を返した。 */
  const wrongs = [
    ['別の患者', { patientId: 'p-2' }],
    ['同じ患者の別の予診', { preinterviewId: 'pi-c' }],
  ] as const
  const answerWrong = (over: object) =>
    once(kit.server, 'GET', versionsPath, () =>
      reply({ patientId: 'p-1', encounterId: 'e-1', preinterviewId: 'pi-a', voiding: null, versions: [{ versionId: 'x-v9', versionNumber: 9, measuredAt: '2026-12-17T01:25:00Z', recordedAt: '2026-12-17T01:26:00Z', recordedBy: { staffId: 'n-1', displayName: '架空 看子' }, profession: 'nurse', measurements: [{ measurementId: 'x', itemId: 'i-weight', itemName: '体重', standardKind: 'body_weight', unit: 'kg', value: '99.9' }], interview: null, correctionReason: null }], ...over }),
    )
  it.each(wrongs)('版の読みの応答が%sのもの：409 の後の窓にも、版の窓にも、その値を出さず、読めなかったとして読み直してもらう', async (_, over) => {
    await openNurseP()
    kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    answerWrong(over)
    const dialog = await readyToCorrect()
    press(dialog, submitName.correction)
    await expectSays('予診を読み込めませんでした。', dialog)
    expect(wholeText()).not.toContain('99.9')
    expect(within(dialog).queryByRole('button', { name: submitName.correction })).toBeNull()
    press(dialog, 'やめる')
    await dialogClosed(correctionTitle)

    await openP('e-1') // 第2版の札にして、版の窓を開く
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('76回/分'))
    answerWrong(over)
    const versions = await openVersions('pi-a')
    await expectSays('予診を読み込めませんでした。', versions)
    expect(wholeText()).not.toContain('99.9')
  })

  it('続けて2件を訂正し、先の読み直しが後から届いても、並びを古い値に戻さず、知らせを上書きしない', async () => {
    await openNurseP()
    const held = holder()
    let old: Response | undefined
    once(kit.server, 'GET', /^\/api\/encounters\/e-1\/preinterviews$/, (c) => {
      old = kit.respond(c)
      return held.hold(c)
    })
    press(await readyToCorrect(), submitName.correction)
    await dialogClosed(correctionTitle)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    press(await readyToCorrect('pi-c', '58.6'), submitName.correction)
    await dialogClosed(correctionTitle)
    await waitFor(() => expect(textOf(card('pi-c'))).toContain('58.6kg'))
    await held.deliver(0, () => old!)
    await settle()
    expect(textOf(card('pi-c'))).toContain('58.6kg')
    expect(textOf(card('pi-a'))).toContain('58.4kg')
    expect(screen.getAllByText(/予診を訂正しました（/)).toHaveLength(1)
  })
})

describe('15.6：断られたとき', () => {
  it.each([
    ['権限', () => reply({ title: 'x', status: 403 }, 403), 'この予診を取消にする権限がありません。'],
    ['記録した職員でない', () => problem(403, 'not-preinterview-author'), '訂正・取消は、記録した職員だけができます。'],
  ] as const)('取消の1回目の 403（%s）：理由を出して［閉じる］だけにし、閉じても取消したと出さない', async (_, answer, text) => {
    await openNurseP()
    once(kit.server, 'POST', voidPath, answer)
    const dialog = await readyToVoid()
    press(dialog, submitName.void)
    await expectSays(text, dialog)
    for (const name of [submitName.void, resendName, 'やめる']) expect(within(dialog).queryByRole('button', { name })).toBeNull()
    press(dialog, '閉じる')
    await dialogClosed(voidTitle)
    await settle()
    expect(screenSays('予診を取消しました（')).toBe(false)
    expect(textOf(card('pi-a'))).toContain('584.0')
    expect(voids(kit)).toHaveLength(1)
    await focusKept()
  })

  it('409 の後に今の版を読めないと、古い版のまま送れず、［もう一度読み込む］で読み直して続けられる', async () => {
    await openNurseP()
    kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    once(kit.server, 'GET', /\/versions$/, offline)
    const dialog = await readyToCorrect()
    press(dialog, submitName.correction)
    await waitFor(() => button(dialog, 'もう一度読み込む'))
    expect(within(dialog).queryByRole('button', { name: submitName.correction })).toBeNull()
    press(dialog, 'もう一度読み込む')
    await expectSays('（今は第2版）', dialog)
    expect(field(dialog, '体重').value).toBe('58.4')
    expect(reasonBox(dialog).value).toBe('小数点の打ち間違い')
  })

  it('先に訂正された今の版が、触った欄だけ入力と同じで、ほかの欄が変わっている：「内容は同じ」と言わず、ほかのところが変わっていると知らせて閉じるだけにする', async () => {
    await openNurseP()
    const dialog = await readyToCorrect()
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.4', 'i-pulse': '76' })
    press(dialog, submitName.correction)
    await expectSays('この予診は、今は第2版です。あなたが直したところは、今の版と同じです。ほかのところは、今の版で変わっています。', dialog)
    expect(says(dialog, '内容は、あなたの入力と同じです')).toBe(false)
    expect(within(dialog).queryByRole('button', { name: submitName.correction })).toBeNull()
    press(dialog, '閉じる')
    await dialogClosed(correctionTitle)
    await focusKept()
  })
})

describe('15.3・15.6：欄の誤りと、新規の予診で応答がないとき', () => {
  it('訂正の理由の欄に、相手の患者を書かない注意が出る', async () => {
    await openNurseP()
    expect(says(await openCorrection('pi-a'), '取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。')).toBe(true)
  })

  it('訂正の聞き取りに使えない文字（予診の符号のない、欄の誤りの 400）：「確かめられませんでした」とせず、欄の下に誤りを出して、直して送れる', async () => {
    await openNurseP()
    once(kit.server, 'POST', correctionPath, () => reply({ title: 'x', status: 400, errors: { interview: ['使えない文字が含まれています'] } }, 400))
    const dialog = await readyToCorrect()
    press(dialog, submitName.correction)
    await expectSays('使えない文字が含まれています', dialog)
    expect(within(dialog).queryByRole('button', { name: resendName })).toBeNull()
    type(field(dialog, '聞き取り'), '架空の聞き取り')
    expect(says(dialog, '使えない文字が含まれています')).toBe(false)
    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)
    expect(kit.of('pi-a').versions[1]!.interview).toBe('架空の聞き取り')
  })

  const createPath = /^\/api\/encounters\/e-1\/preinterviews$/
  it.each([
    ['応答がない', offline],
    ['5xx', () => reply({ title: 'x', status: 500 }, 500)],
  ] as const)('新規の予診で%s：「記録できませんでした」と言い切らず、並びを読み直して確かめてもらう。届いていれば並びに出る', async (_, answer) => {
    await openNurseP()
    const form = screen.getByRole('form', { name: '予診を記録する' })
    once(kit.server, 'POST', createPath, () => {
      kit.pis.push(preinterview('pi-new', 'e-1', '2026-12-17T10:19:00', { 'i-pulse': '68' }))
      return answer()
    })
    type(within(form).getByLabelText(/^脈拍/), '68')
    press(document.body, '予診を記録する') // ボタンは form の外の、下に留めた帯にある（#1362）
    await expectSays('予診を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。同じ内容を送るので、二重には記録しません。')
    expect(wholeText()).not.toMatch(denies)
    await waitFor(() => expect(textOf(card('pi-new'))).toContain('68回/分'))
  })

  it('新規の予診の聞き取りに使えない文字：サーバーの文を出し、入力を残す', async () => {
    await openNurseP()
    const form = screen.getByRole('form', { name: '予診を記録する' })
    once(kit.server, 'POST', createPath, () => reply({ title: 'x', status: 400, errors: { interview: ['使えない文字が含まれています'] } }, 400))
    type(within(form).getByLabelText(/^聞き取り/), '架空の聞き取り')
    press(document.body, '予診を記録する') // ボタンは form の外の、下に留めた帯にある（#1362）
    await expectSays('使えない文字が含まれています')
    expect(within(form).getByLabelText<HTMLTextAreaElement>(/^聞き取り/).value).toBe('架空の聞き取り')
  })
})

describe('15.4・15.6：終わった後の知らせの場合分け', () => {
  it('受付の状態を読めないときは、「予診待ちに戻りません」と言い切らず、受付一覧で確かめてもらう', async () => {
    await openNurseP()
    const dialog = await readyToVoid()
    once(kit.server, 'GET', /^\/api\/encounters\/e-1$/, offline)
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    await expectSays('予診を取消しました（10:20）。')
    await expectSays('この受付が「予診待ち」に残っているかは、受付一覧で確かめてください。この患者の予診がまだなら、下の欄で記録してください。')
    expect(screenSays('「予診待ち」に戻りません')).toBe(false)
  })

  it('分からないまま閉じた注意に、対象の予診の測った日時を出す', async () => {
    await openNurseP()
    once(kit.server, 'POST', voidPath, offline)
    const dialog = await readyToVoid()
    press(dialog, submitName.void)
    await expectSays('取消にできたか、確かめられませんでした。', dialog)
    press(dialog, 'やめる')
    await dialogClosed(voidTitle)
    await expectSays('対象は、測った日時が 2026/12/17 10:03 の予診です。')
  })

  it('過去の記録で、訂正が記録された後に別の画面で取消されていた：取消されていると知らせ、「予診を訂正しました」と出さない', async () => {
    await openHistoryOfP1()
    once(kit.server, 'POST', correctionPath, (c) => {
      const answer = kit.respond(c)!
      kit.voidedElsewhere('pi-a')
      return answer
    })
    const dialog = await readyToCorrect()
    press(dialog, submitName.correction)
    await dialogClosed(correctionTitle)
    await expectSays('訂正は第2版として記録されていますが、この予診は取消されています。')
    expect(screenSays('予診を訂正しました（')).toBe(false)
  })

  it('管理栄養士の取消：予診の画面を開けないので、正しい患者の記録は看護師か医師に頼む文にし、「予診待ち」に触れない', async () => {
    cleanup()
    clockAt('2026-12-17T10:20:00')
    kit = servePreinterviews([preinterview('pi-d', 'e-1', '2026-12-17T10:03:00', { 'i-weight': '58.4' }, { by: dietitian, profession: 'dietitian' })], { me: dietitian, scope: 'height-weight' })
    await openHistoryOfP1(dietitianA)
    const dialog = await openVoid('pi-d')
    expect(says(dialog, '別の患者の予診だったときは、取消の後、正しい患者の身長・体重の記録を、看護師か医師に頼んでください')).toBe(true)
    type(reasonBox(dialog), '別の患者の予診だった')
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    await expectSays('別の患者の予診だったときは、正しい患者の身長・体重の記録を、看護師か医師に頼んでください。この患者の身長・体重がまだなら、その記録も頼んでください。')
    expect(screenSays('予診待ち')).toBe(false)
  })

  it('過去の記録で、訂正の後の読み直しに開く理由が要ることになっても、理由を選べば新しい値になり、一覧を作り直さない（書きかけの追記を失わない）', async () => {
    await openNurseP()
    await openH()
    const list = screen.getByRole('list', { name: '記録（診療の日時の新しい順）' })
    const dialog = await readyToCorrect()
    // 日付が変わり、本日の受付がなくなった
    clockAt('2026-12-18T08:30:00')
    kit.reasonRequired = true
    press(dialog, submitName.correction)
    await chooseReason()
    await expectSays('予診を訂正しました（')
    expect(screenSays('権限がありません')).toBe(false)
    expect(list.isConnected).toBe(true)
    await waitFor(() => expect(textOf(card('pi-a'))).toContain('58.4kg'))
    expect(corrections(kit)).toHaveLength(1)
  })
})

describe('訂正の表の判定（preinterviewEdit.ts）', () => {
  const item = (itemId: string, over: Partial<MeasurementItem> = {}): MeasurementItem => ({ itemId, code: itemId, standardKind: null, name: itemId, unit: 'kg', decimalPlaces: 1, rangeLow: null, rangeHigh: null, displayOrder: 1, revision: 1, active: true, ...over }) as MeasurementItem
  const row = { versionNumber: 1, measuredAt: '2026-12-17T01:03:27Z', interview: '一行目\r\n二行目', measurements: [{ itemId: '体重', itemName: '体重', unit: 'kg', value: '584.0' }, { itemId: '前の項目', itemName: '前の項目', unit: 'kg', value: '1.25' }] } as unknown as PreinterviewRow

  it('「584」と「584.0」、改行の書き方だけの違いは、変更に数えない', () => {
    const rows = diffRows(row, [item('体重')], false, {})
    expect(rows.filter((r) => isChanged(r, { 体重: '584', interview: '一行目\n二行目', time: '10:03' }))).toEqual([])
    expect(touchedOnly(rows, { 体重: '584', time: '10:04' })).toEqual({ time: '10:04' })
  })

  it('項目の一覧にない値も、行を出して持ち越す（訂正のたびに黙って消えない）', () => {
    const rows = diffRows(row, [item('体重')], false, {})
    expect(measurementsOf(rows, {}, {}).map((m) => [m.itemId, m.value])).toEqual([['体重', 584], ['前の項目', 1.25]])
  })

  it('変更の一覧は、入りきらない名前を「ほか N件」にし、件数は全部を数える', () => {
    const names = Array.from({ length: 12 }, (_, i) => `架空の長い測定項目${i}`)
    const rows = diffRows({ ...row, measurements: [] }, names.map((n) => item(n)), true, {})
    expect(rows).toHaveLength(1) // 身長・体重だけの職員には、ほかの項目を出さない
    const all = diffRows({ ...row, measurements: [] }, names.map((n) => item(n)), false, {})
    const text = changesText(all, Object.fromEntries(names.map((n) => [n, '1'])), 1)
    expect(text).toMatch(/^変更 12件：架空の長い測定項目0、.*ほか \d+件$/)
  })
})
