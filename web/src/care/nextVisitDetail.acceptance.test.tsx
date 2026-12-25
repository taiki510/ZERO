// #561（M5-07「次回の目安」による抽出、リスクA）：作業の詳細（K2）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 確かめるもの：【画面の設計】第1版の1節（読まない範囲）・2節（節「次回の目安」、管理栄養士への案内＝V-50、印）と、確かめの推奨 R3。
// 見える範囲（V-49 と V-50 の並び）は web/e2e/next-visit-follow-up.e2e.ts、閉じる窓は nextVisitClose.acceptance.test.tsx。
// 偽の API で、使う人の操作だけで確かめる。推測した点（P1〜P4）は nextVisitKit.test.tsx の頭。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import {
  backToList, clerk, closedTask, deferred, dietitian, ended, guide, guideRows, guideSection, guideText, json, labTask, lastVisitTrigger, lost, noGuide, nurse, openCloseDialog, openDetail,
  openRow, p2, physician, problem, readsOf, reset, screenText, squeeze, staffA, unread, unreadablePatient, visitTask, withdrawn, withGuide, type Json, type Use,
} from './nextVisitKit.test'

afterEach(reset)

const NO_GUIDE = '次回の目安の記録はありません（1,200日以内）。'
const VISITED = '目安の後に受診があります'
const JUST_CAME = '来たばかりのことがあります。連絡の前に、この受診のことを確かめてください。'
const TO_MAIN_LIST = '予約は、本体の「次回の目安・予約なし」の一覧でこの患者の行を選び、［次の予約を取る］から取れます。目安のメモもそこで見られます。'
const HANDOFF = (button: string) =>
  `あなたの権限で取れるのは、栄養指導の予約だけです。栄養指導の予約があるあいだは、診察の予約がなくても、この患者を拾いません。診察の予約は、医事職員か看護師に頼んでください。作業ごと任せるときは［${button}］を使います。`
/** 「目安がない」と読める文（読めないときは、どこにも出ない）。 */
const SAYS_NONE = /次回の目安(の記録)?は(ありません|なし)/

/** 節の行の値。 */
const row = (name: string) => guideRows().find(([dt]) => dt === name)?.[1]

