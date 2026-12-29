// #84 実装G1 の実装前の受入テスト（qa）。職種を変える窓（SM2）と、承認できる人がいないとき。設計は docs/specs/staff-administration.md 4.4・20.6・20.12。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  as, asKanriko, card, dialog, disabled, doneNotices, focusOnNotice, isDisabled, jst, kanriko, noDialog, offline, once, openList, openStaff, person, press, processedOnly, reasonBox, roleNames, rolesPath, roleOrder,
  rolesText, run, seen, sent, serve, sessionOf, settle, squeeze, staffOfClinic, suspended, textOf, writeReason, writes, type Person, type Role, type Server,
} from './staffKit.test'

const target = (box: HTMLElement) => within(box).getByRole('region', { name: '対象の職員' })
const has = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).toContain(squeeze(text))
}
const hasNot = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).not.toContain(squeeze(text))
}
const boxes = (box: HTMLElement) => within(box).getByRole('group', { name: /^変えた後の職種/ })
const check = (box: HTMLElement, role: Role) => within(boxes(box)).getByRole<HTMLInputElement>('checkbox', { name: new RegExp(`^${roleNames[role]}`) })
const checked = (box: HTMLElement) => roleOrder.filter((r) => check(box, r).checked)
function choose(box: HTMLElement, roles: readonly Role[]): void {
  for (const r of roleOrder) if (check(box, r).checked !== roles.includes(r)) fireEvent.click(check(box, r))
  expect(checked(box)).toEqual(roleOrder.filter((r) => roles.includes(r)))
}
async function openRoles(userId: string, name: string): Promise<HTMLElement> {
  await openStaff(userId, name)
  press(await card('職種'), '職種を変える')
  const box = await dialog()
  await waitFor(() => expect(textOf(target(box))).toContain(userId))
  return box
}
const both = { selfApproval: true, revision: 1, lastChange: null }

