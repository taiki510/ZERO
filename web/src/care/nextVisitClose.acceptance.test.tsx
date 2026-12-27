// #561（M5-07「次回の目安」による抽出、リスクA）：作業を閉じる窓（K6）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 確かめるもの：【画面の設計】第1版の 4.1・4.3、第2版の 4.2（1段落目 1〜5・2段落目 ア〜ウ）、第3版の差し替え1（エ）・差し替え3（422 の文と出し方）、確かめの推奨 R1・R3・R7・R8・R9。
// 4.2 の文が実際の抽出と合うかは tests/Zero.Api.Tests/CareSupport/Issue561ScreenTextTests.cs、窓が画面に収まるか（V-51）は web/e2e/next-visit-follow-up.e2e.ts。
// 作業は 11/19（日本時間）に作り、最後の抽出は 11/27、サーバーの今日は 11/28。推測した点（P1〜P4）は nextVisitKit.test.tsx の頭。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import {
  choose, clerk, closedTask, closesOf, deferred, dialogText, ended, guide, json, labTask, lost, memoOf, noGuide, openClose, p1, p2, problem, readsOf, reset, screenText, squeeze, submitOf,
  unread, visitTask, withdrawn, withGuide, writeMemo, type Json,
} from './nextVisitKit.test'

afterEach(reset)

const why = (dialog: HTMLElement, name: RegExp) => {
  const radio = within(dialog).getByRole('radio', { name }) as HTMLInputElement
  const id = radio.getAttribute('aria-describedby')
  return { disabled: radio.disabled, text: squeeze(id === null ? '' : document.getElementById(id)?.textContent) }
}

// ======================= 4.1「受診を確かめた」を選べない理由 =======================

describe('4.1「受診を確かめた」を選べない理由（HZ-219）', () => {
  const MATCHING = (asOf: string) =>
    `選べません：最後の抽出${asOf}では、先の予約がなく、受診が戻ったことも確かめられていません。予約や受診が後から入ったなら、一覧の［抽出し直す］の後に選べることがあります。`
  const NOT_JUDGED = '選べません：最後の抽出で、この患者の記録を確かめられませんでした。受診を本体で確かめたなら、「その他」とメモで閉じてください。'
  const NOT_YET = '選べません：この作業は、作った後の抽出でまだ確かめていません。一覧の［抽出し直す］の後に選べることがあります。'
  it.each([
    [
      '目安が変わっただけ', { matchState: 'no_longer_matching' },
      '選べません：次回の目安が変わったか、取り除かれただけです。先の予約がなく、受診が戻ったことも確かめられていません。いまの目安を見て、連絡が要らなければ「その他」とメモで閉じてください。',
    ],
    ['条件に当たっている', { matchState: 'matching' }, MATCHING('（2026/11/27）')],
    ['条件に当たっている（抽出の日がない）', { matchState: 'matching', matchStateAsOf: null }, MATCHING('')],
    ['記録を読めなかった', { matchState: 'unreadable' }, NOT_JUDGED],
    ['判定の対象の外', { matchState: 'out_of_scope' }, NOT_JUDGED],
    ['まだ確かめていない', { matchState: null, matchStateAsOf: null }, NOT_YET],
    ['知らない印', { matchState: 'state-x' }, NOT_YET],
  ] as [string, Json, string][])('%s', async (_label, over, expected) => {
    const { dialog } = await openClose({ tasks: [visitTask({ visitConfirmable: false, ...over })] })
    expect(why(dialog, /受診を確かめた/)).toEqual({ disabled: true, text: squeeze(expected) })
    // 取り消すとまた拾う。印を待つ案内は、受診だけがあった作業では事実と違う
    expect(dialogText(dialog)).not.toMatch(/作業を取り消してください|印が付いてから/)
  })

  it.each(['no_longer_matching', 'matching', 'out_of_scope', null])('R1：台帳の登録を終えた患者（印 %s）では、抽出し直しても選べるようにならないので、［抽出し直す］を案内しない', async (matchState) => {
    for (const status of ['ended', 'status-x']) {
      const { dialog } = await openClose({ tasks: [visitTask({ visitConfirmable: false, matchState, enrollment: { ...ended, status } })] })
      const { disabled, text } = why(dialog, /受診を確かめた/)
      expect(disabled).toBe(true)
      expect(text).toContain('選べません：台帳の登録を終えているため、抽出で確かめられません。')
      expect(text).toMatch(/受診を本体で確かめたなら.*「その他」とメモで/)
      expect(dialogText(dialog)).not.toContain('［抽出し直す］')
      reset()
    }
  })

  it.each(['matching', 'no_longer_matching', null])('選べるかはサーバーの visitConfirmable だけで決める（印 %s でも、真なら選べて、理由を出さない）', async (matchState) => {
    const { dialog } = await openClose({ tasks: [visitTask({ matchState, visitConfirmable: true })] })
    expect(why(dialog, /受診を確かめた/)).toEqual({ disabled: false, text: '' })
  })

  it('「連絡がつかない」を選べない理由は、検査の結果なしと同じ文', async () => {
    const { dialog } = await openClose({ tasks: [visitTask({ contacts: [], contactCount: 0 })] })
    expect(why(dialog, /連絡がつかない/)).toEqual({ disabled: true, text: '選べません：連絡の記録がありません。' })
  })
})

