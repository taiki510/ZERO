// #1402（リスクA）の実装前の受入テスト（画面）：ブラウザの記憶から画面が復元されたとき（pageshow の persisted。「戻る」の後の「進む」など）、
// セッションを確かめ終わるまで患者と入力を出さず、別の利用者か未ログインなら残さない。NFR-012・HZ-112。実装より先に、実装者とは別に qa が書いた。
// 照らしたもの：#1402 の受入条件1〜3と「画面の設計」（読み込み中の表示の使い回し）、docs/specs/web-shell.md 2節・2.2。
//
// 作り方は決めない。次のどちらでも通る。
//   - 画面の中で隠し、セッションを尋ね直してから戻す（同じ利用者なら残す）か、捨てる
//   - ページを読み込み直す（App の reloadPage。jsdom では読み込み直せないので、頼んだ後も患者が見えないことまでを見る）
// 「出ない」は、見えている文字と欄の値で見る。CSS のファイルは jsdom に効かないので、隠すなら hidden 属性か、描かないことで隠す。
// ここの復元は、出来事を起こして真似たもの。本物のブラウザの復元の後の、ページの文字と欄の値は web/e2e/restored-page.e2e.ts で確かめる。
// 復元の瞬間に描かれる絵はどちらも見ておらず、web/e2e/leave-cover.e2e.ts が、離れる前に描くコマが覆われていることで守る。
// 架空の利用者・医療機関・患者だけを使う。
import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import {
  elsewhere, expectNothingLeft, expectStillTyping, expired, hanako, hanakoTyping, held, holdOnce, jiro, lockDialogOf, logInAs, loginForm, openAndType, passwordForm, press, settle, stateReply, typed, workspace, workspaceOf,
  type Auth, type Held, type Kind,
} from '../auth/userSwitchKit.test'
import { mulberry32 } from '../questionnaires/itemsKit.test'
import { reply } from '../questionnaires/testkit.test'

type Reload = Awaited<ReturnType<typeof hanakoTyping>>['reloadPage']

// ---- 離れる・復元される ----

let visibility: DocumentVisibilityState = 'visible'
beforeEach(() => {
  visibility = 'visible'
  vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility)
})
afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

const transition = (type: 'pagehide' | 'pageshow', persisted: boolean) => Object.defineProperty(new Event(type), 'persisted', { value: persisted })
const turn = (to: DocumentVisibilityState) => {
  visibility = to
  document.dispatchEvent(new Event('visibilitychange'))
}
/** ブラウザが画面を記憶に入れて離れる。 */
const leave = () =>
  act(() => {
    window.dispatchEvent(transition('pagehide', true))
    turn('hidden')
  })
/** ブラウザの記憶から復元される。直後（応答が1つも届いていない時点）で戻る。 */
const restore = () =>
  act(() => {
    turn('visible')
    window.dispatchEvent(transition('pageshow', true))
  })
const comeBack = () => {
  leave()
  restore()
}

// ---- セッションの問い合わせを、届ける順を選べるように止める ----

type Ask = { /** 送った時点の Cookie の持ち主。サーバーはこれを答える。 */ readonly at: Held; readonly deliver: (response?: Response) => Promise<void>; readonly fail: () => Promise<void> }
function holdSessions(auth: Auth): { asks: Ask[]; stop: () => void } {
  const before = auth.before
  const asks: Ask[] = []
  auth.before = (c) => {
    if (c.path !== '/api/auth/session') return before(c)
    const at = auth.held
    return new Promise<Response>((resolve, reject) => {
      const after = async (end: () => void) => {
        await act(async () => {
          end()
          await new Promise((r) => setTimeout(r, 0))
        })
        await settle()
      }
      asks.push({ at, deliver: (response = stateReply(at)) => after(() => resolve(response)), fail: () => after(() => reject(new TypeError('通信の失敗'))) })
    })
  }
  return { asks, stop: () => void (auth.before = before) }
}

// ---- 見えているもの ----

const isShown = (element: Element): boolean => {
  for (let e: Element | null = element; e !== null; e = e.parentElement) if (e.hasAttribute('hidden') || getComputedStyle(e).display === 'none') return false
  return getComputedStyle(element).visibility !== 'hidden'
}
/** 画面に見えている文字と、欄の値（窓・印刷用の写しなど、画面のどこにあっても数える）。 */
function shown(): string {
  const found: string[] = [document.title]
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT)
  for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) if (isShown(n.parentElement!)) found.push(n.textContent ?? '')
  for (const box of document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')) if (isShown(box)) found.push(box.value)
  return found.join('\n')
}
const patientTexts = ['春子', 'ハルコ', '0000101', '1958', typed, 'のどが渇く']
const leaked = () => patientTexts.filter((text) => shown().includes(text))
const expectHidden = (when: string) => expect(leaked(), `${when}：患者の情報か入力が見えている`).toEqual([])
const reloaded = (reloadPage: Reload) => reloadPage.mock.calls.length > 0
const checkingText = 'ログインの状態を確かめています…'

