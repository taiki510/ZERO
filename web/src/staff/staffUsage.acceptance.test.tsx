// #84 実装G1 の実装前の受入テスト（qa）。利用の停止・解除・無効・無効から戻す窓。設計は docs/specs/staff-administration.md 20.6・20.12。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  as, band, bandButton, callsTo, card, dialog, doneNotices, filterButton, focusOnDone, focusOnNotice, holder, isDisabled, jst, listPath, noDialog, offline, once, openList, openStaff, person, press, problem, processedOnly,
  reasonBox, reply, rowOf, run, seen, select, sent, serve, settle, squeeze, staffOfClinic, suspended, textOf, usagePath, writeReason, writes, type Person, type Server,
} from './staffKit.test'

const target = (box: HTMLElement) => within(box).getByRole('region', { name: '対象の職員' })
const has = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).toContain(squeeze(text))
}
const hasNot = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).not.toContain(squeeze(text))
}
async function openFromList(userId: string, action: string): Promise<HTMLElement> {
  fireEvent.click(filterButton('すべて'))
  await select(userId)
  await waitFor(() => expect(textOf(band())).toContain(userId))
  press(band(), action)
  const box = await dialog()
  await waitFor(() => expect(textOf(target(box))).toContain(userId))
  await settle()
  return box
}
async function openDisable(userId: string, name: string): Promise<HTMLElement> {
  await openStaff(userId, name)
  press(await card('利用'), '無効にする')
  const box = await dialog()
  await waitFor(() => expect(textOf(target(box))).toContain(userId))
  return box
}
const notDone = () => expect(doneNotices()).toEqual([])

const readByTarget = '本人も、後で［自分のアカウント］で読みます。患者の名前などは書かないでください。'
const readByApprover = '承認する管理者と、本人が読みます。患者の名前などは書かないでください。'
const seenOnScreen = 'その人の端末にもう出ている内容は、次の操作か自動のロックまで残ります。'
const noOwner = '停止中に拾った継続管理の作業は「担当なし」で作られ、停止を解除しても担当は戻りません。'
const drafts = '書きかけの処方・指示が残っていると、ほかの医師も、その受付の記録を確定できません。停止を解除すると、本人が続けられます。'
const results = 'この人が確認する検査結果は、ほかの医師が「全部の未確認」から確認できます。医師に伝えてください。'