// ======================= 4.2「閉じた後：」 =======================

const FIRST = '次の予約を取れないか、医師が新しい目安を記録するかを、先に確かめてください。'
/** 1段落目（今の事実）。 */
const fact = {
  visited: (day: string) => `目安の後の受診（${day}）はありますが、次回の目安の後の予約がありません。${FIRST}`,
  recordedAfter: (day: string) => `この作業を作った日以後の受診（${day}）で記録した次回の目安の後に、予約がありません。${FIRST}`, // R8
  stale:
    'この作業を作った日（2026/11/19）以後の受診は見つからず、次回の目安の後の予約もありません。最後の抽出（2026/11/27）の後に、予約や受診が取り消されたことがあります。' +
    '「受診を確かめた」を選ぶ前に、一覧の［抽出し直す］で確かめ直してください。',
  visitedBefore: (day: string) => `目安の後の受診（${day}。この作業を作る前）はありますが、次回の目安の後の予約がありません。${FIRST}`,
  nothing: '次回の目安の後の予約がありません。',
}
/** 2段落目（閉じた後）。 */
const SILENT = '次回の目安の後の予約がないままでも、もう拾いません。一覧の「閉じた後も残っている患者」にも出ません。'
const after = {
  ended: `台帳の登録を終えているので、${SILENT}`,
  ending: `台帳の登録も終えるので、${SILENT}`,
  undecided: `台帳の登録も終えると、${SILENT}`,
  stays: '次の抽出の後もこのままなら、新しい作業になるか、一覧の「閉じた後も残っている患者」に出ます。欄に出るだけのときは、担当が付きません。',
}
/** 拾い直しの日数を使っていても出さない（第3版の差し替え1）。仕組みに任せて閉じる側に倒れないように。 */
const REPICK = /もう一度拾います|拾い直します|設定の日数/
const PICKS_UP = /新しい作業|もう一度拾います|拾い直します/

/** 窓の知らせが「1段落目 → 閉じた後：2段落目」のとおりで、後ろに別の「拾う」文が続かず、スクロールする中身の外にある。null は、知らせごと出ない。 */
function expectAfter(dialog: HTMLElement, expected: readonly [string, string] | null, because = '') {
  const text = dialogText(dialog)
  if (expected === null) {
    expect(text, because).not.toContain('閉じた後：')
    expect(text, because).not.toContain('次回の目安の後の予約')
    expect(text, because).not.toMatch(PICKS_UP)
    return
  }
  const whole = squeeze(`${expected[0]}閉じた後：${expected[1]}`)
  expect(text, because).toContain(whole)
  const [before, rest] = text.split(whole)
  expect(rest, `${because}：決めた文の後に、別の文が続いている`).not.toMatch(/拾い(ません|ます|直します)|もう一度拾います|新しい作業/)
  expect(before, `${because}：1段落目が2つある`).not.toMatch(/次回の目安の後の?予約(が|も)|目安の後の受診（/)
  expect(squeeze(within(dialog).getByRole('region', { name: '閉じ方とメモ' }).textContent), `${because}：スクロールする中身の中にある`).not.toContain('閉じた後：')
}

