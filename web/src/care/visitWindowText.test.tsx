// #1058：受診中断の作業の、閉じる（K6）・取り消す（K7）・誤記の印（K5）の窓の文。チケットの【画面の設計】の場面 A〜H と、今日の予約がある患者の理由の文。
// 「拾う」「新しい作業ができる」と読める文は、拾う条件がそろっていると分かっているときだけ出す（HZ-231・HZ-219）。
// 文が実際の抽出と合うかは tests/Zero.Api.Tests/CareSupport/Issue561ScreenTextTests.cs。架空の患者・職員だけを使う。
import { fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { Workspace } from '../shell/Workspace'
import {
  choose, closedTask, conditionsOf, dialogText, ended, guide, json, labTask, nurse, openDetail, openRow, person, reset, serve, squeeze, TODAY, unread, unreadablePatient, visitTask,
  type Json, type Server,
} from './nextVisitKit.test'

afterEach(reset)

const booked = guide({ state: 'booked', overdue: false, category: null })
/** 漏れの知らせ（guideAfterClose）が出ない受診中断の作業。 */
const quiet = (over: Json = {}) => visitTask({ visitConfirmable: false, nextVisitGuide: booked, ...over })
const off = (over: Json = {}) => quiet({ nextVisitGuide: unread('condition-not-in-use'), ...over })
const sick = (sourceState: string | null) => person('P-0001', '架空　夏男', 'カクウ　ナツオ', { sourceState })

type Scene = 'A' | 'B' | 'C' | 'D' | 'E' | 'F' | 'G' | 'H'
type Options = Omit<Server, 'tasks'> & { conditionsReply?: 'pending' | 'failed' }
type Raw = readonly [Scene, string, Options, Json, string?]

const none = { used: [] as [] }
const failsafe = { conditions: conditionsOf([], 'failsafe') }
const rows: readonly Raw[] = [
  ['A', '登録を終えた', {}, quiet({ enrollment: ended })],
  ['A', '知らない登録の状態', {}, quiet({ enrollment: { ...ended, status: 'status-x' } })],
  ['A', '登録がない', {}, quiet({ enrollment: null })],
  ['A', '登録を終えた（条件なしより先）', none, off({ enrollment: ended })],
  ['B', '条件を1つも使っていない', none, off()],
  ['B', '条件なし（患者を読めないより先）', none, off({ patient: unreadablePatient })],
  ['C', '設定が読めない', failsafe, quiet({ nextVisitGuide: unread('setting-unreadable') })],
  ['D', '死亡', {}, quiet({ patient: sick('deceased'), nextVisitGuide: unread('source-state') }), '連携元で死亡'],
  ['D', '状態の値がない', {}, quiet({ patient: sick(null), nextVisitGuide: unread('source-state') }), '連携元での状態が不明'],
  ['D', '死亡（最後の抽出で確かめられなかったより先）', {}, quiet({ patient: sick('deceased'), matchState: 'unreadable' }), '連携元で死亡'],
  ['E', '患者を読めない', {}, quiet({ patient: unreadablePatient, nextVisitGuide: unread('source-unavailable') })],
  ['E', '目安が source-unavailable', {}, quiet({ nextVisitGuide: unread('source-unavailable') })],
  ['E', '目安が malformed', {}, quiet({ nextVisitGuide: unread('malformed') })],
  ['E', '応答に目安がない', {}, quiet({ nextVisitGuide: null })],
  ['F', '条件の応答の前', { conditionsReply: 'pending' }, off()],
  ['F', '条件の応答が失敗', { conditionsReply: 'failed' }, off()],
  ['F', '条件が応答に足りない', { conditions: [] }, off()],
  ['G', '最後の抽出で読めなかった', {}, quiet({ matchState: 'unreadable' })],
  ['G', '最後の抽出で対象の外', {}, quiet({ matchState: 'out_of_scope' })],
  ['H', '目安を読めた', {}, quiet()],
  ['H', '目安は読めたが、条件の表示が失敗', { conditionsReply: 'failed' }, quiet()],
  ['H', '予定の超過だけを使う', { used: ['overdue'] }, off()],
  ['H', '最終受診からの期間だけを使う', { used: ['since'] }, off()],
  ['H', '次回の目安だけを使う', { used: ['guide'] }, quiet()],
]
/** 5つ目は、場面の文に入れる「連携元での状態の文」（D だけ）。 */
const cases = rows.map(([scene, label, options, task, state = '']): [Scene, string, Options, Json, string] => [scene, label, options, task, state])

/** 詳細を開く。conditionsReply は、条件の表示（GET /conditions）を返さない・失敗させる。 */
async function open(server: Server, conditionsReply?: 'pending' | 'failed') {
  if (conditionsReply === undefined) return openDetail(server)
  serve(server)
  const inner = globalThis.fetch
  let asked = 0
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    if (String(input) !== '/api/care/conditions') return inner(input, init)
    if (conditionsReply === 'failed') return Promise.resolve(json({}, 500))
    // 「応答の前」：一覧は条件が届くまで出ないので、一覧の画面の読みだけは返し、窓の文に使う本体の読みは返さない。
    // 呼ぶ順：1回目が本体、次が一覧の画面（抽出の後に読む。閉じた作業の絞り込みでもう1回）、行を開くと本体。
    asked += 1
    const list = asked === 2 || (asked === 3 && server.tasks[0].status !== 'open')
    return list ? inner(input, init) : new Promise<Response>(() => undefined)
  }))
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('heading', { name: '台帳の要確認' })
  if (server.tasks[0].status !== 'open') {
    fireEvent.click(screen.getByRole('button', { name: '閉じた作業' }))
    await screen.findByRole('columnheader', { name: '閉じた内容' })
  }
  await openRow((server.tasks[0].patient as { patientKey: { value: string } }).patientKey.value)
  await screen.findByRole('region', { name: 'この作業の患者' })
  return []
}

