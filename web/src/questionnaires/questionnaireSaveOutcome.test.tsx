// 書き写しの保存の結果が分からないときの扱い・直す理由のボタン・取り消された後の知らせ・ロックの後の知らせ（#546。questionnaire-intake.md 17.5・17.11・17.16・17.17）のうち、
// 実装前の受入テスト（questionnaireSaveOutcome.acceptance・questionnaireLockNotice.acceptance）にない場面。架空の患者だけを使う。
import { createEvent, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { AppWithReload, expectChangedNotice } from '../auth/userSwitchKit.test'
import { mainText, otherSaves, sentEntries, settle, squeeze } from './itemsKit.test'
import {
  answer, asClerk, asNurse, confirmation, group, jst, nurse, once, openQuestionnaire, passMinute, penicillin, problem, questionnaire, reply, save, serve, show, type Call, type Json, type Server,
} from './testkit.test'

const entries = /^\/api\/questionnaires\/[^/]+\/entries$/
const unknownText = '書き写しを保存できたか確かめられませんでした。入力は残っています。'
const askPrevious = '前の保存ができたかは、［読み直す］で確かめてください。'
const sameAsInput = '今の内容は、あなたの入力と同じです。'
const isSaved = '書き写しは保存されています。'
const reasonName = /^直す理由/

const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const type = (value: string) => fireEvent.change(chief(), { target: { value } })
const reread = () => fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
const said = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
const never = (...texts: string[]) => {
  for (const text of texts) expect(mainText()).not.toContain(squeeze(text))
}
/** 保存を1回だけ、届かせない（processed なら、届いてから応答を失わせる）。 */
const lose = (server: Server, processed = false) => once(server, 'POST', entries, async (c: Call) => {
  if (processed) await server.answer(c)
  throw new TypeError('offline')
})
const forbid = (server: Server) => once(server, 'POST', entries, () => problem(403, 'forbidden'))
async function open(q: Json = questionnaire('q-1')) {
  const server = serve({ 'e-1': q })
  show(asClerk)
  await openQuestionnaire('e-1')
  await waitFor(() => expect(chief().value).toBe('のどが渇く'))
  return server
}
const fakeTime = (time: string) => vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst(time)) })

describe('REQ-102：保存の結果が分からないとき（主訴のほかの項目・60秒の読み直し・元の値に戻した後）', () => {
  it('主訴とアレルギーを直した保存が届かず、別の職員が主訴だけ同じ内容で保存した：「同じです」「保存されています」と書かず、アレルギーの入力が残る', async () => {
    const server = await open(questionnaire('q-1', [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]))
    type('だるい')
    fireEvent.click(group('アレルギー').getByRole('radio', { name: 'あり' }))
    lose(server)
    save()
    await said(unknownText)
    otherSaves(server, [answer('allergies', 'no'), answer('chief_complaint', null, 'だるい')])
    save()
    await said('別の職員（架空 看子）が先に変更しました')
    never(sameAsInput, isSaved, '書き写しを保存しました')
    expect((group('アレルギー').getByRole('radio', { name: 'あり' }) as HTMLInputElement).checked).toBe(true)
    expect(mainText()).toContain('保存していない入力があります。')
    // ［読み直す］でも同じ：「なし」が残っているのに、保存されていると読ませない
    reread()
    await settle()
    never(sameAsInput, isSaved)
    expect((group('アレルギー').getByRole('radio', { name: 'あり' }) as HTMLInputElement).checked).toBe(true)
  })

  it('分からない間に60秒の読み直しが届いても忘れない：403 に「前の保存ができたかは…」が付き、送り直しの requestId も同じ', async () => {
    fakeTime('10:05')
    const server = await open()
    type('だるい')
    lose(server, true)
    save()
    await said(unknownText)
    await passMinute()
    expect(server.calls.some((c) => c.path.endsWith('/refresh') && c.path.includes('questionnaire'))).toBe(true)
    forbid(server)
    save()
    await said(askPrevious)
    server.first = () => undefined
    save()
    await waitFor(() => expect(sentEntries(server)).toHaveLength(3))
    const [first, second, third] = sentEntries(server).map((b) => b.requestId)
    expect([second, third]).toEqual([first, first])
  })

  it('分からない保存の後に元の値へ戻してから［読み直す］：届いていた内容に黙って替えず、変わったことを知らせる', async () => {
    const server = await open()
    type('だるい')
    lose(server, true)
    save()
    await said(unknownText)
    type('のどが渇く')
    reread()
    await waitFor(() => expect(chief().value).toBe('だるい'))
    await said('問診が変わりました（')
    await said('最新の内容を表示しています。')
    never(isSaved, unknownText)
  })

  it('分からない間に、60秒の読み直しで取り消しが分かった：知らせは取り消しの1つだけ。［読み直す］を押しても「保存されています」と書かない', async () => {
    fakeTime('10:13')
    const server = await open()
    type('だるい')
    lose(server, true)
    save()
    await said(unknownText)
    server.at['e-1'] = { questionnaire: null, unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え' }] }
    await passMinute()
    await said('この問診は、この受付から取り消されました（架空 看子、10:12）。')
    never(unknownText)
    reread()
    await waitFor(() => expect(screen.queryByRole('textbox', { name: '主訴' })).toBeNull())
    await settle()
    never(isSaved, unknownText)
  })
})

describe('REQ-102：確認済みの問診を直すとき、［直す理由を入れる］から理由を入れて保存できる', () => {
  const confirmed = () => questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin) })
  const reason = () => screen.getByRole('textbox', { name: reasonName }) as HTMLInputElement

  it('ボタンを押すと「直す理由」にフォーカスが移り、Enter で保存する。日本語の変換を決める Enter では保存しない', async () => {
    const server = await open(confirmed())
    expect(screen.queryByRole('button', { name: '直す理由を入れる' })).toBeNull()
    type('だるい')
    fireEvent.click(screen.getByRole('button', { name: '直す理由を入れる' }))
    expect(document.activeElement).toBe(reason())
    // 理由がないまま Enter を押しても、送らない
    fireEvent.keyDown(reason(), { key: 'Enter' })
    fireEvent.change(reason(), { target: { value: '聞き直した' } })
    expect(screen.queryByRole('button', { name: '直す理由を入れる' })).toBeNull()
    const composing = createEvent.keyDown(reason(), { key: 'Enter' })
    Object.defineProperty(composing, 'isComposing', { value: true })
    fireEvent(reason(), composing)
    fireEvent.keyDown(reason(), { key: 'Enter', keyCode: 229 })
    await settle()
    expect(sentEntries(server)).toHaveLength(0)
    fireEvent.keyDown(reason(), { key: 'Enter' })
    await said('書き写しを保存しました（')
    expect(sentEntries(server)).toHaveLength(1)
    expect(sentEntries(server)[0]).toMatchObject({ correctionReason: '聞き直した' })
  })

  it('理由が200字を超えているときは、ボタンでなく、字数の文を出す', async () => {
    await open(confirmed())
    type('だるい')
    fireEvent.change(reason(), { target: { value: 'あ'.repeat(201) } })
    expect(screen.queryByRole('button', { name: '直す理由を入れる' })).toBeNull()
    expect(mainText()).toContain('200文字までにしてください（今201文字）。')
  })
})