describe('4.2 の1段落目（S1）：受診の日付がないのに、受診があると読める文を出さない（HZ-219）', () => {
  const day = (iso: string) => iso.replaceAll('-', '/')
  it.each([
    // 番号, 場面, visitConfirmable, 目安, 作業, 期待する文
    ['1', '後の受診が、作業の後の日', true, { latestVisitAfterBase: '2026-11-25' }, {}, fact.visited('2026/11/25')],
    ['1', '後の受診が、作業の後の日', false, { latestVisitAfterBase: '2026-11-25' }, {}, fact.visited('2026/11/25')],
    ['1', '③ 後の受診が、作業と同じ日', true, { latestVisitAfterBase: '2026-11-19' }, {}, fact.visited('2026/11/19')],
    ['1', '受診も、目安の記録も、作業の日以後（1が先）', true, { baseDate: '2026-11-20', targetDate: '2026-11-21', latestVisitAfterBase: '2026-11-25' }, {}, fact.visited('2026/11/25')],
    ['2', '④ 目安を記録した受診が、作業と同じ日', true, { baseDate: '2026-11-19', targetDate: '2026-11-20' }, {}, fact.recordedAfter('2026/11/19')],
    ['2', '目安を記録した受診が、作業の後の日', false, { baseDate: '2026-11-21', targetDate: '2026-11-22' }, {}, fact.recordedAfter('2026/11/21')],
    ['3', '① 予約を取り消した・後の受診なし・基準の日は作業の前', true, { category: 'cancelled' }, { matchState: 'no_longer_matching' }, fact.stale],
    ['3', '② 後の受診が、作業の前の日', true, { latestVisitAfterBase: '2026-11-18' }, {}, fact.stale],
    ['4', '後の受診が、作業の前の日（R7：選べないときだけ）', false, { latestVisitAfterBase: '2026-11-18' }, {}, fact.visitedBefore('2026/11/18')],
    ['5', '予約を取らなかった', false, {}, {}, fact.nothing],
    ['5', '予約を取り消した', false, { category: 'cancelled' }, {}, fact.nothing],
    // 作業は日本時間 11/19 の 0時〜9時に作った（協定世界時では 11/18）
    ['3', '⑤ 早朝に作った作業で、受診はその前の日（協定世界時で比べると、同じ日に見える）', true, { latestVisitAfterBase: '2026-11-18' }, { createdAt: '2026-11-18T15:30:00Z' }, fact.stale],
    ['4', '⑤ 同じ作業で、選べないとき', false, { latestVisitAfterBase: '2026-11-18' }, { createdAt: '2026-11-18T23:59:00Z' }, fact.visitedBefore('2026/11/18')],
    ['1', '早朝に作った作業で、受診が同じ日', true, { latestVisitAfterBase: '2026-11-19' }, { createdAt: '2026-11-18T15:30:00Z' }, fact.visited('2026/11/19')],
  ] as [string, string, boolean, Json, Json, string][])('%s：%s（visitConfirmable=%s）', async (_no, _label, visitConfirmable, guideOver, taskOver, expected) => {
    const { dialog } = await openClose({ tasks: [withGuide(guideOver, { visitConfirmable, matchState: 'matching', ...taskOver })] })
    expectAfter(dialog, [expected, after.stays])
    // 作業の日以後の受診が応答にないとき（3・4・5）は、「受診はあります」「確かめられています」と読める文がない
    const visitDay = (guideOver.latestVisitAfterBase as string | undefined) ?? null
    if (visitDay === null) expect(dialogText(dialog)).not.toMatch(/受診（[\d/]+）はあります/)
    else expect(dialogText(dialog).includes(`受診（${day(visitDay)}）はありますが`)).toBe(expected.startsWith('目安の後の受診（') && !expected.includes('作る前'))
    expect(dialogText(dialog)).not.toContain('受診は確かめられています')
  })

  it('3 で抽出の日がないとき：日付を作らない（「null」「Invalid」などを出さない）', async () => {
    const { dialog } = await openClose({ tasks: [withGuide({}, { matchState: null, matchStateAsOf: null })] })
    const text = dialogText(dialog)
    expect(text).toContain('この作業を作った日（2026/11/19）以後の受診は見つからず')
    expect(text).not.toMatch(/null|undefined|Invalid|NaN|（）/)
  })

  it('1段落目は閉じ方を選び直しても変わらず、「受診を確かめた」は画面で止めない（決めるのはサーバーの visitConfirmable）', async () => {
    const { dialog } = await openClose({ tasks: [withGuide({ category: 'cancelled' })] })
    for (const name of [/受診を確かめた/, /本人が受診を望まない/, /連絡がつかない/, /その他/]) {
      choose(dialog, name)
      expectAfter(dialog, [fact.stale, after.stays], String(name))
    }
    choose(dialog, /受診を確かめた/)
    expect(submitOf(dialog).disabled).toBe(false)
  })
})