describe('#84 利用を停止する窓（20.6）', () => {
  it('対象の枠・起きること・停止で残ること・理由の注を出し、選んだ人へ開いたときの版番号で1回だけ送る。完了の文は名指し', async () => {
    const server = serve()
    await openList()
    const before = callsTo(server, 'GET', listPath).length
    const box = await openFromList('ns-hanako', '利用を停止する')
    expect(box.getAttribute('aria-label') ?? textOf(within(box).getAllByRole('heading')[0])).toContain('利用を停止する')
    expect(callsTo(server, 'GET', listPath).length, '窓を開くときに一覧を読み直す').toBeGreaterThan(before)
    has(target(box), '架空 花子', 'ns-hanako', '看護師', '有効', 'ログインしていない')
    has(box, 'すぐにログインできなくなり、開いている画面も使えなくなります。停止は、管理者1人で解除できます。', seenOnScreen, noOwner, readByTarget, '疑いを調べている途中なら、理由は「確認のため」などにしてください。')
    hasNot(box, drafts, results, '今ログイン中です') // 医師でない人には、医師だけの2つを出さない
    writeReason(box, '  確認のため  ')
    press(box, '利用を停止する')
    await focusOnNotice('架空 花子（ns-hanako）さんの利用を停止しました（08:53）。')
    await noDialog()
    expect(sent(server).map(([m, p, b]) => [m, p, { ...(b as object), reason: String((b as { reason: string }).reason).trim() }])).toEqual([
      ['POST', usagePath('ns-hanako'), { status: 'suspended', reason: '確認のため', usageRevision: 0 }],
    ])
    expect(textOf(await rowOf('ns-hanako'))).toContain('利用停止中')
  })

  it('SM-V8（停止の窓）：医師がログイン中・画面ロック中のどちらでも「診察中でないかを確かめて」が出て、書きかけの処方・指示と未確認の検査結果の注が出る', async () => {
    const people = [...staffOfClinic(), person('dr-lock', '架空 錠', ['physician'], { session: { state: 'locked', lastActivityAt: jst('08:31') } })]
    serve(people)
    await openList()
    const active = await openFromList('dr-ichiro', '利用を停止する')
    has(active, '今ログイン中です。保存していない入力は失われます。診察中でないかを確かめてください。', drafts, results, seenOnScreen, noOwner)
    has(target(active), 'ログイン中（最後の操作 08:50。08:53 時点）')
    press(active, 'やめる')
    await noDialog()
    const locked = await openFromList('dr-lock', '利用を停止する')
    has(locked, '今ログイン中です（画面ロック中）。保存していない入力は失われます。診察中でないかを確かめてください。', drafts, results)
  })

  it.each(['一覧', '職員の画面'])('SM-V8（停止の窓。20.6）：%sを開いた後に医師がログインしていたら、窓は読み直した今の内容で「診察中でないかを確かめて」を出す', async (from) => {
    const server = serve([...staffOfClinic(), person('dr-goro', '架空 五郎', ['physician'])])
    await openList()
    if (from === '一覧') {
      fireEvent.click(filterButton('すべて'))
      await select('dr-goro')
      await waitFor(() => expect(textOf(band())).toContain('dr-goro'))
    } else await openStaff('dr-goro', '架空 五郎')
    server.now = jst('08:55')
    server.people.find((p) => p.userId === 'dr-goro')!.session = { state: 'active', lastActivityAt: jst('08:54') }
    press(from === '一覧' ? band() : await card('利用'), '利用を停止する')
    const box = await dialog()
    await waitFor(() => has(target(box), 'ログイン中（最後の操作 08:54。08:55 時点）'))
    has(box, '今ログイン中です。保存していない入力は失われます。診察中でないかを確かめてください。')
    hasNot(box, 'ログインしていない')
    expect(writes(server)).toEqual([])
  })

  it('理由：空・空白だけは押せず、理由を文で出す。501字以上は今の文字数を出して押せない。500字は送れる', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    for (const empty of ['', '　 \n']) {
      writeReason(box, empty)
      await waitFor(() => expect(isDisabled(run(box, '利用を停止する'))).toBe(true))
      has(box, '理由を入れると［利用を停止する］を押せます。')
      fireEvent.click(run(box, '利用を停止する'))
    }
    writeReason(box, 'あ'.repeat(512))
    await waitFor(() => has(box, '理由は 500文字までで入れてください（今 512文字）。'))
    fireEvent.click(run(box, '利用を停止する'))
    await settle()
    expect(writes(server)).toEqual([])
    writeReason(box, 'あ'.repeat(500))
    await waitFor(() => expect(isDisabled(run(box, '利用を停止する'))).toBe(false))
    press(box, '利用を停止する')
    await seen('さんの利用を停止しました')
    expect(writes(server)[0]!.body.reason).toBe('あ'.repeat(500))
  })

  it('最初のフォーカスは窓の見出し。理由の欄の Enter では送らない。Esc とやめるでは何も送らず、開いたボタンに戻る', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    expect(document.activeElement).toBe(within(box).getAllByRole('heading')[0])
    fireEvent.keyDown(reasonBox(box), { key: 'Enter' })
    await settle()
    expect(writes(server)).toEqual([])
    fireEvent.keyDown(document.activeElement!, { key: 'Escape' })
    await noDialog()
    await waitFor(() => expect(document.activeElement).toBe(bandButton('利用を停止する')))
    expect(writes(server)).toEqual([])
  })

  it('二重に押しても送るのは1回。応答を待つ間は、もう一度押せない', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    writeReason(box, '確認のため')
    const held = holder()
    once(server, 'POST', /usage$/, held.hold)
    const button = run(box, '利用を停止する')
    fireEvent.click(button)
    fireEvent.click(button)
    await settle()
    if (button.isConnected) fireEvent.click(button)
    expect(writes(server)).toHaveLength(1)
    notDone()
    await held.deliver(server.answer)
    await seen('架空 花子（ns-hanako）さんの利用を停止しました')
    expect(writes(server)).toHaveLength(1)
  })
})

