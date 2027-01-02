// #546（問診の画面。リスクA）の実装前の受入テスト：保存していない書き写しがロックで消えたことを、ロックを解いた後に知らせる
// （#546 の【画面の設計】（2026-12-26）の 4-c。questionnaire-intake.md 17.16 の Q3）。qa が書いた。
//   - 同じ医療機関の同じ利用者が解いたときだけ出す。別の人・別の医療機関には、前の人の作業のことを何も持ち込まない
//   - 覚えるのは「あったか」だけ。患者の情報と入力の中身は、ロック画面にも知らせにも出さない
// 保存済みの「なし」を「あり」に直した途中でロックされると、「なし」が残ったまま直したつもりになる。架空の患者だけを使う。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { AppWithReload } from '../auth/userSwitchKit.test'
import { sentEntries, settle, squeeze } from './itemsKit.test'
import { asClerk, asNurse, footButton, jst, nav, openFromReception, openQuestionnaire, problem, questionnaire, reply, save, serve, type Server } from './testkit.test'

const lostText = '問診の画面に、保存していない入力がありました。画面のロックで消えています。問診を開き直して、直した内容が入っているか確かめてください。'
const idleSeconds = 300
const clerkHere = { ...asClerk, tenantCode: 'kakuu-01', idleTimeoutSeconds: idleSeconds, environment: null, permissions: [...asClerk.permissions, 'patient.register'] } as Session
const nurseHere = { ...asNurse, tenantCode: 'kakuu-01', idleTimeoutSeconds: idleSeconds, environment: null } as Session
const clerkElsewhere = { ...clerkHere, tenantCode: 'kakuu-02', displayName: '架空 別事務子', staffId: 'c-9' } as Session

const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const type = (value: string) => fireEvent.change(chief(), { target: { value } })
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const lostNotices = () => screen.queryAllByRole('status').filter((n) => squeeze(n.textContent).includes(squeeze(lostText)))
const lockDialog = () => screen.findByRole('dialog', { name: '画面ロック' })

type Auth = { session: Session | null; locked: boolean; /** 次のログイン・再認証で入る利用者。 */ loginAs: Session }
/** セッションの口（ログイン・ロック・ログアウト）を足す。ロック中は、業務の口が 403 を返す（サーバーがロックを強制する）。 */
function withSession(server: Server): Auth {
  const auth: Auth = { session: clerkHere, locked: false, loginAs: clerkHere }
  const other = server.first
  server.first = (c) => {
    const done = () => new Response(null, { status: 204 })
    if (c.path === '/api/auth/session') return auth.session === null ? reply({}, 401) : reply(auth.locked ? { locked: true, userId: auth.session.userId, tenantCode: auth.session.tenantCode } : auth.session)
    if (c.path === '/api/auth/lock') {
      auth.locked = true
      return done()
    }
    if (c.path === '/api/auth/logout') {
      auth.session = null
      auth.locked = false
      return done()
    }
    if (c.path === '/api/auth/login') {
      auth.session = auth.loginAs
      auth.locked = false
      return reply(auth.session)
    }
    if (c.path === '/api/auth/activity') return done()
    if (auth.session === null) return problem(401, 'unauthorized')
    return auth.locked ? problem(403, 'session-locked') : other(c)
  }
  return auth
}

/** 医事職員が P1 の問診を開いたところ。 */
async function open() {
  const server = serve({ 'e-1': questionnaire('q-1') })
  const auth = withSession(server)
  const reloadPage = vi.fn()
  const { unmount } = render(<AppWithReload reloadPage={reloadPage} />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await openQuestionnaire('e-1')
  await waitFor(() => expect(chief().value).toBe('のどが渇く'))
  return { server, auth, reloadPage, unmount }
}
const idle = async () => {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(idleSeconds * 1000 + 1000)
  })
}
const lockByButton = () => press('ロック')
const reauthenticate = async () => {
  const dialog = await lockDialog()
  await settle()
  fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: '架空の値' } })
  fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '再認証' }))
}
const unlock = async () => {
  await reauthenticate()
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:05')) })
})