async function windowOf(button: RegExp, server: Server, conditionsReply?: 'pending' | 'failed') {
  await open(server, conditionsReply)
  fireEvent.click(screen.getByRole('button', { name: button }))
  return screen.findByRole('dialog')
}

/** A〜E では、拾うと読める文が窓のどこにもない。 */
const PICKS = /新しい作業ができます|新しい作業になる|拾い直すことがあります|きっかけになります/
const expectNoPickUp = (scene: Scene, dialog: HTMLElement) => {
  if ('ABCDE'.includes(scene)) expect(dialogText(dialog)).not.toMatch(PICKS)
}

const LEAD = '取り消しは『この患者に対応が要らない』という意味ではありません。'
const cancelTexts: Record<Scene, (state: string) => string> = {
  A: () => 'ただし、台帳の登録を終えているので、新しい作業はできません。',
  B: () => 'ただし、受診中断の条件をいまは1つも使っていないので、新しい作業はできません。',
  C: () => 'ただし、受診中断の条件の設定が読めないので、新しい作業はできません。',
  D: (s) => `ただし、${s}のため、新しい作業はできません。`,
  E: () => 'ただし、この患者の記録をいまは読めないので、新しい作業はできません。受診と予約は、本体で確かめてください。',
  F: () => '受診中断の条件を使っているかを確かめられないので、新しい作業ができるかは分かりません。',
  G: () => '最後の抽出でこの患者の記録を確かめられなかったので、新しい作業ができるかは分かりません。',
  H: () => '次の抽出で条件に当たれば、新しい作業ができます。',
}

describe('REQ-809 HZ-231：K7（作業を取り消す窓）の続く文は、場面と合う', () => {
  it.each(cases)('%s %s', async (scene, _label, { conditionsReply, ...server }, task, state) => {
    const dialog = await windowOf(/^作業を取り消す$/, { ...server, tasks: [task] }, conditionsReply)
    // 注意の知らせの全体を照らす（後ろに別の文が続かない）
    expect(squeeze(within(dialog).getByText(/取り消しは/).textContent)).toBe(squeeze(LEAD + cancelTexts[scene](state)))
    expectNoPickUp(scene, dialog)
  })
})