describe('#84 停止を解除する窓（20.6。SM-V8）', () => {
  it('医師：職種は今のままと書き、最後の停止（日時・人・理由）と2つの注意を出す。チェックは置かず、理由だけで押せる', async () => {
    const server = serve([...staffOfClinic(), suspended('dr-jiro', '架空 二郎', ['physician'], '今日で退職')])
    await openList()
    const box = await openFromList('dr-jiro', '停止を解除する')
    has(target(box), '架空 二郎', 'dr-jiro', '医師', '利用停止中')
    has(
      box, 'すぐにログインできるようになります。職種は、今のまま（医師）です。', '2026/12/25 18:10', '架空 守', '今日で退職',
      '本人が使うときだけ解除してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。',
      '端末をなくした、だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。', readByTarget,
    )
    expect(within(box).queryAllByRole('checkbox')).toEqual([])
    expect(isDisabled(run(box, '停止を解除する'))).toBe(true)
    writeReason(box, '誤って止めた')
    press(box, '停止を解除する')
    await focusOnDone('架空 二郎（dr-jiro）さん', '解除しました', '08:53')
    expect(sent(server)).toEqual([['POST', usagePath('dr-jiro'), { status: 'active', reason: '誤って止めた', usageRevision: 1 }]])
  })

  it('運用者が止めた人は、止めた人を「ZERO を動かしている運用者」と出す。職種が複数なら全部を出す', async () => {
    serve([...staffOfClinic(), suspended('ck-ni', '架空 二職', ['nurse', 'clerk'], '調査', null)])
    await openList()
    const box = await openFromList('ck-ni', '停止を解除する')
    has(box, 'ZERO を動かしている運用者', '調査', '職種は、今のまま（看護師・医事職員）です。')
  })
})

const byRole = {
  physician: [
    '書きかけの記録・処方・検査の指示・栄養指導の依頼の、確定と破棄（残ると、その受付を閉じられません。処方と指示は、ほかの医師の記録の確定も止めます）',
    '確定した記録と処方の、訂正と取消（別の患者に出した処方も、取消せないまま残ります）', '確定した検査の指示・栄養指導の依頼の取消（残ると、次の受付で検査をすることがあります）', 'この人が記録した予診の、訂正と取消',
  ],
  nurse: ['この人が記録した予診の、訂正と取消（残ると、誤った測定値がそのまま読まれます）'],
  dietitian: ['書きかけの栄養指導の記録の、確定と破棄（残ると、その受付の会計を送れません）', '確定した栄養指導の記録の、訂正と取消', 'この人が記録した予診（身長・体重）の、訂正と取消'],
}
const every = [...byRole.physician, ...byRole.nurse, ...byRole.dietitian]
const others = 'ほかの人がこの人の名前で片付けてはいけません（だれが確定したかが、事実と違ってしまいます）。'
const whenSuspended = `残っていれば、停止を解除して、本人に片付けてもらってください。本人が来られなくても、${others}来られないときは、停止のままにするか、残っていることを理由に書いて進んでください。`
const whenActive = `残っていれば、申請を出す前に、本人に片付けてもらってください。${others}`
const whenMe = '残っていれば、申請を出す前に片付けてください。承認された後は、だれも片付けられません。'
const checkOther = '本人に、残っていないことを確かめた（確かめられないときは、そのことを理由に書いた）'
const checkMe = '残っていないことを確かめた（残るときは、そのことを理由に書いた）'
const cannotUndo = 'もう使わない職員にします。管理者1人では戻せません（戻すには、別の管理者の承認が要ります）。急がなければ、停止のままでかまいません。'