describe('#84 SM-V2・SM-K（画面の側）：職種を変える窓と、申請になったとき', () => {
  it('今の職種を入れた状態で開き、前後と変わるところを出す。202 の後は「まだ変わっていません」で、完了の知らせがなく、職種の札は前のまま', async () => {
    const server = serve()
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    has(target(box), '架空 栄', 'nt-sakae', '管理栄養士', '有効')
    expect(checked(box)).toEqual(['dietitian'])
    choose(box, ['dietitian', 'clerk'])
    has(box, '申請を出します。別の管理者（架空 守）が承認するまで、職種は変わりません。', '付く：医事職員', '管理栄養士・医事職員', '承認する管理者と、本人が読みます。患者の名前などは書かないでください。')
    hasNot(box, 'すぐに職種が変わります', '外れる：')
    expect(within(box).queryByRole('button', { name: '職種を変える' })).toBeNull()
    writeReason(box, '受付も受け持つ')
    press(box, '申請を出す')
    await focusOnNotice('架空 栄（nt-sakae）さんの職種を変える申請を出しました（08:53）。まだ変わっていません。別の管理者（架空 守）に承認を頼んでください。期限は 2027/01/02 08:53 です。')
    await noDialog()
    expect(doneNotices()).toEqual([])
    hasNot(document.body, '職種を変えました')
    const roles = await card('職種')
    has(roles, '管理栄養士', '承認待ち', '承認待ちの申請があるので、職種を変えられません。')
    expect(isDisabled(run(roles, '職種を変える'))).toBe(true)
    expect(within(roles).getAllByText('申請を見る', { exact: false }).length).toBeGreaterThan(0)
    expect(server.people.find((p) => p.userId === 'nt-sakae')!.roles).toEqual(['dietitian'])
    expect(sent(server).map(([m, p, b]) => [m, p, { ...(b as object), roles: [...(b as { roles: Role[] }).roles].toSorted() }])).toEqual([
      ['PUT', rolesPath('nt-sakae'), { roles: ['clerk', 'dietitian'], reason: '受付も受け持つ', rolesRevision: 3 }],
    ])
  })

  it('自分で承認できるとき：すぐ変わると書き、200 の後は、前と後の職種を書いた完了。札も変わる', async () => {
    serve(staffOfClinic(), [], { policy: both })
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['dietitian', 'clerk'])
    has(box, 'すぐに職種が変わります。', '本人も、後で［自分のアカウント］で読みます。患者の名前などは書かないでください。')
    hasNot(box, '申請を出します。')
    writeReason(box, '受付も受け持つ')
    press(box, '職種を変える')
    await focusOnNotice('架空 栄（nt-sakae）さんの職種を変えました（08:53）：管理栄養士 → 管理栄養士・医事職員')
    expect(doneNotices()).toHaveLength(1)
    await waitFor(async () => has(await card('職種'), '管理栄養士・医事職員'))
  })

  it('予告と違う応答（予告はすぐ変わる、応答は 202）：応答に従い「まだ変わっていません」と書く。完了と書かず、札は前のまま', async () => {
    const server = serve(staffOfClinic(), [], { policy: both })
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['dietitian', 'clerk'])
    writeReason(box, '受付も受け持つ')
    server.policy = { selfApproval: false, revision: 2, lastChange: null } // 窓を開いている間に、別の管理者が決まりを戻した
    press(box, '職種を変える')
    await focusOnNotice('まだ変わっていません。')
    expect(doneNotices()).toEqual([])
    hasNot(document.body, '職種を変えました')
    const roles = await card('職種')
    has(roles, '承認待ち')
    expect(server.people.find((p) => p.userId === 'nt-sakae')!.roles).toEqual(['dietitian'])
  })

  it('逆（予告は申請、応答は 200）：「変えました」と書き、「まだ変わっていません」と書かない', async () => {
    const server = serve()
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['dietitian', 'clerk'])
    writeReason(box, '受付も受け持つ')
    server.policy = both
    press(box, '申請を出す')
    await focusOnNotice('架空 栄（nt-sakae）さんの職種を変えました（08:53）：管理栄養士 → 管理栄養士・医事職員')
    hasNot(document.body, 'まだ変わっていません')
  })
})

/** 4.4 の守る変更1〜5 と、どれにも当たらない2つ。 */
const admin2 = disabled('ad-mukou', '架空 無効', ['admin'])
const seven: { name: string; userId: string; person: string; after?: Role[]; action?: string; guarded: boolean; aloneOk: boolean }[] = [
  { name: '1 管理者を付ける', userId: 'nt-sakae', person: '架空 栄', after: ['dietitian', 'admin'], guarded: true, aloneOk: true },
  { name: '2 管理者を外す', userId: 'mamoru', person: '架空 守', after: ['clerk'], guarded: true, aloneOk: false },
  { name: '3 自分に医師を付ける', userId: 'kanriko', person: '架空 管理子', after: ['physician', 'admin'], guarded: true, aloneOk: true },
  { name: '4 管理者を無効にする', userId: 'mamoru', person: '架空 守', action: '無効にする', guarded: true, aloneOk: false },
  { name: '5 無効の管理者を戻す', userId: 'ad-mukou', person: '架空 無効', action: '無効から戻す', guarded: true, aloneOk: true },
  { name: 'どれにも当たらない：ほかの人に医師を付ける', userId: 'nt-sakae', person: '架空 栄', after: ['physician', 'dietitian'], guarded: false, aloneOk: true },
  { name: 'どれにも当たらない：自分に医事職員を付ける', userId: 'kanriko', person: '架空 管理子', after: ['clerk', 'admin'], guarded: false, aloneOk: true },
]