describe('2.1 K2「次回の目安」の節：読めたとき', () => {
  it('置き場は「拾った理由と抽出の後の印」のすぐ下・「連絡先と予定の経過」の上。4行を、決めた順に出す', async () => {
    await openDetail({ tasks: [withGuide({ latestVisitAfterBase: '2026-11-25' })] })
    const headings = screen.getAllByRole('heading').map((h) => squeeze(h.textContent))
    const at = headings.indexOf('拾った理由と抽出の後の印')
    expect(headings.slice(at, at + 3)).toEqual(['拾った理由と抽出の後の印', '次回の目安（この画面を開いたときの内容）', '連絡先と予定の経過'])
    expect(guideRows().map(([dt]) => dt)).toEqual(['次回の目安の日', '目安を記録した受診', '目安の後の予約', '目安の後の受診'])
    expect(row('目安を記録した受診')).toBe('2026/11/03（火）')
  })

  it.each([
    ['過ぎている', '2026-11-04', '2026/11/04（水）24日過ぎています'],
    ['きのう', '2026-11-27', '2026/11/27（金）1日過ぎています'],
    ['今日', '2026-11-28', '2026/11/28（土）今日です'],
    ['先', '2026-12-10', '2026/12/10（木）あと12日'],
  ])('日数はサーバーの今日で数える（端末の時計を使わない）：%s', async (_label, targetDate, expected) => {
    await openDetail({ tasks: [withGuide({ targetDate, overdue: targetDate < '2026-11-15' })] })
    expect(row('次回の目安の日')).toBe(squeeze(expected))
  })

  it.each([
    ['予約を取らなかった', guide(), '予約を取らなかった'],
    ['予約を取り消した', guide({ category: 'cancelled' }), '予約を取り消した'],
    ['来院しなかった予約だけ', guide({ state: 'noshow_only', overdue: false, category: null }), '来院しなかった予約だけがあります（来院せず、または日が過ぎても予約済みのまま）。'],
    ['知らない状態', guide({ state: 'state-x', overdue: false, category: null }), '不明な状態（state-x）'],
  ])('「目安の後の予約」：%s', async (_label, nextVisitGuide, expected) => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide })] })
    expect(row('目安の後の予約')).toBe(squeeze(expected))
    expect(row('目安の後の受診')).toBe('なし（400日以内）')
  })

  it('予約があるとき：下の「予定の経過」を指し、種類（診察・栄養指導）は分からないと書く（R3・HZ-245）', async () => {
    await openDetail({ tasks: [withGuide({ state: 'booked', overdue: false, category: null })] })
    expect(row('目安の後の予約')).toContain('今日以後の予約があります。日時は下の「予定の経過」で確かめてください。')
    expect(row('目安の後の予約')).toMatch(/種類.*(診察|栄養指導).*分かりません/)
  })

  it('予約がなく、目安の後に受診があるとき（HZ-243）：受診の日と、連絡の前に確かめる注意を出す', async () => {
    await openDetail({ tasks: [withGuide({ latestVisitAfterBase: '2026-11-25' })] })
    expect(row('目安の後の受診')).toContain('2026/11/25（水）')
    expect(guideText()).toContain(VISITED)
    expect(guideText()).toContain(JUST_CAME)
  })

  it.each([
    ['受診がない', guide()],
    ['先の予約がある', guide({ state: 'booked', overdue: false, category: null, latestVisitAfterBase: '2026-11-25' })],
    ['来院しなかった予約だけ', guide({ state: 'noshow_only', overdue: false, category: null, latestVisitAfterBase: '2026-11-25' })],
  ])('受診の注意は、予約がなく受診があるときだけ：%s のときは出ない（いつも出すと読まれなくなる）', async (_label, nextVisitGuide) => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide })] })
    expect(guideRows()).toHaveLength(4)
    expect(screenText()).not.toContain(VISITED)
  })

  it.each([
    ['その後の受診なし', null],
    ['その後の受診あり', '2026-11-25'],
  ])('医師が「出さない」にした（HZ-247）：4行の代わりに、先に医師に確かめる注意を出す。%s', async (_label, latestVisitAfterBase) => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide: { ...withdrawn, latestVisitAfterBase } })] })
    expect(guideText()).toContain('次回の目安は「出さない」')
    expect(guideText()).toContain('2026/11/03（火）の受診で、医師が次回の目安を出さないことにしています。連絡してよいかを、先に医師に確かめてください。')
    expect(guideRows()).toEqual(latestVisitAfterBase === null ? [] : [['その後の受診', expect.stringContaining('2026/11/25（水）')]])
    expect(guideText()).not.toMatch(/過ぎています|あと\d+日/)
    expect(screenText()).not.toContain(VISITED)
  })

  it('目安の記録がない：調べた範囲つきで「ありません」と書き、行は出さない', async () => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide: noGuide, triggers: [lastVisitTrigger] })] })
    expect(guideText()).toBe(squeeze(NO_GUIDE))
  })

  it('電話が要る・まだ早いという判断の文（overdue の訳）は出さない（ADR-0007）', async () => {
    for (const overdue of [true, false]) {
      await openDetail({ tasks: [withGuide({ overdue })] })
      expect(guideText()).not.toMatch(/まだ早い|電話が要|連絡が要|期限|超過/)
      reset()
    }
  })

  it('検査の結果なしの作業には、節を出さない', async () => {
    await openDetail({ tasks: [labTask()] })
    expect(guideSection()).toBeNull()
  })
})