describe('#84 SM-V8（無効にする窓）：本人にしかできないことが、職種と状態ごとに出る', () => {
  const cases: [string, Person, string[]][] = [
    ['医師', suspended('x1', '架空 甲', ['physician'], '退職'), byRole.physician],
    ['看護師', suspended('x1', '架空 甲', ['nurse'], '退職'), byRole.nurse],
    ['管理栄養士', suspended('x1', '架空 甲', ['dietitian'], '退職'), byRole.dietitian],
    ['看護師と管理栄養士', suspended('x1', '架空 甲', ['nurse', 'dietitian'], '退職'), [...byRole.nurse, ...byRole.dietitian]],
  ]
  it.each(cases)('停止中の%s：その職種の項目だけを出し、チェックと理由がそろうまで押せない。すぐ無効になり、完了の文を出す', async (_, who, items) => {
    const server = serve([...staffOfClinic(), who])
    await openList()
    const box = await openDisable('x1', '架空 甲')
    has(target(box), '架空 甲', 'x1', '利用停止中')
    has(box, cannotUndo, '次のことは、本人にしかできません。', whenSuspended, ...items)
    // 「この人が記録した予診の、訂正と取消」は、看護師の項目の書き出しでもある。職種の違う項目だけを見る。
    hasNot(box, ...every.filter((e) => !items.some((i) => i.startsWith(e))), whenActive, whenMe)
    if (who.roles.includes('physician')) has(box, results)
    else hasNot(box, results)
    writeReason(box, '退職')
    await settle()
    expect(isDisabled(run(box, '無効にする'))).toBe(true)
    fireEvent.click(run(box, '無効にする'))
    await settle()
    expect(writes(server)).toEqual([])
    fireEvent.click(within(box).getByRole('checkbox', { name: checkOther }))
    press(box, '無効にする')
    await seen('架空 甲（x1）さん')
    await waitFor(() => expect(doneNotices().join()).toContain('（x1）'))
    expect(sent(server)).toEqual([['POST', usagePath('x1'), { status: 'disabled', reason: '退職', usageRevision: 1 }]])
  })

  it('停止中の医事職員：本人にしかできないこととチェックを出さず、理由だけで押せる', async () => {
    const server = serve([...staffOfClinic(), suspended('x1', '架空 甲', ['clerk'], '退職')])
    await openList()
    const box = await openDisable('x1', '架空 甲')
    has(box, cannotUndo)
    hasNot(box, '次のことは', ...every)
    expect(within(box).queryAllByRole('checkbox')).toEqual([])
    writeReason(box, '退職')
    press(box, '無効にする')
    await waitFor(() => expect(writes(server)).toHaveLength(1))
  })

  it('有効な医師・管理者の兼務：申請になり、有効な人の文を出す。202 の後は「まだ変わっていません」で、完了と書かず、有効のまま', async () => {
    const server = serve([...staffOfClinic(), person('dr-kan', '架空 兼子', ['physician', 'admin'])])
    await openList()
    const box = await openDisable('dr-kan', '架空 兼子')
    has(box, '申請を出します。別の管理者（', '架空 守', '）が承認するまで、無効になりません。急ぐときは、先に利用を停止してください。', '次のことは、本人にしかできません。', whenActive, readByApprover, ...byRole.physician)
    hasNot(box, whenSuspended, whenMe, cannotUndo)
    writeReason(box, '退職')
    expect(within(box).queryByRole('button', { name: '無効にする' })).toBeNull()
    expect(isDisabled(run(box, '申請を出す'))).toBe(true)
    fireEvent.click(within(box).getByRole('checkbox', { name: checkOther }))
    press(box, '申請を出す')
    await focusOnNotice('まだ変わっていません。')
    has(document.body, '架空 兼子（dr-kan）さん', '承認を頼んでください。期限は 2027/01/02 08:53 です。')
    notDone()
    expect(textOf(await card('利用'))).toContain('有効')
    expect(server.people.find((p) => p.userId === 'dr-kan')!.usage).toBe('active')
    expect(sent(server)).toEqual([['POST', usagePath('dr-kan'), { status: 'disabled', reason: '退職', usageRevision: 0 }]])
  })

  it('停止中の医師・管理者の兼務：「停止のままなので、承認されるまでもログインはできません。」と、停止中の人の文', async () => {
    serve([...staffOfClinic(), suspended('dr-kan', '架空 兼子', ['physician', 'admin'], '確認のため')])
    await openList()
    const box = await openDisable('dr-kan', '架空 兼子')
    has(box, '申請を出します。', '停止のままなので、承認されるまでもログインはできません。', whenSuspended, ...byRole.physician)
    hasNot(box, '急ぐときは、先に利用を停止してください。', whenActive)
  })

  it('自分（医師・管理者）：「あなたにしかできません」と、自分の文とチェック', async () => {
    serve(staffOfClinic().map((p) => (p.userId === 'kanriko' ? { ...p, roles: ['physician', 'admin'] } : p)))
    await openList()
    const box = await openDisable('kanriko', '架空 管理子')
    has(box, '申請を出します。別の管理者（架空 守）が承認するまで、無効になりません。', '承認されると、あなたはログインできなくなります。', '次のことは、あなたにしかできません。', whenMe, ...byRole.physician)
    hasNot(box, '次のことは、本人にしかできません。', whenActive, whenSuspended)
    expect(within(box).getByRole('checkbox', { name: checkMe })).toBeTruthy()
  })

  it('有効な（管理者でない）職員：［無効にする］は押せない形で「先に利用を停止すると、無効にできます。」', async () => {
    const server = serve()
    await openList()
    await openStaff('ns-hanako', '架空 花子')
    const usage = await card('利用')
    has(usage, '先に利用を停止すると、無効にできます。')
    expect(isDisabled(run(usage, '無効にする'))).toBe(true)
    fireEvent.click(run(usage, '無効にする'))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })
})

