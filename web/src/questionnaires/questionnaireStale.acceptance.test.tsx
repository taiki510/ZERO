// #546（問診の画面。リスクA）の実装前の受入テスト：60秒ごとの読み直しが失敗したら、古い申告を最新のように見せ続けない（HZ-408 の型）。qa が書いた。
// 設計は【画面の設計】のコメント 3-A'（https://github.com/taiki510/ZERO/issues/546#issuecomment-8021817271）。PR #1118 の2回目の実装前の確かめ（臨床安全）が足りないとした2点目。
// 防ぐ誤り：診察中に、医事職員がアレルギーの申告を「なし」から「あり」に直す。医師の画面の読み直しは失敗し続け、医師は古い「なし」を今の申告と読んで処方する。
// 403 access-reason-required（申告を消す。3-A）は questionnaireScreen の HZ-621 で確かめる。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import {
  answer, asDoctor, callsTo, checked, entry, jst, openExam, openQuestionnaire, passMinute, problem, questionnaire, reply, segment, serve, show, unansweredOf, type Server,
} from './testkit.test'

const human = /^\/api\/encounters\/e-1\/questionnaire$/
const refresh = /^\/api\/encounters\/e-1\/questionnaire\/refresh$/
const before = [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]
const after = [answer('allergies', 'yes', 'ペニシリン（発疹）'), answer('chief_complaint', null, 'のどが渇く')]

/** 印（openToken）を取り直せる口：人の口は今の印を渡し、読み直しの口は今の印でなければ 403。fail があれば、読み直しの口だけが失敗する。 */
function tokenServer(server: Server) {
  const live: { token: string; fail: (() => Response | Promise<Response>) | null } = { token: 'open-1', fail: null }
  server.first = (c) => {
    // 403 のとき、セッションを問い直す作り（UI-6-6）でも、ログイン中のままと答える
    if (c.path === '/api/auth/session') return reply(asDoctor)
    const byHuman = human.test(c.path)
    if (!byHuman && !refresh.test(c.path)) return undefined
    if (!byHuman && live.fail !== null) return live.fail()
    if (!byHuman && c.headers.get('X-Zero-Open-Token') !== live.token) return problem(403, 'refresh-not-opened')
    return reply({ patientId: 'p-1', encounterId: 'e-1', questionnaire: server.at['e-1'].questionnaire, unlinkedFromThisEncounter: [], openToken: byHuman ? live.token : null })
  }
  return live
}
type Live = ReturnType<typeof tokenServer>

/** 別の職員が 10:13 にアレルギーを「なし」から「あり」に直す（サーバーの中だけが変わる）。 */
function otherCorrects(server: Server): void {
  server.at['e-1'].questionnaire = {
    ...server.at['e-1'].questionnaire, changeNumber: 4, entry: entry(after, { versionNumber: 2, enteredAt: jst('10:13') }), unansweredStandardKinds: unansweredOf(after),
    lastChangeKind: 'entry_saved', lastChangedAt: jst('10:13'), changeTiming: 'after-examination-started',
  }
}

const places = ['画面Q', '診察画面'] as const
type Place = (typeof places)[number]
/** 開いて、問診の面（画面Q）か、まとまり（診察画面）と、そこに出ているアレルギー・主訴の申告を読む関数を返す。 */
async function open(place: Place) {
  const area = place === '診察画面' ? await openExam('e-1') : (await openQuestionnaire('e-1'), screen.getByRole('main'))
  const allergy = (): string => (place === '診察画面' ? segment(area, 'アレルギー（申告）') : checked('アレルギー').join())
  const chief = (): string => (place === '診察画面' ? segment(area, '主訴（申告）') : (screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement).value)
  await waitFor(() => expect(allergy()).toContain('なし'))
  return { area, allergy, chief }
}
const note = /問診を読み直せませんでした（(\d\d:\d\d)）。表示は (\d\d:\d\d) の内容です。［読み直す］を押してください。/
const rereads = (area: HTMLElement) => within(area).queryAllByRole('button', { name: '読み直す' })
const expectFresh = (area: HTMLElement) => {
  expect(within(area).queryAllByText('古い表示')).toEqual([])
  expect(area.textContent).not.toContain('読み直せませんでした')
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:12').replace(':00.000Z', ':05.000Z')) })
})