describe('2.2 K2「次回の目安」の節：読めない・読まないとき（「目安はありません」と読ませない）', () => {
  const NOT_IN_USE = '分かりません（「次回の目安」の条件をいまは使っていないため、読んでいません）。'
  const UNAVAILABLE = '次回の目安を読み込めませんでした（目安がないのではありません）。時間をおいて［読み直す］を押してください。'
  it.each([
    ['台帳の登録を終えた（閉じた作業）', unread('enrollment-ended'), { ...closedTask(), enrollment: ended }, '台帳の登録を終えているため、次回の目安は読んでいません。', false],
    ['条件を使っていない（理由に目安がある）', unread('condition-not-in-use'), {}, NOT_IN_USE, false],
    ['条件の設定が読めない', unread('setting-unreadable'), {}, '分かりません（「次回の目安」の条件の設定が読めないため、読んでいません）。管理者に知らせてください。', false],
    ['患者を読めない', unread('source-unavailable'), { patient: unreadablePatient }, '分かりません（連携元を読めません）。', false],
    ['連携元で死亡', unread('source-state'), { patient: { ...(visitTask().patient as Json), sourceState: 'deceased' } }, '分かりません（連携元で死亡のため、読んでいません）。', false],
    ['連携元が止まっている', unread('source-unavailable'), {}, UNAVAILABLE, true],
    ['記録の形が違う', unread('malformed'), {}, '次回の目安の記録の形が正しくないため、読めませんでした（目安がないのではありません）。管理者に知らせてください。', false],
    ['知らない理由', unread('reason-x'), {}, '次回の目安を読めませんでした（理由：reason-x。目安がないのではありません）。', true],
  ] as [string, Json, Json, string, boolean][])('%s', async (_label, nextVisitGuide, over, words, retry) => {
    await openDetail({ tasks: [visitTask({ ...over, nextVisitGuide })] })
    expect(guideText()).toBe(squeeze(words) + (retry ? '読み直す' : ''))
    expect(guideText()).not.toMatch(SAYS_NONE)
    expect(guideRows()).toEqual([])
    expect(within(guideSection()!).queryByRole('button', { name: '読み直す' }) !== null).toBe(retry)
  })

  it('台帳の登録を終えた理由は、患者を読めないことより先に決まる', async () => {
    await openDetail({ tasks: [closedTask({ enrollment: ended, patient: unreadablePatient, nextVisitGuide: unread('enrollment-ended') })] })
    expect(guideText()).toBe('台帳の登録を終えているため、次回の目安は読んでいません。')
  })

  it('条件を使っていない医療機関で、理由に次回の目安がないときは、節ごと出さない。見分けは理由の符号でし、文の中身では見分けない', async () => {
    await openDetail({ tasks: [visitTask({ triggers: [{ ...lastVisitTrigger, text: '架空の文：次回の目安の日から15日' }], nextVisitGuide: unread('condition-not-in-use') })], used: ['since'] })
    expect(screenText()).toContain('架空の文：次回の目安の日から15日')
    expect(guideSection()).toBeNull()
    reset()
    await openDetail({ tasks: [visitTask({ triggers: [lastVisitTrigger, { ...(visitTask().triggers as Json[])[0], text: '架空の文' }], nextVisitGuide: unread('condition-not-in-use') })], used: ['since'] })
    expect(guideText()).toBe(squeeze(NOT_IN_USE))
  })

  it('応答に目安の項目そのものがない（null）とき：「ありません」とも、読めた値があるとも書かない', async () => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide: null })] })
    expect(screenText()).not.toMatch(SAYS_NONE)
    expect(screenText()).not.toContain('予約を取らなかった')
  })
})

describe('2.1 予約への案内：予約がなく、連携元が本体で、診察の予約を見られる職種だけ', () => {
  it.each([
    ['看護師', nurse],
    ['医師', physician],
    ['医事職員', clerk],
  ] as [string, Session][])('%s には出す。押すものは足さない', async (_label, session) => {
    await openDetail({ tasks: [withGuide({})] }, session)
    expect(guideText()).toContain(squeeze(TO_MAIN_LIST))
    expect(within(guideSection()!).queryAllByRole('button')).toHaveLength(0)
    expect(within(guideSection()!).queryAllByRole('link')).toHaveLength(0)
  })

  it.each([
    ['先の予約がある', guide({ state: 'booked', overdue: false, category: null }), 'zero'],
    ['来院しなかった予約だけ', guide({ state: 'noshow_only', overdue: false, category: null }), 'zero'],
    ['医師が「出さない」にした', withdrawn, 'zero'],
    ['目安の記録がない', noGuide, 'zero'],
    ['読めない', unread('source-unavailable'), 'zero'],
    ['連携元が本体でない', guide(), 'fixture'],
  ])('看護師でも出さない：%s', async (_label, nextVisitGuide, sourceKind) => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide })], sourceKind })
    expect(screenText()).not.toContain('［次の予約を取る］')
    expect(screenText()).not.toContain('「次回の目安・予約なし」')
  })
})