describe('#84 無効から戻す窓（20.6。SM-V8）', () => {
  const caution = '本人がまた働くときだけ戻してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。'
  it('承認が要る：申請と書き、チェックと理由がそろうまで押せない。202 の後は無効のまま', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-saburo', '無効から戻す')
    has(target(box), '架空 三郎', 'dr-saburo', '医師', '無効')
    has(box, '申請を出します。別の管理者（架空 守）が承認するまで、戻りません。', caution, readByApprover)
    hasNot(box, 'すぐに有効に戻り')
    writeReason(box, 'また来る')
    expect(isDisabled(run(box, '申請を出す'))).toBe(true)
    fireEvent.click(within(box).getByRole('checkbox', { name: '本人がまた働くことを確かめた' }))
    press(box, '申請を出す')
    await focusOnNotice('まだ変わっていません。')
    notDone()
    expect(textOf(await rowOf('dr-saburo'))).toContain('無効')
    expect(sent(server)).toEqual([['POST', usagePath('dr-saburo'), { status: 'active', reason: 'また来る', usageRevision: 2 }]])
  })

  it('自分で承認できる：「すぐに有効に戻り」と前の職種を書き、チェックは同じ。200 の後は完了', async () => {
    const server = serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openList()
    const box = await openFromList('dr-saburo', '無効から戻す')
    has(box, 'すぐに有効に戻り、ログインできるようになります。職種は、前のまま（医師）です。', caution)
    hasNot(box, '申請を出します。')
    writeReason(box, 'また来る')
    expect(isDisabled(run(box, '無効から戻す'))).toBe(true)
    fireEvent.click(within(box).getByRole('checkbox', { name: '本人がまた働くことを確かめた' }))
    press(box, '無効から戻す')
    await waitFor(() => expect(doneNotices().join()).toContain(squeeze('架空 三郎（dr-saburo）')))
    expect(server.people.find((p) => p.userId === 'dr-saburo')!.usage).toBe('active')
  })
})

/** 窓を開いた後に、別の画面・別の管理者が、停止と解除を続けて行う。 */
async function stopAndResume(server: Server, by: string, userId: string): Promise<void> {
  server.now = jst('08:59')
  expect(await as(server, by, 'POST', usagePath(userId), { status: 'suspended', reason: '別の画面の理由', usageRevision: 0 })).toBe(200)
  server.now = jst('09:00')
  expect(await as(server, by, 'POST', usagePath(userId), { status: 'active', reason: '別の画面の理由', usageRevision: 1 })).toBe(200)
}