describe('REQ-102：保存していない書き写しがロックで消えたら、同じ利用者が解いた後に知らせる', () => {
  it.each([
    ['自動のロック', async () => idle()],
    ['［ロック］', async () => lockByButton()],
    ['書き写しの保存の 403 で分かったロック（別のタブでロックした）', async (auth: Auth) => {
      auth.locked = true
      save()
    }],
    ['［読み直す］の 403 で分かったロック（別のタブでロックした）', async (auth: Auth) => {
      auth.locked = true
      press('読み直す')
    }],
  ] as const)('%s：ロック画面には患者の情報も入力も出さず、解いた後に注意を1つだけ出す。フォーカスは移さず、時間では消えない。直しはサーバーに届いていない', async (_, lock) => {
    const { server, auth } = await open()
    type('だるい')
    await lock(auth)
    await lockDialog()
    for (const text of ['春子', 'ハルコ', '101', '1958', 'だるい', 'のどが渇く', '問診', '保存していない入力']) expect(document.body.textContent).not.toContain(text)
    expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toMatch(/春子|p-1|だるい|のどが渇く/)
    await unlock()
    await waitFor(() => expect(lostNotices()).toHaveLength(1))
    const notice = lostNotices()[0]!
    expect(screen.getByRole('main').contains(notice)).toBe(true)
    expect(squeeze(notice.textContent)).toMatch(/^注意/)
    expect(squeeze(notice.textContent)).not.toMatch(/春子|101|だるい/)
    expect(notice.contains(document.activeElement) || (document.activeElement !== document.body && document.activeElement!.contains(notice))).toBe(false)
    expect(JSON.stringify(server.at['e-1'].questionnaire)).not.toContain('だるい')
    await act(async () => {
      await vi.advanceTimersByTimeAsync(130_000)
    })
    expect(lostNotices()).toHaveLength(1)
  })

  it.each([
    ['書きかけがない', async () => undefined],
    ['直したが、元の値に戻した', async () => {
      type('だるい')
      type('のどが渇く')
    }],
    ['保存してからロックした', async (server: Server) => {
      type('だるい')
      save()
      await screen.findByText(/書き写しを保存しました/)
      expect(sentEntries(server)).toHaveLength(1)
    }],
    ['入力を捨てて、受付一覧へ移ってからロックした', async () => {
      type('だるい')
      fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
      press('入力を捨てて移る')
      await waitFor(() => expect(screen.queryByRole('textbox', { name: '主訴' })).toBeNull())
    }],
  ] as const)('保存していない入力がなければ出さない：%s', async (_, before) => {
    const { server } = await open()
    await before(server)
    lockByButton()
    await unlock()
    expect(lostNotices()).toHaveLength(0)
  })
})