describe('V-50（画面の試験の分。画面の中の位置は通し試験）：管理栄養士に、診察の予約を頼む案内が電話番号より上に出る（HZ-245）', () => {
  const uses: [string, readonly Use[], Json][] = [
    ['条件を使う', ['guide'], {}],
    ['条件を使わない', ['since'], { triggers: [lastVisitTrigger], nextVisitGuide: unread('condition-not-in-use') }],
  ]
  it.each(uses)('管理栄養士・%s：案内が出て、本体の一覧への案内は出ない', async (_label, used, over) => {
    await openDetail({ tasks: [visitTask(over)], used }, dietitian)
    const section = screen.getByRole('heading', { name: '連絡先と予定の経過' }).closest('section')!
    expect(squeeze(section.textContent).startsWith(squeeze(`連絡先と予定の経過${HANDOFF('担当を決める')}`))).toBe(true) // 見出しのすぐ下（電話番号の上）
    expect(screenText()).not.toContain('「次回の目安・予約なし」')
    expect(screenText()).not.toContain('［次の予約を取る］')
  })

  it('担当がいれば［引き継ぐ］を案内する（画面にあるボタンの名前と同じ）', async () => {
    await openDetail({ tasks: [visitTask({ assignee: { ...staffA, valid: true, isCurrentUser: false } })] }, dietitian)
    expect(screenText()).toContain(squeeze(HANDOFF('引き継ぐ')))
    expect(screen.getByRole('button', { name: '引き継ぐ' })).toBeTruthy()
  })

  it.each([nurse, physician, clerk].flatMap((s) => uses.map(([label, used, over]) => [`${s.roles[0]}・${label}`, s, used, over] as const)))('%s：引き継ぎの案内は出ない', async (_label, session, used, over) => {
    await openDetail({ tasks: [visitTask(over)], used }, session)
    expect(screenText()).not.toContain('栄養指導の予約だけです')
  })

  it.each([
    ['閉じた作業', closedTask(), 'zero'],
    ['検査の結果なしの作業', labTask(), 'zero'],
    ['連携元が本体でない', visitTask(), 'fixture'],
  ])('管理栄養士でも出さない：%s', async (_label, task, sourceKind) => {
    await openDetail({ tasks: [task], sourceKind }, dietitian)
    expect(screenText()).not.toContain('栄養指導の予約だけです')
  })
})

describe('2.4 印：いつの抽出のものかを付ける', () => {
  const text = '次回の目安が変わったか、取り除かれた。先の予約がなく、受診が戻ったことも確かめられていない'
  it('開いた受診中断の作業は「印（日付の抽出）」、閉じた作業は「閉じる前の印（日付の抽出）」。文はサーバーのまま', async () => {
    await openDetail({ tasks: [visitTask({ matchState: 'no_longer_matching', matchStateText: text, visitConfirmable: false })] })
    expect(screenText()).toContain(`印（2026/11/27の抽出）：${text}`)
    expect(screenText()).not.toContain('閉じる前の印')
    reset()
    await openDetail({ tasks: [closedTask({ matchState: 'no_longer_matching', matchStateText: text })] })
    expect(screenText()).toContain(`閉じる前の印（2026/11/27の抽出）：${text}`)
  })
})