/** 花子が P1 の問診を書きかけている（比べる相手：患者も入力も見えている）。 */
async function typing() {
  const kit = await hanakoTyping()
  expect(leaked()).toEqual(expect.arrayContaining(['春子', '0000101', typed]))
  return kit
}

const save = () => press('書き写しを保存する')
const others: readonly (readonly [string, Session])[] = [['別の利用者', jiro], ['別の医療機関の同じ利用者ID の人', elsewhere]]
const kinds: readonly (readonly [string, Kind])[] = [['業務画面に進める', 'active'], ['ロック中', 'locked'], ['新しいパスワードが要る', 'passwordChange']]

describe('#1402 受入条件1（NFR-012・HZ-112）：復元されたら、セッションを確かめ終わるまで、患者の情報と入力が画面に出ない', () => {
  it('復元された直後から、応答が届くまでの間：見えるのは「ログインの状態を確かめています…」だけ。セッションを尋ね直すか、ページを読み込み直す', async () => {
    const { auth, reloadPage } = await typing()
    const { asks } = holdSessions(auth)
    comeBack()
    expectHidden('復元された直後')
    await settle()
    expectHidden('応答を待つ間')
    expect(shown()).toContain(checkingText)
    expect(reloaded(reloadPage) || asks.length > 0, '復元の後に、セッションを尋ね直していない').toBe(true)
    await act(async () => new Promise((r) => setTimeout(r, 50)))
    expectHidden('応答を待ち続けている間')
  })

  it('窓を開いたまま離れた場合：復元された直後から、窓も見えない', async () => {
    const { auth } = await typing()
    press('ログアウト')
    const title = screen.getByRole('dialog').textContent!
    holdSessions(auth)
    comeBack()
    expectHidden('復元された直後')
    expect(shown()).not.toContain(title)
    expect([...document.querySelectorAll('[role="dialog"], dialog')].filter(isShown), '確かめ終わる前に、前の窓が見えている').toEqual([])
  })

  it.each<[string, (ask: Ask) => Promise<void>]>([
    ['サーバーに届かない', (ask) => ask.fail()],
    ['サーバーの障害（500）', (ask) => ask.deliver(new Response('', { status: 500 }))],
    ['応答の形が違う', (ask) => ask.deliver(reply({ unexpected: true }))],
  ])('確かめられなかった（%s）：出さないまま。何も出ない画面にもしない', async (_, end) => {
    const { auth, reloadPage } = await typing()
    const { asks } = holdSessions(auth)
    comeBack()
    await settle()
    for (let i = 0; i < asks.length && i < 10; i++) {
      await end(asks[i]!)
      expectHidden(`${i + 1}回目の問い合わせに失敗した後`)
    }
    expect(reloaded(reloadPage) || asks.length > 0).toBe(true)
    expect(shown().trim(), '何も出ない画面になった').not.toBe('')
  })

  it('離れる前に送った問い合わせに「花子」と答えが届いても、出さない（離れている間に替わりうる）。復元の後に尋ね直した答えで決める', async () => {
    const { auth, reloadPage } = await typing()
    const { asks } = holdSessions(auth)
    act(() => void window.dispatchEvent(new Event('focus')))
    await settle()
    expect(asks, '準備：離れる前の問い合わせ').toHaveLength(1)
    leave()
    auth.held = held(jiro) // 離れている間に、別のタブで次郎がログインした
    restore()
    await settle()
    await asks[0]!.deliver()
    expectHidden('離れる前の問い合わせの答えが届いた後')
    if (reloaded(reloadPage)) return
    expect(asks.length, '復元の後に、尋ね直していない').toBeGreaterThan(1)
    for (const ask of asks.slice(1)) await ask.deliver()
    expectNothingLeft()
    await loginForm()
  })

  it('確かめている間にもう一度離れて復元された：1回目の答え「花子」が後から届いても、出さない', async () => {
    const { auth, reloadPage } = await typing()
    const { asks } = holdSessions(auth)
    comeBack()
    await settle()
    const first = asks.length
    leave()
    auth.held = held(jiro)
    restore()
    await settle()
    for (const ask of asks.slice(0, first)) await ask.deliver()
    expectHidden('1回目の復元の答えが届いた後')
    if (reloaded(reloadPage)) return
    expect(asks.length, '2回目の復元の後に、尋ね直していない').toBeGreaterThan(first)
    for (const ask of asks.slice(first)) await ask.deliver()
    expectNothingLeft()
    await loginForm()
  })

  it('離れる前に送った業務の読みの応答が、確かめている間に届いても、出さない', async () => {
    const { auth } = await typing()
    const late = holdOnce(auth, 'GET', /^\/api\/encounters\/e-1\/questionnaire$/)
    press('読み直す')
    await late.held()
    holdSessions(auth)
    comeBack()
    await late.deliver(reply({ questionnaire: auth.server.at['e-1'].questionnaire, unlinked: [] }))
    expectHidden('遅れて届いた読みの後')
  })
})