// 別の利用者が入ったときは、同じページのまま業務画面に進まず、ページを読み込み直す（session-user-match.md 4.3・8.3。#1287 で期待値が変わった）。
// ① 読み込み直しを1回頼み、その間、業務画面も知らせも前の患者も出ない。
// ② 読み込み直しの代わりに、画面を外し、ページと利用者の結び付きを消して、後の利用者のセッションで描き直す。知らせも前の患者も出ない。
describe('REQ-204：前の人の書きかけのことを、別の利用者・別の医療機関に知らせない', () => {
  const openedPatient = () => screen.queryByRole('heading', { name: /開いている患者/ })
  const reloadedAs = async ({ reloadPage, unmount }: { reloadPage: () => void; unmount: () => void }, who: Session) => {
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    await settle()
    expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull()
    expect(lostNotices()).toHaveLength(0)
    expect(document.body.textContent).not.toMatch(/春子|だるい|保存していない入力/)
    unmount()
    resetBoundUser()
    render(<AppWithReload reloadPage={reloadPage} />)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await settle()
    expect(screen.getByRole('banner').textContent).toContain(who.displayName)
    expect(lostNotices()).toHaveLength(0)
    expect(openedPatient()).toBeNull() // 前の患者も引き継いでいない
    expect(reloadPage).toHaveBeenCalledTimes(1)
  }

  it.each([
    ['再認証で、別の利用者が入った', nurseHere],
    ['再認証で、別の医療機関の同じ利用者ID が入った', clerkElsewhere],
  ] as const)('%s：業務画面を描かずに読み込み直し、出さない。その人がもう一度ロックして解いても出さない', async (_, who) => {
    const opened = await open()
    const { auth } = opened
    type('だるい')
    auth.loginAs = who
    lockByButton()
    await reauthenticate()
    await reloadedAs(opened, who)
    lockByButton()
    await unlock()
    expect(lostNotices()).toHaveLength(0)
  })

  it.each([['別の利用者', nurseHere], ['同じ利用者', clerkHere]] as const)('［別の利用者でログインする］でログアウトし、%sがログインし直した：出さない', async (_, who) => {
    const opened = await open()
    const { auth, reloadPage } = opened
    type('だるい')
    auth.loginAs = who
    lockByButton()
    const dialog = await lockDialog()
    await settle()
    fireEvent.click(within(dialog).getByRole('button', { name: '別の利用者でログインする' }))
    const user = await screen.findByLabelText('利用者ID')
    fireEvent.change(screen.getByLabelText('医療機関コード'), { target: { value: who.tenantCode } })
    fireEvent.change(user, { target: { value: who.userId } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: '架空の値' } })
    press('ログイン')
    if (who !== clerkHere) return reloadedAs(opened, who)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await settle()
    expect(reloadPage).not.toHaveBeenCalled()
    expect(lostNotices()).toHaveLength(0)
  })

  it('ロックせずにセッションが失効した後、同じ利用者がログインし直した：出さない', async () => {
    const { auth } = await open()
    type('だるい')
    auth.session = null
    press('読み直す')
    fireEvent.change(await screen.findByLabelText('利用者ID'), { target: { value: clerkHere.userId } })
    fireEvent.change(screen.getByLabelText('医療機関コード'), { target: { value: clerkHere.tenantCode } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: '架空の値' } })
    press('ログイン')
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await settle()
    expect(lostNotices()).toHaveLength(0)
  })
})

describe('REQ-102・HZ-006（ロックの後の知らせだけ）：知らせは、問診を開き直した・別の患者を開いた・患者を閉じた・もう一度ロックしたら消す（前の患者の知らせを、次の患者の画面に残さない）', () => {
  const lost = async () => {
    const opened = await open()
    type('だるい')
    lockByButton()
    await unlock()
    await waitFor(() => expect(lostNotices()).toHaveLength(1))
    return opened
  }

  it('問診を開き直すと消え、保存されている内容が出る。書き写しを保存していなかったことが、欄で分かる', async () => {
    await lost()
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    expect(lostNotices()).toHaveLength(0)
    expect(footButton('書き写しを保存する').disabled).toBe(true)
  })

  it('別の患者を開くと消える', async () => {
    await lost()
    fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
    await openOther()
    expect(lostNotices()).toHaveLength(0)
  })

  it('患者を閉じると消える（新しい患者を登録する）', async () => {
    await lost()
    fireEvent.click(nav().getByRole('button', { name: '新しい患者を登録する' }))
    await waitFor(() => expect(screen.queryByRole('heading', { name: /開いている患者/ })).toBeNull())
    expect(lostNotices()).toHaveLength(0)
  })

  it('もう一度ロックして解くと、出さない', async () => {
    await lost()
    lockByButton()
    await unlock()
    expect(lostNotices()).toHaveLength(0)
  })

  const openOther = async () => {
    await openFromReception('e-2', '患者を開く')
    await screen.findByRole('heading', { name: /開いている患者.*架空　栄子/ })
    await settle()
  }
})