describe('［読み直す］と、応答を待つ間の操作', () => {
  const unavailable = visitTask({ nextVisitGuide: unread('source-unavailable') })
  const retry = () => within(guideSection()!).getByRole('button', { name: '読み直す' })
  /** 1回目は読めない。2回目の読みを、試験が答えるまで待たせる。 */
  async function openWithSlowRetry(session: Session = nurse) {
    const second = deferred<Response>()
    const calls = await openDetail({ tasks: [unavailable], detail: (_id, nth) => (nth === 2 ? second.promise : undefined) }, session)
    retry().focus()
    fireEvent.click(retry())
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    return { calls, answer: async (response: Response) => act(async () => second.resolve(response)) }
  }

  it('読めたら値に替わり、消えたボタンの代わりに、この節の見出しにフォーカスを置く（UI-7-6）', async () => {
    const { answer } = await openWithSlowRetry()
    await answer(json(visitTask()))
    await waitFor(() => expect(row('次回の目安の日')).toBe('2026/11/04（水）24日過ぎています'))
    expect(guideText()).not.toContain('読み込めませんでした')
    await waitFor(() => expect(document.activeElement).toBe(within(guideSection()!).getByRole('heading')))
  })

  it('また読めなければ、文とボタンが残る。続けて押せる', async () => {
    const { calls, answer } = await openWithSlowRetry()
    await answer(json(unavailable))
    expect(guideText()).toContain('次回の目安を読み込めませんでした')
    fireEvent.click(retry())
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(3))
  })

  it('待つ間に閉じる窓を開いたら、読めた後もフォーカスは窓の中のまま。窓の患者は変わらない', async () => {
    const { answer } = await openWithSlowRetry()
    const dialog = await openCloseDialog()
    await waitFor(() => expect(dialog.contains(document.activeElement)).toBe(true))
    const before = document.activeElement
    await answer(json(visitTask()))
    await waitFor(() => expect(row('目安の後の予約')).toBe('予約を取らなかった'))
    expect(document.activeElement).toBe(before)
    expect(dialog.textContent).toContain('架空　夏男')
  })

  it('待つ間に連絡の記録を書き始めたら、読めた後もフォーカスを奪わず、書いた文が残る', async () => {
    const { answer } = await openWithSlowRetry()
    fireEvent.click(screen.getByRole('button', { name: '連絡を記録する' }))
    const memo = await screen.findByRole('textbox', { name: /^メモ（方法か結果が/ })
    await act(async () => new Promise((resolve) => window.setTimeout(resolve, 0))) // 書式を開いたときのフォーカスの移しを終わらせる
    memo.focus()
    fireEvent.change(memo, { target: { value: '架空の書きかけ' } })
    await answer(json(visitTask()))
    await waitFor(() => expect(row('目安の後の予約')).toBe('予約を取らなかった'))
    expect(document.activeElement).toBe(memo)
    expect((memo as HTMLTextAreaElement).value).toBe('架空の書きかけ')
  })

  it('待つ間に一覧へ戻って同じ読みの別の患者の作業を開いたら、前の患者の目安を出さない（HZ-006・HZ-007）', async () => {
    const second = deferred<Response>()
    const other = visitTask({ taskId: 't-2', patient: p2, nextVisitGuide: withdrawn })
    const calls = await openDetail({ tasks: [unavailable, other], detail: (id, nth) => (id === 't-1' && nth === 2 ? second.promise : undefined) })
    fireEvent.click(retry())
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    await backToList()
    await openRow('P-0002')
    await waitFor(() => expect(guideText()).toContain('次回の目安は「出さない」'))
    await act(async () => second.resolve(json(visitTask())))
    expect(screen.getByRole('region', { name: 'この作業の患者' }).textContent).toContain('P-0002')
    expect(guideText()).toContain('次回の目安は「出さない」')
    expect(screenText()).not.toContain('予約を取らなかった')
    expect(screenText()).not.toContain('P-0001')
  })

  it('2回押して応答の順が入れ替わっても、後に頼んだ読みの値だけを出す', async () => {
    const replies = [deferred<Response>(), deferred<Response>()]
    const calls = await openDetail({ tasks: [unavailable], detail: (_id, nth) => (nth >= 2 ? replies[nth - 2]?.promise : undefined) })
    fireEvent.click(retry())
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    const again = within(guideSection()!).queryByRole('button', { name: '読み直す' }) as HTMLButtonElement | null
    if (again === null || again.disabled) return // 待つ間は押せない作りなら、入れ替わりは起きない
    fireEvent.click(again)
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(3))
    await act(async () => replies[1].resolve(json(visitTask({ nextVisitGuide: withdrawn }))))
    await act(async () => replies[0].resolve(json(visitTask())))
    expect(guideText()).toContain('次回の目安は「出さない」')
    expect(screenText()).not.toContain('予約を取らなかった')
  })

  it('読み直した応答が別の患者のものなら、目安も患者も出さず、操作も押せない', async () => {
    const { answer } = await openWithSlowRetry()
    await answer(json(visitTask({ patient: p2, nextVisitGuide: withdrawn })))
    expect(screenText()).toContain('作業の患者を確かめられませんでした。')
    expect(guideSection()).toBeNull()
    expect(screenText()).not.toContain('P-0002')
    expect(screen.queryByRole('button', { name: '作業を閉じる' })).toBeNull()
  })

  it.each([
    ['応答が届かない', lost],
    ['500', () => Promise.resolve(json({}, 500))],
    ['404', () => Promise.resolve(problem(404, 'not-found'))],
  ])('読めていた目安を、読み直しの失敗（%s）の後に今の値として残さない', async (_label, fail) => {
    // 閉じる窓の［予約を読み直す］で、読めていた画面を読み直す
    const calls = await openDetail({ tasks: [visitTask()], detail: (_id, nth) => (nth === 2 ? fail() : undefined) })
    expect(row('目安の後の予約')).toBe('予約を取らなかった')
    const dialog = await openCloseDialog()
    fireEvent.click(within(dialog).getByRole('radio', { name: '予約あり' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '予約を読み直す' }))
    await waitFor(() => expect(readsOf(calls, 't-1')).toBe(2))
    await waitFor(() => expect(screenText()).toMatch(/作業を読み込めませんでした|この作業は見つかりません/))
    expect(guideSection()).toBeNull()
    expect(screenText()).not.toMatch(SAYS_NONE)
  })
})