describe('4.2 の2段落目（S2）：閉じた後にどうなるかを、言い切れないことは言い切らない（HZ-244）', () => {
  const visited = { latestVisitAfterBase: '2026-11-25' }
  const FACT = fact.visited('2026/11/25')
  it.each([
    ['拾い直しの日数を使わない', null],
    ['拾い直しの日数を使う（使わないときと同じ文。「もう一度拾います」を出さない）', 30],
  ] as const)('%s：閉じ方を選び直すと文も変わる（未選択 → 他院へ移った → 終える → 終えない → その他 → 予約あり → 受診を確かめた）', async (_label, repick) => {
    const { dialog } = await openClose({ tasks: [withGuide(visited)], repick })
    const expectStays = (when: string) => {
      expectAfter(dialog, [FACT, after.stays], when)
      expect(dialogText(dialog), when).not.toMatch(REPICK)
    }
    expectStays('まだ選んでいない')
    choose(dialog, /他院へ移った/)
    expectAfter(dialog, [FACT, after.undecided], '終えるかを選ぶ前')
    expect(dialogText(dialog)).not.toMatch(PICKS_UP)
    choose(dialog, '終える')
    expectAfter(dialog, [FACT, after.ending], '終える')
    expect(dialogText(dialog)).not.toMatch(PICKS_UP)
    choose(dialog, '終えない')
    expectStays('終えない')
    choose(dialog, /その他/)
    expectStays('その他')
    choose(dialog, /予約あり/)
    expectAfter(dialog, null, '予約あり')
    choose(dialog, /受診を確かめた/)
    expectStays('受診を確かめた')
  })

  it('「終える」を選んだ後にほかの閉じ方へ替えたら、登録を終える文を残さない（送る本文にも、登録を終える指示を入れない）', async () => {
    const { calls, dialog } = await openClose({ tasks: [withGuide(visited)] })
    choose(dialog, /他院へ移った/)
    choose(dialog, '終える')
    choose(dialog, /その他/)
    writeMemo(dialog, '架空のメモ')
    expectAfter(dialog, [FACT, after.stays])
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(closesOf(calls)).toHaveLength(1))
    expect(closesOf(calls)[0].body).toEqual({ patientKey: p1.patientKey, expectedVersion: 5, outcome: 'other', note: '架空のメモ' })
  })

  it.each([
    ['ended', null],
    ['ended', 30],
    ['status-x', null],
    ['status-x', 30],
  ])('台帳の登録が有効でない（%s。拾い直しの日数 %s）：どの閉じ方でも、もう拾わないと書き、拾うと読める文が窓のどこにもない', async (status, repick) => {
    const { dialog } = await openClose({ tasks: [withGuide(visited, { visitConfirmable: false, enrollment: { ...ended, status } })], repick })
    expectAfter(dialog, [FACT, after.ended], 'まだ選んでいない')
    for (const name of [/本人が受診を望まない/, /連絡がつかない/, /その他/, /他院へ移った/]) {
      choose(dialog, name)
      expectAfter(dialog, [FACT, after.ended], String(name))
      expect(dialogText(dialog)).not.toMatch(PICKS_UP)
    }
    choose(dialog, /予約あり/)
    expectAfter(dialog, null, '予約あり')
  })

  it('台帳の登録がない応答（null）は、有効でない側に倒す', async () => {
    const { dialog } = await openClose({ tasks: [withGuide(visited, { enrollment: null, visitConfirmable: false })] })
    expectAfter(dialog, [FACT, after.ended])
  })

  it('R9：登録を終えた患者で、選べるが根拠が見当たらないとき（1段落目の3）は、［抽出し直す］でなく「その他」とメモを案内する', async () => {
    const { dialog } = await openClose({ tasks: [withGuide({}, { visitConfirmable: true, enrollment: ended })] })
    const text = dialogText(dialog)
    expect(text).toContain('この作業を作った日（2026/11/19）以後の受診は見つからず、次回の目安の後の予約もありません。')
    expect(text).toContain('「その他」とメモで閉じてください')
    expect(text).toContain(`閉じた後：${after.ended}`)
    expect(text).not.toContain('［抽出し直す］')
    expect(text).not.toMatch(PICKS_UP)
  })

  it('台帳を終えられない職種（医事職員）には終える欄が出ないので、「他院へ移った」でも登録は有効のままの文', async () => {
    const { dialog } = await openClose({ tasks: [withGuide(visited)] }, clerk)
    choose(dialog, /他院へ移った/)
    expect(within(dialog).queryByRole('radio', { name: '終える' })).toBeNull()
    expectAfter(dialog, [FACT, after.stays])
  })

  it.each([
    ['先の予約がある', guide({ state: 'booked', overdue: false, category: null })],
    ['来院しなかった予約だけ', guide({ state: 'noshow_only', overdue: false, category: null })],
    ['「出さない」', withdrawn],
    ['目安の記録がない', noGuide],
    ['まだ日数がたっていない（overdue が偽）', guide({ overdue: false })],
    ['条件を使っていない', unread('condition-not-in-use')],
    ['設定が読めない', unread('setting-unreadable')],
  ] as [string, Json | null][])('漏れが残っていると言えないときは、知らせごと出ない：%s', async (_label, nextVisitGuide) => {
    const { dialog } = await openClose({ tasks: [visitTask({ nextVisitGuide })], repick: 30 })
    expectAfter(dialog, null)
    choose(dialog, /その他/)
    expectAfter(dialog, null)
  })

  // #1058：患者の記録を読めないときは、目安の漏れの知らせは出さず、拾わないことだけを書く。
  it.each([
    ['読めない', unread('source-unavailable')],
    ['応答に目安がない', null],
  ] as [string, Json | null][])('目安を読めないとき（%s）は、漏れの知らせを出さず、拾わないと書く', async (_label, nextVisitGuide) => {
    const { dialog } = await openClose({ tasks: [visitTask({ nextVisitGuide })], repick: 30 })
    choose(dialog, /その他/)
    const text = dialogText(dialog)
    expect(text).toContain('閉じた後：この患者の記録をいまは読めないので、受診が途切れたままでも拾いません。一覧の「閉じた後も残っている患者」にも出ません。')
    expect(text).not.toContain('次回の目安の後の予約')
    expect(text).not.toMatch(PICKS_UP)
  })

  it('検査の結果なしの作業の窓には、目安の知らせを出さない', async () => {
    const { dialog } = await openClose({ tasks: [labTask()] })
    choose(dialog, /その他/)
    expect(dialogText(dialog)).not.toContain('次回の目安')
  })
})

