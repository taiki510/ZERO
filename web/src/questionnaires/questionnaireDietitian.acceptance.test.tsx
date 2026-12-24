// #546（問診の画面。リスクA）の実装前の受入テスト：管理栄養士が栄養指導の一覧（NW1）から問診を開く入口と、読むだけの画面。qa が書いた。
// 設計は【画面の設計】のコメント 5（https://github.com/taiki510/ZERO/issues/546#issuecomment-8021817271）。docs/specs/questionnaire-intake.md 17.1・17.11 への追加。
// 防ぐ誤り：前に選んだ行の受付が残り、別の患者の画面で前の患者の問診を開く（HZ-006）。同じ日の別の受付の問診を、選んだ行のものとして読む（HZ-113）。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { appointment, detailBody, listBody, patientBody, req, type Who } from '../nutritionRequests/testkit'
import {
  answer, asDietitian, callsTo, holder, image, jst, nav, people, penicillin, problem, questionnaire, reply, serve, show, shownImages, state, strip, visits, type EncounterKey, type Json, type Server,
} from './testkit.test'

type PersonId = keyof typeof people
const who = (id: PersonId): Who => ({ ...people[id], hasSameKana: false, hasActiveIdentityLink: false })
const numberOf = (id: PersonId) => people[id].patientNumber.padStart(7, '0')
const main = () => screen.getByRole('main')
const banner = () => screen.getByRole('region', { name: '開いている患者' }).textContent
/** 続きの要求や読み直しが出る間を置く。 */
const settle = () => act(async () => new Promise((r) => setTimeout(r, 50)))
const reads = (server: Server) => server.calls.filter((c) => c.path.includes('questionnaire'))
/** 左の列の「開いている患者」の組の「問診」（開いた後は状態が付く）。 */
const entrance = () => nav().queryByRole('button', { name: /^問診/ })

type RowKind = '依頼の行' | '予約の行'
/** 栄養指導の一覧の1行：患者と、その行の本日の受付（なければ null）。 */
type Row = readonly [PersonId, EncounterKey | null]
const today: readonly Row[] = [['p-1', 'e-1'], ['p-2', null], ['p-3', 'e-4']]

const q1 = () => questionnaire('q-1', penicillin, { images: [image('img-p1')] })
const q4 = () => questionnaire('q-4', [answer('allergies', 'yes', '架空軟膏Z（かぶれ）')], { images: [image('img-p3')] })

/** 管理栄養士のサーバー。受付の読みは権限がないので 403（appointment.manage.view を持たない）。 */
function serveDietitian(kind: RowKind, rows: readonly Row[], questionnaires: Partial<Record<EncounterKey, Json | null>>): Server {
  const server = serve(questionnaires)
  const encounter = (e: EncounterKey | null) => ({ encounter: e === null ? null : { encounterId: e, status: 'in_examination' } })
  const requests = kind === '依頼の行' ? rows.map(([p, e]) => req(`r-${p}`, who(p), encounter(e))) : []
  const appointments = kind === '予約の行' ? rows.map(([p, e], i) => appointment(`a-${p}`, who(p), `1${i}:30`, encounter(e))) : []
  server.first = (c) => {
    if (c.path === '/api/nutrition-worklist') return reply(listBody({ requests, appointments }, { date: '2026-12-17', serverNow: jst('10:25') }))
    const detail = requests.find((r) => c.path === `/api/nutrition-requests/${r.id}`)
    if (detail !== undefined) return reply(detailBody(detail))
    if (c.path === '/api/patients/search') return reply({ results: (Object.keys(people) as PersonId[]).map(who), truncated: false })
    if (/^\/api\/encounters(\/[^/]+)?$/.test(c.path)) return problem(403, 'forbidden')
    return undefined
  }
  return server
}

/** 一覧に行き、行を選んで［患者を開いて依頼を見る］か［患者を開く］を押す。 */
async function pressRow(id: PersonId): Promise<void> {
  if (screen.queryByRole('heading', { name: /^栄養指導の一覧/ }) === null) fireEvent.click(nav().getByRole('button', { name: '栄養指導の一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(id)}`) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: /^患者を開(く|いて依頼を見る)$/ }))
}
const opened = async (id: PersonId) => {
  await waitFor(() => expect(banner()).toContain(numberOf(id)))
  await settle()
}
async function openRow(id: PersonId): Promise<void> {
  await pressRow(id)
  await opened(id)
}
/** 患者を探す画面から、一覧の行を通らずに開く。 */
async function openBySearch(id: PersonId): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: /^患者を探す/ }))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(id) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.doubleClick(await screen.findByRole('row', { name: new RegExp(numberOf(id)) }))
  await waitFor(() => expect(screen.queryByRole('heading', { name: '患者を探す' })).toBeNull())
  await opened(id)
}
/** 左の列の「問診」を押し、見出しの行がその患者になるまで待つ。 */
async function openFromNav(id: PersonId): Promise<HTMLElement> {
  // 開く前は状態を付けない（状態を出すために先に読まない）
  fireEvent.click(await nav().findByRole('button', { name: '問診' }))
  return screen.findByRole('heading', { name: new RegExp(`^問診\\s*対象：患者ID ${numberOf(id)}`) })
}
const expectNoEntrance = () => {
  expect(entrance()).toBeNull()
  expect(nav().queryByText('本日の受付')).toBeNull()
}