describe('#84 SM-V4（画面の分類の7つ。応答との一致は SA-53 と通し試験）：すぐ変わるか、申請になるかの予告', () => {
  it.each(seven)('$name：兼務 × ほかの管理者（いる・停止中・いない）ごとに、予告の文とボタンの名前が合う', async (c) => {
    const everyone = [...staffOfClinic(), admin2]
    const stopped = suspended('mamoru', '架空 守', ['clerk', 'admin'], '長い休み', kanriko)
    const settings: [string, boolean, Person[], boolean][] = [
      ['兼務なし・いる', false, everyone, false],
      ['兼務あり・いる', true, everyone, !c.guarded],
      ['兼務あり・停止中', true, everyone.map((p) => (p.userId === 'mamoru' ? stopped : p)), !c.guarded],
      ...(c.aloneOk ? ([['兼務あり・いない', true, everyone.filter((p) => p.userId !== 'mamoru'), true], ['兼務なし・いない', false, everyone.filter((p) => p.userId !== 'mamoru'), false]] as const) : []),
    ].map(([a, b, p, o]) => [a as string, b as boolean, (p as Person[]).map((x) => ({ ...x })), o as boolean])
    for (const [name, selfApproval, people, immediate] of settings) {
      serve(people, [], { policy: { selfApproval, revision: 1, lastChange: null } })
      await openList()
      await openStaff(c.userId, c.person)
      const action = c.action ?? '職種を変える'
      press(await card(c.action === undefined ? '職種' : '利用'), action)
      const box = await dialog()
      if (c.after !== undefined) choose(box, c.after)
      const names = within(box).getAllByRole('button').map(textOf).filter((t) => t === '申請を出す' || t === action)
      expect(names, `${c.name}：${name}`).toEqual([immediate ? action : '申請を出す'])
      if (immediate) hasNot(box, '申請を出します。')
      else has(box, '申請を出します。')
      cleanup()
    }
  })
})

describe('#84 職種が付く・外れるときの注意（20.6）', () => {
  const texts = {
    physicianOn: '処方・検査の指示・記録を、医師として確定できるようになります。',
    adminOn: '職員の登録・停止と、ほかの人の仮のパスワードを出せるようになります。',
    physicianOff: 'この人が書いた記録・処方・指示は、書きかけの確定と破棄も、確定したものの訂正と取消も、だれにもできなくなります。先に本人に片付けてもらってください。',
    preinterview: 'この人が記録した予診は、訂正も取消もできなくなります。',
    nutrition: 'この人が書いた栄養指導の記録は、確定・破棄・訂正・取消ができなくなります。',
  }
  it.each<[string, Role[], Role[], (keyof typeof texts)[]]>([
    ['医師が付く', ['clerk'], ['physician', 'clerk'], ['physicianOn']],
    ['管理者が付く', ['clerk'], ['clerk', 'admin'], ['adminOn']],
    ['医師が外れる（医事職員に）', ['physician'], ['clerk'], ['physicianOff']],
    ['看護師が外れる（医事職員に）', ['nurse'], ['clerk'], ['preinterview']],
    ['看護師が外れて医師が付く（予診は変えた後の職種でもできる）', ['nurse'], ['physician'], ['physicianOn']],
    ['管理栄養士が外れる（医事職員に）', ['dietitian'], ['clerk'], ['preinterview', 'nutrition']],
    ['医事職員が付くだけ', ['nurse'], ['nurse', 'clerk'], []],
  ])('%s：その注意だけが出る', async (_, before, after, expected) => {
    serve([...staffOfClinic(), person('x1', '架空 甲', before)])
    await openList()
    const box = await openRoles('x1', '架空 甲')
    choose(box, after)
    await waitFor(() => has(box, ...expected.map((k) => texts[k])))
    // 医師が外れるときの予診・栄養指導の注意の有無は設計に書いていないので、照らさない。
    const undecided = expected.includes('physicianOff') ? ['preinterview', 'nutrition'] : []
    hasNot(box, ...(Object.keys(texts) as (keyof typeof texts)[]).filter((k) => !expected.includes(k) && !undecided.includes(k)).map((k) => texts[k]))
    for (const r of after) if (!before.includes(r)) has(box, `付く：${roleNames[r]}`)
    for (const r of before) if (!after.includes(r)) has(box, `外れる：${roleNames[r]}`)
  })
})