// ======================= 4.3「予約あり」 =======================

describe('4.3「予約あり」：予約の種類は分からないと書く（HZ-245）', () => {
  const KIND_UNKNOWN = 'この画面では、予約の種類（診察・栄養指導）は分かりません。診察の予約かを確かめてください。'
  it('候補の下・［予約を読み直す］の上に出す。栄養指導だけなら閉じずに頼む、も書く（R3）。選ぶまでは出さない', async () => {
    const { dialog } = await openClose({ tasks: [withGuide({ state: 'booked', overdue: false, category: null })] })
    expect(dialogText(dialog)).not.toContain(KIND_UNKNOWN)
    choose(dialog, /予約あり/)
    const text = dialogText(dialog)
    expect(text).toContain(KIND_UNKNOWN)
    expect(text.indexOf('2026/12/10（木）')).toBeLessThan(text.indexOf(KIND_UNKNOWN))
    expect(text.indexOf(KIND_UNKNOWN)).toBeLessThan(text.indexOf('予約を読み直す'))
    expect(text.slice(text.indexOf(KIND_UNKNOWN))).toMatch(/栄養指導(の予約)?だけなら.*閉じず.*診察の予約.*(頼|依頼)/)
  })
  it('職種で分けない（医事職員にも同じ文）', async () => {
    const { dialog } = await openClose({ tasks: [visitTask()] }, clerk)
    choose(dialog, /予約あり/)
    expect(dialogText(dialog)).toContain(KIND_UNKNOWN)
  })
})

// ======================= 失敗・結果が分からない・読み直しを待つ間 =======================