// サーバーが利用者を照らすようになり、前の利用者の画面はロック画面にならず、ログイン画面で終わる（session-user-match.md 4.2・8.3。#1287 で期待値が変わった）。
describe('REQ-204：ロックで書きかけが消えたことを、別の利用者に知らせない（受入テストにない道）', () => {
  it('別のタブで別の利用者がログインしてロックした：ログイン画面と「利用者が替わった」の知らせになり、書きかけのことは出さない。その人がここでログインしても出さない', async () => {
    const mine = { ...asClerk, tenantCode: 'kakuu-01' } as Session
    const theirs = { ...asNurse, tenantCode: 'kakuu-01' } as Session
    const server = serve({ 'e-1': questionnaire('q-1') })
    let [current, locked] = [mine, false]
    server.first = (c) => {
      if (c.path === '/api/auth/session') return reply(locked ? { locked: true, userId: current.userId, tenantCode: current.tenantCode } : current)
      if (c.path === '/api/auth/login') {
        locked = false
        return reply(current)
      }
      if (c.path !== '/api/system/status' && c.headers.get('X-Zero-Screen-User') !== `kakuu-01/${current.userId}`) return problem(401, 'session-user-mismatch')
      if (c.path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
      return locked ? problem(403, 'session-locked') : undefined
    }
    const reloadPage = vi.fn()
    const { unmount } = render(<AppWithReload reloadPage={reloadPage} />)
    const navigation = () => screen.findByRole('navigation', { name: '業務の行き先' })
    const nothingSaid = () => expect(document.body.textContent).not.toMatch(/画面のロックで消えています|だるい|春子/)
    await navigation()
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type('だるい')
    ;[current, locked] = [theirs, true]
    save()
    await expectChangedNotice()
    nothingSaid()
    // ① その人がここでログインしたら、業務画面を描かずに読み込み直す
    const form = screen.getByRole('form', { name: 'ログイン' })
    for (const [label, value] of [['医療機関コード', 'kakuu-01'], ['利用者ID', theirs.userId], ['パスワード', '架空の値'], ['ワンタイムコード', '000000']] as const) fireEvent.change(within(form).getByLabelText(label), { target: { value } })
    fireEvent.click(within(form).getByRole('button', { name: 'ログイン' }))
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    await settle()
    expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull()
    nothingSaid()
    // ② 読み込み直しの代わりに、画面を外し、ページと利用者の結び付きを消して描き直す
    unmount()
    resetBoundUser()
    render(<AppWithReload reloadPage={reloadPage} />)
    await navigation()
    await settle()
    expect(screen.getByRole('banner').textContent).toContain(theirs.displayName)
    expect(document.body.textContent).not.toMatch(/画面のロックで消えています|だるい/) // 受付一覧には、本日の受付の患者が出てよい
    expect(screen.queryByRole('heading', { name: /開いている患者/ })).toBeNull()
    expect(reloadPage).toHaveBeenCalledTimes(1)
  })
})