describe('#84 職種の変更の誤りと断り（20.6・20.12）', () => {
  it('1つも選ばない・今と同じ・理由が空は押せず、理由を文で出す。何も送らない', async () => {
    const server = serve()
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    writeReason(box, '理由')
    await waitFor(() => has(box, '今の職種と同じです。'))
    expect(isDisabled(run(box, '申請を出す'))).toBe(true)
    choose(box, [])
    await waitFor(() => has(box, '職種を1つ以上選んでください。'))
    expect(isDisabled(run(box, '申請を出す'))).toBe(true)
    choose(box, ['clerk'])
    writeReason(box, '')
    await waitFor(() => has(box, '理由を入れると［申請を出す］を押せます。'))
    fireEvent.click(run(box, '申請を出す'))
    await settle()
    expect(writes(server)).toEqual([])
  })

  it('無効の職員の［職種を変える］は押せない形で「無効の職員です。先に、無効から戻してください。」', async () => {
    serve()
    await openList()
    await openStaff('dr-saburo', '架空 三郎')
    const roles = await card('職種')
    has(roles, '無効の職員です。先に、無効から戻してください。')
    expect(isDisabled(run(roles, '職種を変える'))).toBe(true)
  })

  it('SM-V16（職種）：窓を開いた後に自分の別の画面で変えて戻していたら「今の操作は行っていません」。前後の表を今の値に替え、理由を残す', async () => {
    const server = serve(staffOfClinic(), [], { policy: both })
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    writeReason(box, 'わたしの理由')
    server.now = jst('08:59')
    expect(await as(server, 'kanriko', 'PUT', rolesPath('nt-sakae'), { roles: ['dietitian', 'clerk'], reason: '先', rolesRevision: 3 })).toBe(200)
    server.now = jst('09:00')
    expect(await as(server, 'kanriko', 'PUT', rolesPath('nt-sakae'), { roles: ['dietitian', 'physician'], reason: '先', rolesRevision: 4 })).toBe(200)
    press(box, '職種を変える')
    await seen('あなたが別の画面で先に変更しました（09:00）：管理栄養士・医事職員 → 医師・管理栄養士。今の操作は行っていません。理由の入力は残っています。今の内容を確かめてください。')
    expect(doneNotices()).toEqual([])
    hasNot(document.body, '職種を変えました')
    const kept = await dialog()
    has(target(kept), '医師・管理栄養士')
    expect(reasonBox(kept).value).toBe('わたしの理由')
  })

  it('窓を開いた後に別の管理者が先に申請した（409 change-pending）：だれがいつ出したかと、自分の申請は出していないこと、［申請を見る］', async () => {
    const server = serve()
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    writeReason(box, '受付に移る')
    server.now = jst('09:00')
    expect(await as(server, 'mamoru', 'PUT', rolesPath('nt-sakae'), { roles: ['nurse'], reason: '先', rolesRevision: 3 })).toBe(202)
    press(box, '申請を出す')
    await seen('この職員には、承認待ちの申請があります（架空 守、09:00）。あなたの申請は出していません。')
    expect(textOf(document.body)).toContain('申請を見る')
    expect(doneNotices()).toEqual([])
    hasNot(document.body, '職種を変える申請を出しました')
    expect(server.changes).toHaveLength(1)
  })

  it.each<[string, (server: Server) => (call: Parameters<Server['answer']>[0]) => Promise<Response>, boolean]>([
    ['届いていなかった', () => offline, false],
    ['サーバーでは済んでいた', processedOnly, true],
  ])('結果が分からない（%s）：読み直した今の職種と合うことだけを言い、できていないと言い切らない', async (_, make, applied) => {
    const server = serve(staffOfClinic(), [], { policy: both })
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    writeReason(box, '受付に移る')
    once(server, 'PUT', /roles$/, make(server))
    press(box, '職種を変える')
    // 職種の文の全体は設計にない（停止の文だけがある）。停止と同じ形で、確かめる骨だけを見る。
    if (applied) await waitFor(() => has(document.activeElement as HTMLElement, '架空 栄（nt-sakae）さん', '医事職員'))
    else await seen('確かめられませんでした。')
    hasNot(document.body, '変えていません', '変わっていません')
    if (!applied) expect(doneNotices()).toEqual([])
    expect(server.people.find((p) => p.userId === 'nt-sakae')!.roles).toEqual(applied ? ['clerk'] : ['dietitian'])
  })
})