describe('窓を開いた後に事実が変わったとき：窓の文が、読み直した事実に替わる（HZ-225）', () => {
  /** 第3版の差し替え3。どの理由かは、読み直した後の「選べません：…」の行に出す。 */
  const NOT_ALLOWED = 'この閉じ方は、いまの作業の状態では選べません。作業は閉じていません。読み直した内容を確かめて、閉じ方を選び直してください。'
  const CHOOSE = '閉じ方を選んでください'
  const bookedTask = withGuide({ state: 'booked', overdue: false, category: null }, { matchState: 'no_longer_matching', matchStateText: '条件に当たらなくなった' })
  /** 予約が取り消され、抽出もし直された後の作業。 */
  const cancelledTask = withGuide({ category: 'cancelled' }, { version: 6, matchState: 'matching', visitConfirmable: false, appointments: [] })

  it('「受診を確かめた」が 422 で断られた：理由を書き、選択だけを外し、メモを残す。予約がなくなったことが「閉じた後：」で伝わる', async () => {
    const { calls, dialog } = await openClose({
      tasks: [bookedTask], detail: (_id, nth) => (nth >= 2 ? json(cancelledTask) : undefined), post: () => problem(422, 'outcome-not-allowed'),
    })
    expectAfter(dialog, null, '予約があるうちは出ない')
    choose(dialog, /受診を確かめた/)
    writeMemo(dialog, '架空のメモ')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(dialogText(dialog)).toContain(squeeze(NOT_ALLOWED)))
    expect(dialogText(dialog), '理由は、閉じ方の下の行に任せる').not.toContain('のどちらか')
    await waitFor(() => expectAfter(dialog, [fact.nothing, after.stays]))
    expect(why(dialog, /受診を確かめた/).text).toContain('選べません：最後の抽出（2026/11/27）では、先の予約がなく')
    expect(within(dialog).getAllByRole('radio').some((r) => (r as HTMLInputElement).checked)).toBe(false)
    expect(memoOf(dialog).value).toBe('架空のメモ')
    expect(submitOf(dialog).disabled).toBe(true)
    // 次に選んだ閉じ方は、読み直した版で送る
    choose(dialog, /その他/)
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(closesOf(calls)).toHaveLength(2))
    expect(closesOf(calls)[1].body).toEqual({ patientKey: p1.patientKey, expectedVersion: 6, outcome: 'other', note: '架空のメモ' })
  })

  it('「連絡がつかない」が 422 で断られた（連絡の記録に誤記の印が付いていた）：どの理由かが、その閉じ方の下の「選べません：…」で分かる', async () => {
    const { dialog } = await openClose({
      tasks: [withGuide({})], detail: (_id, nth) => (nth >= 2 ? json(withGuide({}, { version: 6, contacts: [], contactCount: 0 })) : undefined), post: () => problem(422, 'outcome-not-allowed'),
    })
    choose(dialog, /連絡がつかない/)
    expect(why(dialog, /連絡がつかない/)).toEqual({ disabled: false, text: '' })
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(dialogText(dialog)).toContain(squeeze(NOT_ALLOWED)))
    await waitFor(() => expect(why(dialog, /連絡がつかない/)).toEqual({ disabled: true, text: '選べません：連絡の記録がありません。' }))
  })

  it('422 の知らせは、次の閉じ方を選ぶまで残り、選ぶと消える（メモを書いただけでは消えない）。もう一度断られたら、また出る。出ている間は「閉じ方を選んでください」を重ねて出さない', async () => {
    const { calls, dialog } = await openClose({ tasks: [withGuide({ category: 'cancelled' })], post: () => problem(422, 'outcome-not-allowed') })
    expect(dialogText(dialog), '開いた直後は、選ぶよう促す').toContain(CHOOSE)
    const refused = () => {
      const text = dialogText(dialog)
      expect(text).toContain(squeeze(NOT_ALLOWED))
      expect(text).not.toContain(CHOOSE)
      expect(submitOf(dialog).disabled).toBe(true)
    }
    // 同じ閉じ方を選び直したとき（2回目）も、前の答えを残さない
    for (const times of [1, 2]) {
      choose(dialog, /受診を確かめた/)
      expect(dialogText(dialog), `${times}回目に選んだ後`).not.toContain('この閉じ方は、いまの作業の状態では')
      fireEvent.click(submitOf(dialog))
      await waitFor(() => expect(closesOf(calls)).toHaveLength(times))
      await waitFor(refused)
    }
    writeMemo(dialog, '架空のメモ')
    refused()
    choose(dialog, /その他/)
    expect(dialogText(dialog)).not.toContain('この閉じ方は、いまの作業の状態では')
    expect(memoOf(dialog).value).toBe('架空のメモ')
    expect(submitOf(dialog).disabled).toBe(false)
    expect(closesOf(calls)).toHaveLength(2)
  })

  it.each([
    ['409 version-conflict', () => problem(409, 'version-conflict'), 'この作業は、開いた後に変わりました'],
    ['422 appointment-not-bookable', () => problem(422, 'appointment-not-bookable'), '選んだ予約は、この患者の今日以後の予約として確かめられませんでした。作業は閉じていません。'],
    ['500', () => json({}, 500), '記録できませんでした。入力は残っています。'],
  ])('ほかの失敗の知らせは、閉じ方を選び直しても消さない（消すのは 422 outcome-not-allowed だけ）：%s', async (_label, fail, message) => {
    const { dialog } = await openClose({ tasks: [bookedTask], post: fail })
    choose(dialog, /予約あり/)
    choose(dialog, /2026\/12\/10/)
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(dialogText(dialog)).toContain(squeeze(message)))
    choose(dialog, /その他/)
    expect(dialogText(dialog)).toContain(squeeze(message))
  })

  it.each([
    ['選んだ予約が取り消されていた（422）', 422, 'appointment-not-bookable'],
    ['作業が先に変わっていた（409）', 409, 'version-conflict'],
  ])('「予約あり」が断られた：%s。閉じていないと分かり、ほかの閉じ方を選ぶと、予約がないことが窓に出る', async (_label, status, type) => {
    const { calls, dialog } = await openClose({ tasks: [bookedTask], detail: (_id, nth) => (nth >= 2 ? json(cancelledTask) : undefined), post: () => problem(status, type) })
    choose(dialog, /予約あり/)
    choose(dialog, /2026\/12\/10/)
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    await waitFor(() => expect(within(dialog).queryByRole('radio', { name: /2026\/12\/10/ })).toBeNull())
    expect(submitOf(dialog).disabled).toBe(true)
    choose(dialog, /その他/)
    expectAfter(dialog, [fact.nothing, after.stays])
  })

  it('［予約を読み直す］の応答を待つ間にほかの閉じ方を選び、メモを書く：届いた目安の文に替わり、選択とメモが残る', async () => {
    const second = deferred<Response>()
    const { calls, dialog } = await openClose({ tasks: [bookedTask], detail: (_id, nth) => (nth === 2 ? second.promise : undefined) })
    choose(dialog, /予約あり/)
    fireEvent.click(within(dialog).getByRole('button', { name: '予約を読み直す' }))
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    choose(dialog, /その他/)
    memoOf(dialog).focus()
    writeMemo(dialog, '待つ間に書いた架空のメモ')
    await act(async () => second.resolve(json(cancelledTask)))
    await waitFor(() => expectAfter(dialog, [fact.nothing, after.stays]))
    expect((within(dialog).getByRole('radio', { name: /その他/ }) as HTMLInputElement).checked).toBe(true)
    expect(memoOf(dialog).value).toBe('待つ間に書いた架空のメモ')
    expect(document.activeElement).toBe(memoOf(dialog))
  })

  it('待つ間に「受診を確かめた」を選んでも、読み直しで選べなくなったら送れず、理由が出る', async () => {
    const second = deferred<Response>()
    const { calls, dialog } = await openClose({ tasks: [bookedTask], detail: (_id, nth) => (nth === 2 ? second.promise : undefined) })
    choose(dialog, /予約あり/)
    fireEvent.click(within(dialog).getByRole('button', { name: '予約を読み直す' }))
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    choose(dialog, /受診を確かめた/)
    await act(async () => second.resolve(json(cancelledTask)))
    await waitFor(() => expectAfter(dialog, [fact.nothing, after.stays]))
    expect(why(dialog, /受診を確かめた/).disabled).toBe(true)
    expect(submitOf(dialog).disabled).toBe(true)
    fireEvent.click(submitOf(dialog))
    expect(closesOf(calls)).toHaveLength(0)
  })

  it('読み直しで台帳の登録が終わっていたら、「もう拾いません」の文に替わる', async () => {
    const { dialog } = await openClose({
      tasks: [withGuide({ latestVisitAfterBase: '2026-11-25' })], repick: 30,
      detail: (_id, nth) => (nth >= 2 ? json(withGuide({ latestVisitAfterBase: '2026-11-25' }, { visitConfirmable: false, enrollment: ended })) : undefined),
      post: () => problem(409, 'enrollment-version-conflict'),
    })
    choose(dialog, /他院へ移った/)
    choose(dialog, '終える')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expectAfter(dialog, [fact.visited('2026/11/25'), after.ended]))
    expect(dialogText(dialog)).not.toMatch(PICKS_UP)
  })
})