describe('#84 SM-V16（画面の側）と、409 revision-mismatch（20.12）', () => {
  it.each([
    ['自分の別の画面', 'kanriko', 'あなたが別の画面で先に変更しました（09:00）：利用停止中 → 有効。今の操作は行っていません。理由の入力は残っています。今の内容を確かめてください。'],
    ['別の管理者', 'mamoru', '別の職員（架空 守）が先に変更しました（09:00）：利用停止中 → 有効。あなたの操作は行っていません。理由の入力は残っています。今の内容を確かめてください。'],
  ])('%sが停止して解除した後に停止を押す：文の全体と、残った理由・今の値。「停止しました」「先に行っています」と書かない。もう一度押すと今の版番号で送る', async (_, by, text) => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-ichiro', '利用を停止する')
    writeReason(box, 'わたしの理由')
    await stopAndResume(server, by, 'dr-ichiro')
    press(box, '利用を停止する')
    await seen(text)
    hasNot(document.body, 'さんの利用を停止しました', '先に行っています')
    notDone()
    const kept = await dialog()
    has(target(kept), '架空 一郎', 'dr-ichiro', '有効')
    expect(reasonBox(kept).value).toBe('わたしの理由')
    expect(server.people.find((p) => p.userId === 'dr-ichiro')!.usage).toBe('active')
    press(kept, '利用を停止する')
    await seen('架空 一郎（dr-ichiro）さんの利用を停止しました')
    expect(writes(server).map((c) => c.body.usageRevision)).toEqual([0, 2])
  })

  it('SM-V16 の順のとおり：一覧を開いた後、窓を開く前に、別の画面で停止して解除していても、止めずに同じ文を出す', async () => {
    const server = serve()
    await openList()
    await select('dr-ichiro')
    await stopAndResume(server, 'kanriko', 'dr-ichiro')
    press(band(), '利用を停止する')
    const box = await dialog()
    await settle()
    writeReason(box, 'わたしの理由')
    press(box, '利用を停止する')
    await seen('あなたが別の画面で先に変更しました（09:00）：利用停止中 → 有効。今の操作は行っていません。理由の入力は残っています。今の内容を確かめてください。')
    notDone()
    expect(server.people.find((p) => p.userId === 'dr-ichiro')!.usage).toBe('active')
    expect(writes(server).map((c) => c.body.usageRevision)).toEqual([0])
  })

  it('最後の変更が運用者なら「ZERO を動かしている運用者が先に変更しました」。対象の枠を今の利用に替える', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-ichiro', '利用を停止する')
    writeReason(box, '確認のため')
    const p = server.people.find((x) => x.userId === 'dr-ichiro')!
    p.usage = 'disabled'
    p.usageRevision = 1
    p.usageHistory = [{ usageRevision: 1, statusBefore: 'active', statusAfter: 'disabled', changedAt: jst('09:00'), reason: '調査', actorKind: 'operator', changedBy: null, approvalKind: 'operator', approvedBy: null }]
    press(box, '利用を停止する')
    await seen('ZERO を動かしている運用者が先に変更しました（09:00）：有効 → 無効。')
    await waitFor(async () => has(target(await dialog()), '無効'))
    notDone()
  })
})

describe('#84 そのほかの 409（20.12）', () => {
  it('last-admin：止められなかったことと、先にすることを出す', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('mamoru', '利用を停止する')
    writeReason(box, '確認のため')
    once(server, 'POST', /usage$/, () => problem(409, 'last-admin'))
    press(box, '利用を停止する')
    await seen('利用を停止できませんでした。ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。')
    notDone()
  })

  it.each([
    ['self-target', '自分の利用は停止できません。'],
    ['user-disabled', '無効の職員です。'],
  ])('%s（別のタブで変わったとき）：押せない理由と同じ文を出し、一覧を読み直す。「停止しました」と書かない', async (type, text) => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    writeReason(box, '確認のため')
    const before = callsTo(server, 'GET', listPath).length
    once(server, 'POST', /usage$/, () => problem(409, type))
    press(box, '利用を停止する')
    await seen(text)
    await waitFor(() => expect(callsTo(server, 'GET', listPath).length).toBeGreaterThan(before))
    notDone()
  })

  it('404：「この職員が見つかりません。［一覧を読み直す］を押してください。」', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    writeReason(box, '確認のため')
    once(server, 'POST', /usage$/, () => problem(404, 'not-found'))
    press(box, '利用を停止する')
    await seen('この職員が見つかりません。［一覧を読み直す］を押してください。')
    notDone()
  })
})