describe('#84 SM-V18：承認できる人がいないとき。対象の停止を解くよう勧めず、候補の状態ごとに正しい文を出す', () => {
  const noOne = '承認できる管理者がいません。'
  const askSelf = 'ZERO を動かしている運用者に「管理者が1人なので、申請と承認を同じ人が行えるようにしてほしい」と伝えてください。'
  const lost = (name: string, userId: string, by = '架空 管理子') =>
    `${name}（${userId}）さんは管理者ですが、利用停止中です（2026/12/25 18:10 ${by}「端末をなくした」）。承認のためだけに、停止を解除しないでください。本人がまた使うときは、停止を解除すると承認できます。端末をなくした・だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。戻らないときは、運用者に伝えてください。`
  const stopped = (userId = 'mamoru', name = '架空 守') => suspended(userId, name, ['admin'], '端末をなくした', kanriko)
  const clinic = (...admins: Person[]) => [...staffOfClinic().filter((p) => p.userId !== 'mamoru'), ...admins]
  const operator = 'ZERO を動かしている運用者に「架空 守（mamoru）を無効にしてほしい」と伝えてください。'

  /** 申請の前の窓と、202 の後の両方で同じ文が出る。 */
  async function bothPlaces(box: HTMLElement, texts: string[], not: string[]): Promise<void> {
    await waitFor(() => has(box, noOne, ...texts))
    hasNot(box, ...not)
    writeReason(box, '架空の理由')
    const boxCheck = within(box).queryByRole('checkbox', { name: /残っていないことを確かめた/ })
    if (boxCheck !== null) fireEvent.click(boxCheck)
    press(box, '申請を出す')
    await noDialog()
    await waitFor(() => has(screen.getByRole('main'), noOne, 'まだ変わっていません。', ...texts))
    hasNot(screen.getByRole('main'), ...not)
    expect(doneNotices()).toEqual([])
  }

  it('管理者2人で一方が停止中：別の人の職種の変更 → 停止中の候補の文（だれが・いつ・なぜ止めたか）', async () => {
    serve(clinic(stopped()))
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    await bothPlaces(box, [lost('架空 守', 'mamoru')], [askSelf])
  })

  it('同じ場面で、その停止中の人の無効化 → 停止を解かないで、運用者に無効化を頼む。候補にその人を挙げない', async () => {
    serve(clinic(stopped()))
    await openList()
    await openStaff('mamoru', '架空 守')
    press(await card('利用'), '無効にする')
    await bothPlaces(await dialog(), [`架空 守（mamoru）さんは停止のままなので、ログインはできません。停止を解除しないでください。無効にするには、${operator}無効になったら、この申請は要りません。`],
      [askSelf, '停止を解除すると承認できます', '準備が済むと承認できます'])
  })

  it('同じ場面で、その停止中の人の職種の変更 → 使えるようになってから申請するか、運用者に無効化を頼む', async () => {
    serve(clinic(stopped()))
    await openList()
    const box = await openRoles('mamoru', '架空 守')
    choose(box, ['clerk'])
    await bothPlaces(box, ['停止を解除しないでください。', `本人がまた働くなら、使えるようになってから申請してください。戻らないなら、${operator}`], [askSelf, 'この申請は要りません', '停止を解除すると承認できます'])
  })

  it('有効だが認証アプリのない管理者の無効化 → 先に利用を停止するよう書く', async () => {
    serve(clinic(person('mamoru', '架空 守', ['admin'], { hasSecondFactor: false })))
    await openList()
    await openStaff('mamoru', '架空 守')
    press(await card('利用'), '無効にする')
    await bothPlaces(await dialog(), ['先に利用を停止してください。', operator], [askSelf, '停止のままなので', '登録すると承認できます'])
  })

  it('ほかに管理者がいない → 運用者に兼務を頼む文', async () => {
    serve(clinic())
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    await bothPlaces(box, [`${askSelf}その後、この申請を自分で承認できます。`], ['停止を解除'])
  })

  it.each<[string, Partial<Person>, string]>([
    ['準備中', { credential: 'not_issued', hasSecondFactor: false }, '架空 守（mamoru）さんは管理者ですが、最初のログインの準備中です。準備が済むと承認できます。'],
    ['認証アプリなし', { hasSecondFactor: false }, '架空 守（mamoru）さんは管理者ですが、認証アプリが登録されていないので、ログインできません。登録すると承認できます。'],
  ])('候補が%s → その文と［職員を開く］', async (_, over, text) => {
    serve(clinic(person('mamoru', '架空 守', ['admin'], over)))
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    has(box, noOne, text, '職員を開く')
    await bothPlaces(box, [text], [askSelf])
  })

  it('3人のうち2人が停止中で、1人の無効化 → もう1人だけを候補に出し、対象の停止を解くよう書かない', async () => {
    serve(clinic(stopped(), stopped('tasuku', '架空 助')))
    await openList()
    await openStaff('mamoru', '架空 守')
    press(await card('利用'), '無効にする')
    await bothPlaces(await dialog(), [lost('架空 助', 'tasuku')], [askSelf, '架空 守（mamoru）さんは管理者ですが'])
  })

  it('承認できる人がいるときは、この注意が出ない', async () => {
    serve()
    await openList()
    const box = await openRoles('nt-sakae', '架空 栄')
    choose(box, ['clerk'])
    hasNot(box, noOne, askSelf)
  })
})