describe('送信の失敗・結果が分からない・別の患者', () => {
  const task = withGuide({ latestVisitAfterBase: '2026-11-25' })
  it.each([
    ['応答が届かない', lost],
    ['500', () => json({}, 500)],
  ])('%s：窓・選択・メモ・知らせが残り、送り直しは同じ版・同じ本文で送る', async (_label, fail) => {
    const { calls, dialog } = await openClose({ tasks: [task], post: (_url, _body, nth) => (nth === 1 ? fail() : undefined) })
    choose(dialog, /その他/)
    writeMemo(dialog, '架空のメモ')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(dialogText(dialog)).toContain('もう一度［作業を閉じる］を押してください'))
    expectAfter(dialog, [fact.visited('2026/11/25'), after.stays])
    expect(memoOf(dialog).value).toBe('架空のメモ')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(closesOf(calls)).toHaveLength(2)
    expect(closesOf(calls)[1].body).toEqual(closesOf(calls)[0].body)
  })

  it('応答が届かなかったが、作業は閉じていた：送り直しの 409 の後、閉じた作業として出て、もう閉じる操作を出さない', async () => {
    const { dialog } = await openClose({
      tasks: [task], detail: (_id, nth) => (nth >= 2 ? json(closedTask({ version: 6, nextVisitGuide: guide({ latestVisitAfterBase: '2026-11-25' }) })) : undefined),
      post: (_url, _body, nth) => (nth === 1 ? lost() : problem(409, 'version-conflict')),
    })
    choose(dialog, /その他/)
    writeMemo(dialog, '架空のメモ')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(dialogText(dialog)).toContain('もう一度［作業を閉じる］を押してください'))
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(screenText()).toContain('状態：対応済み（その他）'))
    expect(screen.queryAllByRole('button', { name: '作業を閉じる' }).filter((b) => b.closest('[role="dialog"]') === null)).toHaveLength(0)
  })

  it('送っている間は、二度押しでも1回だけ送り、［やめる］も押せない。知らせは消えない', async () => {
    const slow = deferred<Response>()
    const { calls, dialog } = await openClose({ tasks: [task], post: () => slow.promise })
    choose(dialog, /受診を確かめた/)
    const button = submitOf(dialog)
    fireEvent.click(button)
    fireEvent.click(button)
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect((within(dialog).getByRole('button', { name: 'やめる' }) as HTMLButtonElement).disabled).toBe(true))
    expectAfter(dialog, [fact.visited('2026/11/25'), after.stays])
    expect(closesOf(calls)).toHaveLength(1)
    expect(closesOf(calls)[0].body).toEqual({ patientKey: p1.patientKey, expectedVersion: 5, outcome: 'visit_confirmed' })
    await act(async () => slow.resolve(json({ taskId: 't-1', version: 6 })))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(closesOf(calls)).toHaveLength(1)
  })

  it('患者が違うと断られた（patient-mismatch）：窓を閉じて入力を捨て、目安の文も残さない（HZ-006）', async () => {
    const { calls, dialog } = await openClose({ tasks: [task], post: () => problem(409, 'patient-mismatch') })
    choose(dialog, /その他/)
    writeMemo(dialog, '架空のメモ')
    fireEvent.click(submitOf(dialog))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screenText()).toContain('画面の患者と作業の患者が一致しないため、記録しませんでした。')
    expect(screenText()).not.toContain('閉じた後：')
    expect(closesOf(calls)).toHaveLength(1)
  })

  it('窓を開いたまま読み直した応答が、別の患者のものだった：窓を閉じ、その患者の目安を出さず、何も送らない（HZ-006・HZ-007）', async () => {
    const { calls, dialog } = await openClose({
      tasks: [task], detail: (_id, nth) => (nth >= 2 ? json(withGuide({ latestVisitAfterBase: '2026-11-26' }, { patient: p2 })) : undefined),
    })
    choose(dialog, /予約あり/)
    fireEvent.click(within(dialog).getByRole('button', { name: '予約を読み直す' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screenText()).toContain('作業の患者を確かめられませんでした。')
    expect(screenText()).not.toMatch(/P-0002|2026\/11\/26/)
    expect(closesOf(calls)).toHaveLength(0)
  })
})