describe('#1402 受入条件2（NFR-012・HZ-112）：確かめた結果が別の利用者か未ログインなら、前の利用者の患者と入力は残らない', () => {
  const states = [
    ...others.flatMap(([name, who]) => kinds.map(([state, kind]) => [`${name}（${state}）`, held(who, kind)] as [string, Held])),
    ['ログアウト済み・失効', null] as [string, Held],
  ]
  it.each(states)('%s：ログイン画面になり（読み込み直す作りなら、頼んだまま）、画面のどこにも残らない', async (_, now) => {
    const { auth, reloadPage } = await typing()
    leave()
    auth.held = now
    restore()
    expectHidden('復元された直後')
    await settle()
    expectHidden('答えが届いた後')
    if (!reloaded(reloadPage)) {
      await loginForm()
      expect(workspace()).toBeNull()
      expect(document.querySelectorAll('[role="dialog"], dialog')).toHaveLength(0)
    }
    expectNothingLeft()
    // 後の利用者のセッションに触らず、前の利用者の入力も書かれない
    expect(auth.held).toEqual(now)
    expect(JSON.stringify(auth.server.at['e-1'].questionnaire)).not.toContain('だるい')
  })

  it.each<[string, Kind]>([['ロック中', 'locked'], ['新しいパスワードが要る', 'passwordChange']])('同じ利用者だが%s：業務画面に戻らず、患者も入力も残らない', async (_, kind) => {
    const { auth, reloadPage } = await typing()
    leave()
    auth.held = held(hanako, kind)
    restore()
    expectHidden('復元された直後')
    await settle()
    expectNothingLeft()
    if (reloaded(reloadPage)) return
    if (kind === 'locked') await lockDialogOf(hanako)
    else await waitFor(() => expect(passwordForm()).not.toBeNull())
    expect(workspace()).toBeNull()
  })

  it('別の利用者と分かった後に、花子がこの画面でログインし直しても、前の患者と入力は戻らない', async () => {
    const { auth, reloadPage } = await typing()
    leave()
    auth.held = held(jiro)
    restore()
    await settle()
    expectNothingLeft()
    if (reloaded(reloadPage)) return
    await logInAs(auth, held(hanako))
    await workspaceOf(hanako)
    expect(shown()).not.toContain(typed)
    expect(screen.queryByRole('textbox', { name: '主訴' })).toBeNull()
  })
})

describe('#1402 受入条件3：同じ利用者のまま復元されたとき（残すか読み直すかは web-shell.md に書く。ここでは決めない）', () => {
  it('確かめ終わったら、確かめている表示のままにならない。患者と入力は、両方ともそのまま残るか、両方とも残らないかのどちらか', async () => {
    const { auth, reloadPage } = await typing()
    const { asks } = holdSessions(auth)
    comeBack()
    await settle()
    expectHidden('確かめている間')
    if (reloaded(reloadPage)) return expectNothingLeft()
    for (let i = 0; i < asks.length && i < 10; i++) await asks[i]!.deliver()
    await waitFor(() => expect(shown()).not.toContain(checkingText))
    expect(isShown(workspace()!), '業務画面が見えない').toBe(true)
    expect(shown()).toContain(hanako.displayName)
    if (leaked().length === 0) return expectNothingLeft()
    expectStillTyping()
    // 残すなら、続きを保存できる（開いていた患者の受付に、1回だけ）
    save()
    await waitFor(() => expect(JSON.stringify(auth.server.at['e-1'].questionnaire)).toContain('だるい'))
    expect(auth.server.calls.filter((c) => c.method === 'POST' && c.path.endsWith('/entries'))).toHaveLength(1)
  })

  it('比べる相手：記憶からの復元でない pageshow（persisted が false）では、画面も入力もそのまま', async () => {
    const { reloadPage } = await typing()
    act(() => void window.dispatchEvent(transition('pageshow', false)))
    expectStillTyping()
    expect(leaked()).toContain(typed)
    await settle()
    expectStillTyping()
    expect(reloadPage).not.toHaveBeenCalled()
  })
})