describe('#84 職員の画面（SM2）の見出しと、別の人へ移ったとき', () => {
  it('見出しに氏名・利用者ID・利用・時点。職種の札は今の職種', async () => {
    serve()
    await openList(sessionOf('kanriko', asKanriko.displayName, ['admin'], asKanriko.permissions))
    await openStaff('ck-ichiro', '架空 一郎')
    has(screen.getByRole('main'), '職員：架空 一郎', 'ck-ichiro', '有効', '08:53 時点の内容')
    has(await card('職種'), rolesText(['clerk']))
    hasNot(await card('職種'), '医師')
  })

  it('同じ氏名の別の人を開き直しても、前の人への操作の知らせと入力を持ち越さず、開いた人へだけ送る', async () => {
    const server = serve(staffOfClinic(), [], { policy: both })
    await openList()
    const box = await openRoles('dr-ichiro', '架空 一郎')
    choose(box, ['physician', 'clerk'])
    writeReason(box, '前の人の理由')
    press(box, '職種を変える')
    await seen('架空 一郎（dr-ichiro）さんの職種を変えました')
    press(screen.getByRole('main'), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    const next = await openRoles('ck-ichiro', '架空 一郎')
    hasNot(screen.getByRole('main'), '（dr-ichiro）さんの職種を変えました')
    expect(checked(next)).toEqual(['clerk'])
    expect(reasonBox(next).value).toBe('')
    choose(next, ['clerk', 'nurse'])
    writeReason(next, '後の人の理由')
    press(next, '職種を変える')
    await seen('架空 一郎（ck-ichiro）さんの職種を変えました')
    expect(sent(server).map((s) => s[1])).toEqual([rolesPath('dr-ichiro'), rolesPath('ck-ichiro')])
  })
})