const retractTexts: Record<Scene, (state: string) => string> = {
  A: () => '印を付けても、拾い直しません（台帳の登録を終えているため）。',
  B: () => '印を付けても、いまは拾い直しません（受診中断の条件を1つも使っていないため）。',
  C: () => '印を付けても、いまは拾い直しません（受診中断の条件の設定が読めないため）。',
  D: (s) => `印を付けても、いまは拾い直しません（${s}のため）。`,
  E: () => '印を付けても、いまは拾い直しません（この患者の記録を読めないため）。',
  F: () => '印を付けた後に拾い直すかは、分かりません（受診中断の条件を使っているかを確かめられないため）。',
  // 閉じた作業の印は閉じる前のものなので、G の条件でも H の文
  G: () => '次の抽出で条件に当たれば、拾い直すことがあります。',
  H: () => '次の抽出で条件に当たれば、拾い直すことがあります。',
}
const KEPT = '印を付けた記録も消えずに残り、「誤記の印あり」と理由を添えて出ます。'
const done = (task: Json): Json => ({ ...task, status: 'done', outcome: 'other', closedAt: '2026-11-22T03:00:00Z', closeNote: '試験' })
const keptText = (dialog: HTMLElement) => squeeze(within(dialog).getByText(/印を付けた記録も消えずに残り/).textContent)

describe('REQ-807 HZ-231：K5（誤記の印の窓）の続く文は、対応済みの作業で場面と合う', () => {
  it.each(cases)('%s %s', async (scene, _label, { conditionsReply, ...server }, task, state) => {
    const dialog = await windowOf(/誤記の印を付ける/, { ...server, tasks: [done(task)] }, conditionsReply)
    expect(keptText(dialog)).toBe(squeeze(KEPT + retractTexts[scene](state)))
    expectNoPickUp(scene, dialog)
  })

  it.each([
    ['開いている作業', visitTask()],
    ['取り消した作業', closedTask({ status: 'cancelled', outcome: null, cancelReason: 'duplicate' })],
  ] as [string, Json][])('%s では、続く文を出さない', async (_label, task) => {
    const dialog = await windowOf(/誤記の印を付ける/, { tasks: [task] })
    expect(keptText(dialog)).toBe(squeeze(KEPT))
    expect(dialogText(dialog)).not.toMatch(/拾い直/)
  })
})

const SILENT = '受診が途切れたままでも拾いません。一覧の「閉じた後も残っている患者」にも出ません。'
const closeTexts: Record<Scene, ((state: string) => string) | null> = {
  A: () => `台帳の登録を終えているので、${SILENT}`,
  B: () => `受診中断の条件をいまは1つも使っていないので、${SILENT}`,
  C: () => `受診中断の条件の設定が読めないので、${SILENT}`,
  D: (s) => `${s}のため、${SILENT}`,
  E: () => `この患者の記録をいまは読めないので、${SILENT}`,
  F: null,
  G: null,
  H: null,
}
/** 「閉じた後：」で始まる知らせの文。2つ以上出ていないことも照らす。 */
function afterOf(dialog: HTMLElement): string {
  const parts = dialogText(dialog).split('閉じた後：')
  expect(parts.length).toBeLessThanOrEqual(2)
  return within(dialog).queryByText(/^閉じた後：/)?.textContent ?? ''
}
const after = (text: string) => `閉じた後：${text}`

describe('REQ-809 HZ-231：K6（作業を閉じる窓）は、漏れの知らせがないとき、拾わない場面を書く', () => {
  it.each(cases)('%s %s', async (scene, _label, { conditionsReply, ...server }, task, state) => {
    const dialog = await windowOf(/^作業を閉じる$/, { ...server, tasks: [task] }, conditionsReply)
    choose(dialog, /その他/)
    const expected = closeTexts[scene]
    expect(squeeze(afterOf(dialog))).toBe(expected === null ? '' : squeeze(after(expected(state))))
    expectNoPickUp(scene, dialog)
    choose(dialog, /予約あり/)
    expect(afterOf(dialog)).toBe('')
  })

  it.each([
    ['H', {}, quiet(), ''],
    ['B（終える操作の文が先）', none, off(), ''],
    ['A', {}, quiet({ enrollment: ended }), 'A'],
  ] as [string, Omit<Server, 'tasks'>, Json, string][])('「他院へ移った」：%s', async (_label, server, task, scene) => {
    const dialog = await windowOf(/^作業を閉じる$/, { ...server, tasks: [task] })
    choose(dialog, /他院へ移った/)
    const fixed = scene === 'A' ? `台帳の登録を終えているので、${SILENT}` : null
    expect(squeeze(afterOf(dialog))).toBe(squeeze(after(fixed ?? `台帳の登録も終えると、${SILENT}`)))
    choose(dialog, '終える')
    expect(squeeze(afterOf(dialog))).toBe(squeeze(after(fixed ?? `台帳の登録も終えるので、${SILENT}`)))
    choose(dialog, '終えない')
    const kept = scene === 'A' ? fixed! : _label.startsWith('B') ? `受診中断の条件をいまは1つも使っていないので、${SILENT}` : null
    expect(squeeze(afterOf(dialog))).toBe(kept === null ? '' : squeeze(after(kept)))
  })

  it('漏れの知らせが出るときは、その知らせだけ', async () => {
    const dialog = await windowOf(/^作業を閉じる$/, { tasks: [visitTask()] })
    choose(dialog, /その他/)
    expect(dialogText(dialog).split('閉じた後：')).toHaveLength(2)
    expect(dialogText(dialog)).not.toContain(squeeze(SILENT))
  })

  it('検査の結果なしの作業には、受診中断の文を出さない', async () => {
    const dialog = await windowOf(/^作業を閉じる$/, { tasks: [labTask({ enrollment: ended })] })
    choose(dialog, /その他/)
    expect(dialogText(dialog)).not.toContain(squeeze(SILENT))
  })
})