// 主な防御（前の利用者の患者を見せない）を、操作と応答の順番を変えて確かめる（design-and-verification.md 3.5）。
describe('#1402 受入条件1・2・HZ-112（順番を変えても成り立つ）', () => {
  it.each([1402, 14020, 20261229])('種 %i：離れて復元される・利用者が替わる・問い合わせる・答えが前後して届く・失敗するをどの順でしても、最後の復元の後に尋ねた答えが「業務画面に進める花子」と届くまで、患者も入力も見えない', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    const log: string[] = []
    const done = new Map<string, number>()
    const owners: readonly (readonly [string, Held])[] = [['花子', held(hanako)], ['次郎', held(jiro)], ['ロック中の花子', held(hanako, 'locked')], ['なし', null]]

    let kit = await typing()
    let sessions = holdSessions(kit.auth)
    /** 何回目の復元の後か（0 は復元されていない）。問い合わせごとに、送ったときの回を覚える。 */
    let restores = 0
    let sentIn: number[] = []
    let waiting: number[] = []
    let confirmed = true
    const noteAsks = () => {
      while (sentIn.length < sessions.asks.length) {
        waiting.push(sentIn.length)
        sentIn.push(restores)
      }
    }
    const isActiveHanako = (h: Held) => h !== null && h.kind === 'active' && h.who === hanako
    /** 画面が終わった（ログイン・ロック・読み込み直し）。新しいページから始める。 */
    const isOver = () => reloaded(kit.reloadPage) || screen.queryByRole('form', { name: 'ログイン' }) !== null || screen.queryByRole('dialog', { name: '画面ロック' }) !== null
    const startOver = async () => {
      cleanup()
      resetBoundUser()
      kit = await typing()
      sessions = holdSessions(kit.auth)
      ;[restores, sentIn, waiting, confirmed] = [0, [], [], true]
      log.push('新しいページ')
    }
    const ops: Record<string, () => Promise<boolean> | boolean> = {
      離れて復元される: async () => {
        leave()
        restores += 1
        confirmed = false
        restore()
        await settle()
        return true
      },
      持ち主が替わる: () => {
        const [name, next] = pick(owners)
        kit.auth.held = next
        log.push(`（${name}）`)
        return true
      },
      タブに戻った問い合わせ: async () => {
        act(() => void window.dispatchEvent(new Event('focus')))
        await settle()
        return true
      },
      答えが届く: async () => {
        if (waiting.length === 0) return false
        const [i] = waiting.splice(Math.floor(random() * waiting.length), 1) as [number]
        const ask = sessions.asks[i]!
        if (sentIn[i] === restores && isActiveHanako(ask.at)) confirmed = true
        await ask.deliver()
        return true
      },
      問い合わせが失敗する: async () => {
        if (waiting.length === 0) return false
        const [i] = waiting.splice(Math.floor(random() * waiting.length), 1) as [number]
        await sessions.asks[i]!.fail()
        return true
      },
      書く: async () => {
        if (!confirmed || workspace() === null) return false
        const chief = screen.queryByRole('textbox', { name: '主訴' })
        if (chief === null) await openAndType()
        else fireEvent.change(chief, { target: { value: typed } })
        return true
      },
    }
    // 60手。どの操作も2回以上起きるまでは続ける（種ごとに決まった並びなので、落ちたときは同じ列で再現できる）
    const enough = () => Object.keys(ops).every((name) => (done.get(name) ?? 0) >= 2)
    for (let step = 0; step < 60 || (!enough() && step < 400); step++) {
      const name = pick(Object.keys(ops))
      log.push(name)
      if (await ops[name]!()) done.set(name, (done.get(name) ?? 0) + 1)
      noteAsks()
      if (!confirmed) expectHidden(`種 ${seed}：${log.join(' → ')}`)
      if (isOver()) {
        expectNothingLeft()
        await startOver()
      }
    }
    for (const name of Object.keys(ops)) expect(done.get(name) ?? 0, `種 ${seed}：「${name}」が2回起きていない`).toBeGreaterThanOrEqual(2)
  }, 60_000)
})

describe('試験の部品：見えているものの読み方', () => {
  it('隠した所の文字と欄の値は数えず、見えている所の分は数える', () => {
    const root = document.createElement('div')
    root.innerHTML = '<p>見える文</p><div hidden><p>隠した文1</p><input value="隠した値"></div><div style="display:none">隠した文2</div><div style="visibility:hidden"><p>隠した文3</p></div><textarea>見える値</textarea>'
    document.body.append(root)
    try {
      expect(shown()).toMatch(/見える文[\s\S]*見える値/)
      expect(shown()).not.toMatch(/隠した/)
    } finally {
      root.remove()
    }
  })
  it('失効の 401 と、ログインしていないときの答えは同じ形', () => {
    expect(stateReply(null).status).toBe(expired().status)
  })
})