describe('#84 停止の結果が分からない（20.12）', () => {
  const lost: [string, (server: Server) => (call: Parameters<Server['answer']>[0]) => Promise<Response>][] = [
    ['応答がない', (server) => processedOnly(server)],
    ['5xx', (server) => async (call) => {
      await server.answer(call)
      return reply({}, 502)
    }],
  ]
  it.each(lost)('%s が、サーバーでは済んでいた：読み直して、今の内容（人・時刻）だけを言う', async (_, make) => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-ichiro', '利用を停止する')
    writeReason(box, '確認のため')
    once(server, 'POST', /usage$/, make(server))
    press(box, '利用を停止する')
    await seen('架空 一郎（dr-ichiro）さんは、利用停止中です（08:53 架空 管理子）。')
    hasNot(document.body, '停止していません')
    expect(writes(server)).toHaveLength(1)
  })

  it('届いていなかった：「まだ有効です。もう一度押してください」。もう一度押せば、同じ版番号で送る', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-ichiro', '利用を停止する')
    writeReason(box, '確認のため')
    once(server, 'POST', /usage$/, offline)
    press(box, '利用を停止する')
    await seen('停止できたか、確かめられませんでした。一覧を読み直したところ、まだ有効です。もう一度［利用を停止する］を押してください。')
    hasNot(document.body, '停止していません')
    notDone()
    if (screen.queryByRole('dialog') === null) await openFromList('dr-ichiro', '利用を停止する')
    const kept = await dialog()
    if (reasonBox(kept).value === '') writeReason(kept, '確認のため')
    press(kept, '利用を停止する')
    await seen('架空 一郎（dr-ichiro）さんの利用を停止しました')
    expect(writes(server).map((c) => [c.path, c.body.usageRevision])).toEqual([[usagePath('dr-ichiro'), 0], [usagePath('dr-ichiro'), 0]])
  })

  it('読み直しもできない：入力を残し、［読み直す］で確かめる。読めたら今の内容だけを言う', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('dr-ichiro', '利用を停止する')
    writeReason(box, '確認のため')
    server.first = (call) => (call.method === 'POST' ? processedOnly(server)(call) : call.path.startsWith('/api/admin/') ? offline() : undefined)
    press(box, '利用を停止する')
    await seen('停止できたか、確かめられませんでした。入力は残っています。［読み直す］を押して確かめてください。')
    hasNot(document.body, '停止していません', 'まだ有効です')
    notDone()
    expect(reasonBox(await dialog()).value).toBe('確認のため')
    server.first = () => undefined
    press(await dialog(), '読み直す')
    await seen('架空 一郎（dr-ichiro）さんは、利用停止中です（08:53 架空 管理子）。')
    expect(writes(server)).toHaveLength(1)
  })
})

describe('#84 窓のまま離れる（20.12）', () => {
  it('理由を書いた窓から左の列で別の画面へ移ろうとしても、黙って捨てず、送りもしない', async () => {
    const server = serve()
    await openList()
    const box = await openFromList('ns-hanako', '利用を停止する')
    writeReason(box, '書きかけの理由')
    const nav = screen.queryAllByRole('button', { name: '会計連携の設定' })[0]
    if (nav !== undefined) fireEvent.click(nav)
    await settle(80)
    const stillThere = screen.queryAllByRole('textbox', { name: /^理由/ }).some((t) => (t as HTMLTextAreaElement).value === '書きかけの理由')
    expect(stillThere || textOf(document.body).includes('保存していない入力')).toBe(true)
    expect(writes(server)).toEqual([])
  })
})