describe('HZ-006：管理栄養士の「問診」は、栄養指導の一覧で選んだ行の患者を開いた回にだけ結び付く', () => {
  it.each(['依頼の行', '予約の行'] as const)(
    '%s から P1 を開くと P1 の受付の問診を読む。戻って本日の受付のない P2 を開くと「問診」が出ず、P3 を開くと P3 の受付の問診を読む。受付の読み（GET /encounters/{id}）は呼ばない',
    async (kind) => {
      const server = serveDietitian(kind, today, { 'e-1': q1(), 'e-4': q4() })
      show(asDietitian)
      await screen.findByRole('heading', { name: /^栄養指導の一覧/ })
      expectNoEntrance()

      await openRow('p-1')
      expect(nav().getByText('本日の受付')).toBeTruthy()
      // 押すまで問診を読まない（読むだけで閲覧の記録が残る）
      expect(reads(server)).toEqual([])
      const heading = await openFromNav('p-1')
      expect(heading.parentElement!.textContent).toContain('本日の受付')
      await waitFor(() => expect(main().textContent).toContain('ペニシリン（発疹）'))
      await waitFor(() => expect(shownImages()).toEqual(['img-p1']))
      expect(strip().textContent).toContain('0000101')
      expect(nav().getByRole('button', { name: /^問診（未確認）/ })).toBeTruthy()
      const readsOfP1 = reads(server).length

      fireEvent.click(screen.getByRole('button', { name: '栄養指導の一覧に戻る' }))
      await openRow('p-2')
      expectNoEntrance()
      expect(main().textContent).not.toContain('ペニシリン')
      expect(shownImages()).toEqual([])
      expect(reads(server)).toHaveLength(readsOfP1)

      await openRow('p-3')
      await openFromNav('p-3')
      await waitFor(() => expect(main().textContent).toContain('架空軟膏Z（かぶれ）'))
      await waitFor(() => expect(shownImages()).toEqual(['img-p3']))
      expect(strip().textContent).toContain('0000215')
      expect(main().textContent).not.toContain('ペニシリン')
      expect(main().textContent).not.toContain('春子')

      // 読みは、どれも選んだ行の患者と受付の組。P1 の分と P3 の分のほかはない
      const pairs = reads(server).map((c) => [c.query.get('patientId'), /^\/api\/encounters\/([^/]+)\//.exec(c.path)?.[1] ?? c.query.get('encounterId')])
      expect(pairs.slice(0, readsOfP1).every(([p, e]) => p === 'p-1' && e === 'e-1'), JSON.stringify(pairs)).toBe(true)
      expect(pairs.slice(readsOfP1).every(([p, e]) => p === 'p-3' && e === 'e-4'), JSON.stringify(pairs)).toBe(true)
      expect(pairs.length).toBeGreaterThan(readsOfP1)
      expect(callsTo(server, 'GET', /^\/api\/encounters(\/[^/]+)?$/)).toEqual([])
    },
  )

  it.each([['同じ患者（P1）を開き直す', 'p-1'], ['別の患者（P3）を開く', 'p-3']] as const)('一覧の P1 の行から開いた後に、患者を探して%sと、前に選んだ行の受付を引き継がず「問診」が出ない。一覧の行から開くとまた出る', async (_, target) => {
    const server = serveDietitian('依頼の行', today, { 'e-1': q1(), 'e-4': q4() })
    show(asDietitian)
    await openRow('p-1')
    await openFromNav('p-1')
    await waitFor(() => expect(main().textContent).toContain('ペニシリン（発疹）'))
    const before = reads(server).length

    await openBySearch(target)
    expectNoEntrance()
    expect(reads(server)).toHaveLength(before)

    await openRow(target)
    await openFromNav(target)
    const last = callsTo(server, 'GET', /\/questionnaire$/).at(-1)!
    expect([last.path, last.query.get('patientId')]).toEqual([`/api/encounters/${target === 'p-1' ? 'e-1' : 'e-4'}/questionnaire`, target])
  })

  it.each([['本日の受付のある P3', 'p-3'], ['本日の受付のない P2', 'p-2']] as const)('P1 の行を開く応答を待つ間に %s の行を開くと、後から P1 の応答が届いても、P1 の受付は結び付かない', async (_, target) => {
    const server = serveDietitian('依頼の行', today, { 'e-1': q1(), 'e-4': q4() })
    const held = holder()
    const usual = server.first
    server.first = (c) => (c.path === '/api/patients/p-1' ? held.hold(c) : usual(c))
    show(asDietitian)
    await pressRow('p-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openRow(target)
    await held.deliver(0, () => reply(patientBody(who('p-1'))))
    await settle()
    expect(banner()).toContain(numberOf(target))
    if (target === 'p-2') {
      expectNoEntrance()
      await openRow('p-3') // 空振りでないこと：本日の受付のある行から開けば出る
    }
    await openFromNav('p-3')
    await waitFor(() => expect(main().textContent).toContain('架空軟膏Z（かぶれ）'))
    expect(reads(server).filter((c) => c.path.includes('e-1') || c.query.get('patientId') === 'p-1')).toEqual([])
  })
})

describe('HZ-006：P1 の行を開けなかったときの受付を、次に開いた患者に結び付けない', () => {
  it('P1 の行から開くのに失敗した（500）後に、患者を探して P3 を開いても「問診」が出ず、問診を読まない', async () => {
    const server = serveDietitian('依頼の行', today, { 'e-1': q1(), 'e-4': q4() })
    const usual = server.first
    server.first = (c) => (c.path === '/api/patients/p-1' ? problem(500, 'internal-error') : usual(c))
    show(asDietitian)
    await pressRow('p-1')
    expect(await screen.findByText(/患者の基本情報を読み込めませんでした。/)).toBeTruthy()
    expectNoEntrance()
    await openBySearch('p-3')
    expectNoEntrance()
    expect(reads(server)).toEqual([])
    // 空振りでないこと：一覧の P3 の行から開けば出て、P3 の受付で読む
    await openRow('p-3')
    await openFromNav('p-3')
    expect(callsTo(server, 'GET', /\/questionnaire$/).map((c) => [c.path, c.query.get('patientId')])).toEqual([['/api/encounters/e-4/questionnaire', 'p-3']])
  })
})

describe('管理栄養士の画面Q は、選んだ受付の申告を読むだけ（17.11・コメント 5）', () => {
  it('権限がない：申告を「記録とは別」と書いて文字で出し、未入力は「未入力」と書く（HZ-610・HZ-614）。書き込む操作・入力欄・画像の種類の選びを1つも出さない。受付の時刻・診療科は出さない', async () => {
    const server = serveDietitian('依頼の行', today, { 'e-1': q1() })
    show(asDietitian)
    await openRow('p-1')
    const heading = await openFromNav('p-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-p1']))
    const text = () => main().textContent!
    expect(text()).toContain('患者の申告です。アレルギー・服薬の記録とは別のものです。')
    for (const value of ['ペニシリン（発疹）', 'のどが渇く']) expect(text()).toContain(value)
    const medication = text().slice(text().indexOf('服用中の薬')).slice(0, 40)
    expect(medication).toContain('未入力（まだ書き写していません）')
    expect(medication).not.toMatch(/なし/)
    expect(state().textContent).toContain('未確認')
    for (const detail of [visits['e-1'].time, '糖尿病内科']) expect(heading.parentElement!.textContent).not.toContain(detail)

    for (const name of ['書き写しを保存する', '確認済みにする', '画像を添付する', '問診票の画像を添付する', '持参の書類の画像を添付する', 'この画像を取り除く', '結び付けを取り消す', '結び付けを待つ問診から選ぶ', '取り除いた画像から移す', '未入力に戻す'])
      expect(screen.queryByRole('button', { name }), name).toBeNull()
    expect(within(main()).queryAllByRole('textbox')).toEqual([])
    for (const name of ['あり', 'なし', '分からない', '問診票', '持参の書類']) expect(within(main()).queryAllByRole('radio', { name }), name).toEqual([])
    expect(document.querySelector('input[type="file"]')).toBeNull()
    for (const name of ['読み直す', '問診の履歴を開く', '栄養指導の一覧に戻る']) expect(within(main()).getAllByRole('button', { name }).length, name).toBeGreaterThan(0)
    expect(server.calls.filter((c) => c.method === 'POST' && c.path.includes('questionnaire'))).toEqual([])
  })

  it('HZ-113：選んだ行の受付（09:55）に問診がなければ、同じ患者の同じ日の別の受付（14:00）の問診を出さず、「別の受付の問診は、ここには出ません」と書く。始める操作は出さない', async () => {
    const server = serveDietitian('依頼の行', today, { 'e-1': null, 'e-3': questionnaire('q-3', penicillin, { images: [image('img-e3')] }) })
    show(asDietitian)
    await openRow('p-1')
    await openFromNav('p-1')
    expect(await screen.findByText(/この受付に問診はありません。同じ日の別の受付の問診は、ここには出ません。/)).toBeTruthy()
    expect(main().textContent).not.toContain('ペニシリン')
    expect(shownImages()).toEqual([])
    for (const name of ['問診票の画像を添付する', '書き写しだけで始める', '結び付けを待つ問診から選ぶ', '取り除いた画像から移す']) expect(screen.queryByRole('button', { name }), name).toBeNull()
    expect(server.calls.filter((c) => c.path.includes('e-3') || c.path.includes('q-3'))).toEqual([])
  })
})