describe('REQ-809 HZ-219：今日の予約がある患者では、「受診を確かめた」を選べない理由に「先の予約がなく」と書かない', () => {
  const appointment = (status: string, date: string = TODAY): Json => ({ appointmentRef: `ap-${status}-${date}`, date, start: `${date}T10:00:00+09:00`, status, cancelReason: null })
  const task = (appointments: Json[], over: Json = {}) => visitTask({ visitConfirmable: false, appointments, ...over })
  const TODAY_MATCHING = '選べません：今日の予約がありますが、最後の抽出（2026/11/27）では、その受診をまだ確かめられていません。受診が記録された後に、一覧の［抽出し直す］を押すと選べることがあります。'
  const OLD_MATCHING = '選べません：最後の抽出（2026/11/27）では、先の予約がなく、受診が戻ったことも確かめられていません。予約や受診が後から入ったなら、一覧の［抽出し直す］の後に選べることがあります。'
  const why = (dialog: HTMLElement) => {
    const id = within(dialog).getByRole('radio', { name: /受診を確かめた/ }).getAttribute('aria-describedby')
    return squeeze(id === null ? '' : document.getElementById(id)?.textContent)
  }
  const blocked = async (server: Server) => why(await windowOf(/^作業を閉じる$/, server))

  it.each(['pending', 'booked', 'arrived', 'checked-in', 'fulfilled'])('今日の予約が %s なら、今日の予約の文', async (status) => {
    expect(await blocked({ tasks: [task([appointment(status)])] })).toBe(squeeze(TODAY_MATCHING))
  })

  it.each([
    ['今日が noshow', [appointment('noshow')], {}],
    ['今日が cancelled', [appointment('cancelled')], {}],
    ['今日が entered-in-error', [appointment('entered-in-error')], {}],
    ['先の予約もある', [appointment('booked'), appointment('booked', '2026-12-10')], {}],
    ['先の来院せずもある', [appointment('booked'), appointment('noshow', '2026-12-10')], {}],
    ['サーバーの今日がない', [appointment('booked')], { serverToday: null }],
  ] as [string, Json[], Json][])('%s なら、今の文のまま', async (_label, appointments, over) => {
    expect(await blocked({ tasks: [task(appointments, over)] })).toBe(squeeze(OLD_MATCHING))
  })

  it('目安が変わっただけの印', async () => {
    expect(await blocked({ tasks: [task([appointment('booked')], { matchState: 'no_longer_matching' })] })).toBe(
      squeeze('選べません：次回の目安が変わったか、取り除かれただけです。今日の予約の受診は、まだ確かめられていません。いまの目安を見て、連絡が要らなければ「その他」とメモで閉じてください。'),
    )
  })

  it.each([
    ['条件を1つも使っていない', none],
    ['設定が読めない', failsafe],
  ] as [string, Omit<Server, 'tasks'>][])('%s とき、2文目は抽出し直しても変わらないこと', async (_label, server) => {
    expect(await blocked({ ...server, tasks: [task([appointment('booked')], { nextVisitGuide: unread('condition-not-in-use') })] })).toBe(
      squeeze('選べません：今日の予約がありますが、最後の抽出（2026/11/27）では、その受診をまだ確かめられていません。受診中断の条件をいまは1つも使っていないので、抽出し直しても変わりません。受診を本体で確かめたなら、「その他」とメモで閉じてください。'),
    )
  })
})