/** 開く（10:12）→ 1回目の読み直しは通る（10:13）→ 別の職員が直す → 2回目が失敗する（10:14）。 */
async function reachStale(place: Place, breakRefresh: (live: Live) => void) {
  const server = serve({ 'e-1': questionnaire('q-1', before) })
  const live = tokenServer(server)
  show(asDoctor)
  const { area, allergy, chief } = await open(place)
  await passMinute()
  expect(callsTo(server, 'GET', refresh).length, '1回目の読み直し').toBeGreaterThan(0)
  expectFresh(area)
  // 診察画面のまとまりには、読み直しが失敗している間だけ［読み直す］を出す
  if (place === '診察画面') expect(rereads(area)).toEqual([])
  otherCorrects(server)
  breakRefresh(live)
  const read = callsTo(server, 'GET', human).length
  await passMinute()
  await waitFor(() => expect(area.textContent).toMatch(note))
  return { server, live, area, allergy, chief, read }
}

const failures: [string, (live: Live) => void][] = [
  ['通信の失敗', (live) => void (live.fail = () => Promise.reject(new TypeError('offline')))],
  ['503', (live) => void (live.fail = () => problem(503, 'unavailable'))],
  // サーバーの側で前の印が使えなくなった（読み直しの口は、人の口で取り直した印でだけ通る）
  ['403 refresh-not-opened', (live) => void (live.token = 'open-2')],
]

describe("HZ-408（3-A'。問診の面と診察画面のまとまり）：60秒ごとの読み直しが失敗したら、古い申告を最新のように見せ続けない", () => {
  it.each(places.flatMap((place) => failures.map(([label, breakRefresh]) => [place, label, breakRefresh] as const)))(
    '%s（%s）：中身を残して「古い表示」の印と、いつの内容かを書いた注意を出す。［読み直す］で人の口から読むと、最新の申告に替わり、印と注意が消える',
    async (place, _, breakRefresh) => {
      const { server, live, area, allergy, chief, read } = await reachStale(place, breakRefresh)
      const expectStale = () => {
        // 時刻は、失敗した時刻と、最後に読めた時刻（開いた時刻 10:12 でも、失敗した時刻でもない）
        expect(area.textContent!.match(note)![2]).toBe('10:13')
        expect(within(area).getAllByText('古い表示').length).toBeGreaterThan(0)
        expect(allergy()).toContain('なし')
        expect(chief()).toContain('のどが渇く')
        expect(area.textContent).not.toContain('この受付に問診はありません')
      }
      expect(area.textContent!.match(note)![1]).toBe('10:14')
      expectStale()
      // 失敗が続いても、印と「いつの内容か」は変わらない
      await passMinute()
      expectStale()
      // 自動で人の口を読まない（職員が見ていないのに閲覧の記録を残さない）
      expect(callsTo(server, 'GET', human)).toHaveLength(read)

      fireEvent.click(rereads(area)[0]!)
      await waitFor(() => expect(allergy()).toContain('あり'))
      await waitFor(() => expectFresh(area))
      expect(callsTo(server, 'GET', human)).toHaveLength(read + 1)
      if (place === '診察画面') {
        expect(allergy()).toContain('ペニシリン（発疹）')
        expect(screen.getByRole('region', { name: '今回の指示' }).textContent).toMatch(/患者の申告：\s*アレルギー\s*あり\s*ペニシリン（発疹）/)
        expect(rereads(area)).toEqual([])
      }

      // 次の60秒の読み直しは、取り直した印で通り、印と注意は戻らない
      live.fail = null
      const automatic = callsTo(server, 'GET', refresh).length
      await passMinute()
      const later = callsTo(server, 'GET', refresh).slice(automatic)
      expect(later.length).toBeGreaterThan(0)
      for (const c of later) expect(c.headers.get('X-Zero-Open-Token')).toBe(live.token)
      expectFresh(area)
      expect(allergy()).toContain('あり')
    },
  )

  it.each(places)('%s：次の60秒の読み直しで読めたら、［読み直す］を押さなくても、最新の申告に替わり、印と注意が消える', async (place) => {
    const { server, live, area, allergy, read } = await reachStale(place, failures[0]![1])
    live.fail = null
    await passMinute()
    await waitFor(() => expect(allergy()).toContain('あり'))
    await waitFor(() => expectFresh(area))
    expect(callsTo(server, 'GET', human)).toHaveLength(read)
  })
})
