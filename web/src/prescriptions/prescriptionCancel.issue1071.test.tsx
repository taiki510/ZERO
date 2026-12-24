// #1071（リスクA）実装前の受入テスト：確定した処方の取消（docs/specs/prescriptions-ui.md 14.2・14.6・14.7・14.10）。
// 実装がまだないので、今は落ちる（落ちる理由は、［取消にする］と取消の窓がまだないこと）。
// 設計にないため決めた読み方：
//   (a) 409 prescription-context-mismatch の文は、14.10 の表と見本 pc-states.html で語の順が違うので、「取消にしていません。」と「この画面は、開いている患者・受付と合いません。」「受付一覧から開き直してください。」があることを照らす。
//   (b) 理由が空のときの「取消できない理由」の言葉は決まっていないので照らさない（区分とチェックの言葉は照らす）。
//   (c) 会計連携の止めの符号は、既にある billingActivity（reception-list-remaining.md 7.1）。
// 架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, cancelDialog, cancellation, cancelRx, CANCEL, CANCEL_REASON, card, checks, disabled, draft, drugX, drugY, drugZ, encounterJson, expectIn, expectNotIn, fillCancel, focused, focusOn, hold, isCancel, isEncounter, isRxList, isVersions, json, labelOf,
  line, listJson, lost, noDialog, NOW, openCancel, openRx, p1, p1b, panel, pressCancel, problem, radioOf, reasonBox, rx, rxTab, screenText, seen, sendCancel, serve, settle, show, squeeze, textOf, twoLines, ver, visit, world,
  type Call, type Status, type World,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 3000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const ctx = { patientId: 'p-1', encounterId: 'e-p-1' }
const NAMED = `処方（${drugX} ほか1剤）`
const MIXUP_AFTER =
  '正しい患者・受付の処方は、まだ出ていません。正しい受付を開いて、新しく処方を書いてください（取消した処方は写せません）。「診察終了」以後の受付では、見出しの［状態を戻す］で戻せるときだけ書けます。戻せないときは、レセコンでの入力や手書きの処方箋など、ZERO の外での対応になります。'
const UNKNOWN = '取消にできたかどうか確かめられませんでした。［取消にできたか確かめる］を押してください（同じ取消を確かめるので、二重にはなりません）。'
const STILL_UNKNOWN = '取消にできたかどうか、まだ確かめられません。［取消にできたか確かめる］をもう一度押してください（同じ取消を確かめるので、二重にはなりません）。'
const AGAIN = '取消にできたか確かめる'
const SENTENCES_OF_NOT_DONE = ['処方は変わっていません', '取消にできませんでした', '最初の取消も行われていませんでした']

describe('REQ-405・REQ-323 #1071 取消の窓（14.6）', () => {
  it('［取消にする］は、押した後に受付の処方の一覧と受付1件を読み直してから窓を開き、患者・受付・版・全部の行を出す。最初のフォーカスは見出しで、開いた直後は送れない（PU-9。患者の識別）', async () => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1, { lines: [...twoLines(), line(3, 'ZX0020', drugZ, '2', { note: '架空の補足：食後に' })] })] })] })
    const calls = serve(w)
    show()
    await openRx()
    const before = calls.length
    const d = await openCancel()
    const reads = calls.slice(before)
    expect(reads.filter(isRxList(p1))).toHaveLength(1)
    expect(reads.filter(isEncounter(p1)).length).toBeGreaterThanOrEqual(1)
    for (const t of ['架空 春子', 'カクウ ハルコ', '0000101', '1958/03/14', '満68歳', '女', '同じ読み', '操作している受付：2026/12/23 09:55 受付（本日）', '診察中']) expectIn(d, t)
    for (const t of ['次の処方を取消にします。取消にした処方は元に戻せません。', '院外処方　第1版（確定：架空 一郎 2026/12/23 10:31）', drugX, drugY, drugZ, '2錠', '架空の補足：食後に']) expectIn(d, t)
    await waitFor(() => expect(focused().tagName).toMatch(/^H[1-6]$/))
    expect(squeeze(focused().textContent)).toBe(squeeze(CANCEL))
    expect(disabled(buttonIn(d, '取消にする'))).toBe(true)
    for (const c of ['mixup', 'other'] as const) expect(radioOf(d, c).checked).toBe(false)
    expect(calls.filter(isCancel)).toHaveLength(0)
  })

  it('第2版以上の処方は、第1版も含めて取消になることを出し、最新の版を送る', async () => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2, { dispensing: 'inside' })] })] })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    expectIn(d, '院内処方　第2版（訂正あり。')
    expectIn(d, '第1版も含めて取消になります。')
    fillCancel(d)
    sendCancel(d)
    await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(1))
    expect(calls.find(isCancel)!.body).toMatchObject({ ...ctx, versionId: 'rx-p-1-v2' })
  })

  it('同じ受付に処方が2件あるとき、押したカードの処方だけが窓に出て、その処方だけが取消になる', async () => {
    const w = world({ rxs: [rx(p1, 'rx-a'), rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel(drugZ)
    expectIn(d, drugZ)
    expectNotIn(d, drugX)
    fillCancel(d)
    sendCancel(d)
    await seen(`処方（${drugZ}）を取消にしました`)
    expect(calls.find(isCancel)!.path).toBe('/api/prescriptions/rx-b/cancel')
    expect(calls.find(isCancel)!.body).toMatchObject({ versionId: 'rx-b-v1', cause: 'mixup', reason: CANCEL_REASON })
    expect(w.rxs.map((r) => r.cancellation === null)).toEqual([true, false])
  })

  type Scene = { name: string; status: Status; blocked?: boolean; past?: boolean; notice: (label: string) => string; check: string | null; billing: boolean }
  const NOT_POSSIBLE = (l: string) => `この受付は「${l}」で、状態を戻せないため、取消した処方をこの受付では出し直せません。出し直しが要るときは、レセコンでの入力や手書きの処方箋など、ZERO の外での対応になります。`
  const NOT_YET = (l: string) => `この受付は「${l}」です。出し直すときは、［診察を始める］を押してから、この受付で新しく処方を書きます。`
  const CHECK_NO = 'この受付では処方を出し直せないことを確かめた'
  const scenes: Scene[] = [
    { name: '受付済み（戻した受付）', status: 'accepted', notice: NOT_YET, check: null, billing: false },
    { name: '予診済み（戻した受付）', status: 'pre_examined', notice: NOT_YET, check: null, billing: false },
    { name: '診察中', status: 'in_examination', notice: () => '出し直すときは、この受付で新しく処方を書きます。', check: null, billing: false },
    {
      name: '今日の診察終了で戻せる',
      status: 'examination_finished',
      notice: (l) => `この受付は「${l}」なので、このままでは処方を出し直せません。出し直すときは、診察画面の見出しの［状態を戻す］で「診察中」に戻してから書きます（会計連携の送信が始まると戻せません）。`,
      check: 'この受付では、このままでは処方を出し直せないことを確かめた',
      billing: false,
    },
    { name: '会計連携が始まって戻せない診察終了', status: 'examination_finished', blocked: true, notice: NOT_POSSIBLE, check: CHECK_NO, billing: false },
    { name: '会計待ち', status: 'awaiting_billing', notice: NOT_POSSIBLE, check: CHECK_NO, billing: true },
    { name: '会計済み', status: 'settled', notice: NOT_POSSIBLE, check: CHECK_NO, billing: true },
    { name: '前の日の診察終了', status: 'examination_finished', past: true, notice: NOT_POSSIBLE, check: CHECK_NO, billing: false },
  ]
  const cases = scenes.flatMap((s) => (['mixup', 'other'] as const).map((cause) => [s.name, cause === 'mixup' ? '取り違え' : 'その他', s, cause] as const))

  it.each(cases)('PC-V3（HZ-142・HZ-137・HZ-158）：%s × %s：出し直しの注意が全文で合い、ほかの状態の注意と「新しい受付」の案内は出ず、区分・理由・チェックがそろうまで送れない', async (_, __, s, cause) => {
    const w = world()
    w.visits[0] = visit(p1, { status: s.status })
    if (s.blocked) w.visits[0].revert = { to: 'in_examination', operation: 'record.physician.write', blockedBy: 'billingActivity' }
    if (s.past) w.visits[0].revert = null
    const calls = serve(w)
    if (s.past) vi.setSystemTime(new Date('2026-12-24T01:45:00Z')) // 受付は前の日のもの
    show()
    await openRx()
    const d = await openCancel()
    const label = labelOf(s.status)
    expectIn(d, s.notice(label))
    // ほかの状態の注意が混ざらない
    for (const other of [NOT_POSSIBLE(label), NOT_YET(label), '出し直すときは、この受付で新しく処方を書きます。', 'このままでは処方を出し直せません。']) if (!squeeze(s.notice(label)).includes(squeeze(other))) expectNotIn(d, other)
    expect(textOf(d)).not.toMatch(/新しい受付|受付を作/)
    const billing = `この受付は「${label}」です。取消にしたら、会計連携で送った内容やレセコンの内容との違いを、医事職員に確かめてもらってください。`
    if (s.billing) expectIn(d, billing)
    else expectNotIn(d, '会計連携で送った内容')
    if (s.past) expectNotIn(d, '（本日）')

    expectIn(d, '取消できない理由')
    expectIn(d, '区分を選んでいません')
    const send = () => buttonIn(cancelDialog(), '取消にする')
    expect(disabled(send())).toBe(true)
    fireEvent.click(radioOf(d, cause))
    expectNotIn(d, '区分を選んでいません')
    const mixup = '正しい患者・受付の処方は、まだ出ていません。取消の後に、正しい受付を開いて、新しく処方を書いてください。'
    const other = '量・日数などを直すだけなら、取消でなく［やめる］から［訂正する］を使います。'
    expectIn(d, cause === 'mixup' ? mixup : other)
    expectNotIn(d, cause === 'mixup' ? other : mixup)
    expect(disabled(send())).toBe(true)
    fireEvent.change(reasonBox(d), { target: { value: ' 　 ' } }) // 空白だけ
    for (const c of checks(d)) fireEvent.click(c)
    expect(disabled(send())).toBe(true)
    fireEvent.change(reasonBox(d), { target: { value: CANCEL_REASON } })
    expect(checks(d)).toHaveLength(s.check === null ? 0 : 1)
    if (s.check !== null) {
      const box = within(d).getByRole<HTMLInputElement>('checkbox', { name: (n) => squeeze(n) === squeeze(s.check) })
      expect(box.checked).toBe(true)
      fireEvent.click(box) // 外すと送れない
      expect(disabled(send())).toBe(true)
      expectIn(d, '取消できない理由')
      fireEvent.click(send())
      expect(calls.filter(isCancel)).toHaveLength(0)
      fireEvent.click(box)
    }
    expect(disabled(send())).toBe(false)
    expectNotIn(d, '取消できない理由')
    fireEvent.click(send())
    await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(1))
    expect(calls.find(isCancel)!.body).toMatchObject({ ...ctx, versionId: 'rx-p-1-v1', cause, reason: CANCEL_REASON })
    expect(typeof calls.find(isCancel)!.body.requestId).toBe('string')
    await seen(`${NAMED}を取消にしました`)
    expect(w.visits[0].status).toBe(s.status)
  })

  it('［やめる］では何も送らず、窓を開き直すと区分・理由は空に戻っている', async () => {
    const calls = serve(world())
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    fireEvent.click(buttonIn(d, 'やめる'))
    await waitFor(noDialog)
    expect(focused()).not.toBe(document.body)
    expect(calls.filter(isCancel)).toHaveLength(0)
    const again = await openCancel()
    expect(radioOf(again, 'mixup').checked).toBe(false)
    expect(reasonBox(again).value).toBe('')
  })

  it('PC-V11（取消の二度押しだけ）：送信中は［やめる］も［取消にする］も押せず「取消にしています…」と出て、続けて押しても要求は1つ', async () => {
    const w = world()
    const h = hold(isCancel)
    w.hooks.push(h)
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    const b = buttonIn(d, '取消にする')
    fireEvent.click(b)
    fireEvent.click(b)
    await waitFor(() => expectIn(d, '取消にしています…'))
    fireEvent.click(b)
    expect(disabled(buttonIn(d, 'やめる'))).toBe(true)
    expect(calls.filter(isCancel)).toHaveLength(1)
    h.release()
    await seen(`${NAMED}を取消にしました`)
    expect(calls.filter(isCancel)).toHaveLength(1)
  })
})

describe('REQ-405・REQ-323 #1071 取消の前の読みが、読めない・合わない（PU-9。PC-V17）', () => {
  const READ_FAILED = ['処方と受付の今の状態を読み込めませんでした。取消にしていません。もう一度［取消にする］を押してください。']
  const MISMATCH = ['取消にしていません。', 'この画面は、開いている患者・受付と合いません。', '受付一覧から開き直してください。']
  const GONE = ['取消にしていません。この処方は変わっています。一覧を読み直しました。']
  const scenes: [string, (w: World) => void, string[]][] = [
    ['処方の一覧を読めない', (w) => void w.hooks.push({ when: isRxList(p1), reply: () => problem(500, 'x') }), READ_FAILED],
    ['受付1件を読めない', (w) => void w.hooks.push({ when: isEncounter(p1), reply: lost }), READ_FAILED],
    ['処方の一覧の patientId が違う', (w) => void w.hooks.push({ when: isRxList(p1), reply: () => json({ ...listJson(w, 'e-p-1'), patientId: 'p-2' }) }), MISMATCH],
    ['処方の一覧の encounterId が違う', (w) => void w.hooks.push({ when: isRxList(p1), reply: () => json({ ...listJson(w, 'e-p-1'), encounterId: 'e-p-2' }) }), MISMATCH],
    ['受付1件の patientId が違う', (w) => void w.hooks.push({ when: isEncounter(p1), reply: () => json({ ...encounterJson(w.visits[0]), patientId: 'p-2' }) }), MISMATCH],
    ['受付1件の encounterId が違う', (w) => void w.hooks.push({ when: isEncounter(p1), reply: () => json(encounterJson(w.visits[1])) }), MISMATCH],
    ['その処方が確定した処方にない（別の画面で取消した）', (w) => void (w.rxs[0].cancellation = cancellation()), GONE],
    ['知らない受付の状態', (w) => void w.hooks.push({ when: isEncounter(p1), reply: () => json({ ...encounterJson(w.visits[0]), status: 'unknown_status' }) }), READ_FAILED],
  ]
  it.each(scenes)('PC-V17（HZ-007）：%s なら、窓を開かず取消の要求を出さず、理由を面の上に出す', async (_, change, texts) => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    change(w)
    await pressCancel()
    for (const t of texts) await seen(t)
    await settle()
    noDialog()
    expect(calls.filter(isCancel)).toHaveLength(0)
    expect(focused()).not.toBe(document.body)
  })

  it('PC-V17（読み込み中だけ）：読みが終わるまで「処方を読み込んでいます…」を出して窓を開かず、続けて押しても窓は1つ', async () => {
    const w = world()
    serve(w)
    show()
    await openRx()
    const h = hold(isRxList(p1))
    w.hooks.push(h)
    await pressCancel()
    await seen('処方を読み込んでいます…')
    noDialog()
    const b = within(await card()).queryByRole('button', { name: '取消にする' })
    if (b !== null) fireEvent.click(b)
    h.release()
    await screen.findByRole('dialog', { name: CANCEL })
    await settle()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
  })
})

describe('REQ-405・REQ-323 #1071 取消の後の知らせ（14.7。PC-V5）', () => {
  const combos = [true, false].flatMap((mixup) => [true, false].flatMap((affected) => [true, false].map((remaining) => [mixup, affected, remaining] as const)))
  it.each(combos)('PC-V5：取り違え=%s・古い紙=%s・残る処方=%s：完了にフォーカスがあり、注意はそれに合うものだけで、数が合い、タブの数が替わる', async (mixup, affected, remaining) => {
    const w = world()
    w.rxs[0].printed = affected
    if (remaining) w.rxs.push(rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] }))
    serve(w)
    show()
    await openRx()
    await cancelRx(mixup ? 'mixup' : 'other')
    await seen(`${NAMED}を取消にしました（10:45）。`)
    await waitFor(noDialog)
    await focusOn('を取消にしました（10:45）')
    const count = Number(mixup) + Number(affected)
    if (count === 0) expect(screenText()).not.toMatch(/下の注意/)
    else await seen(`下の注意 ${count}件を確かめてください。`)
    if (mixup) await seen(MIXUP_AFTER)
    else expect(screenText()).not.toContain('正しい患者・受付の処方は、まだ出ていません')
    if (affected) await waitFor(() => expect(screenText()).toMatch(/この処方の処方箋(（第[0-9]+回）)?は古い版の紙になりました。古い紙の始末を医事職員に頼んでください。/))
    else expect(screenText()).not.toContain('古い版の紙になりました')
    expect(screenText()).not.toContain('レセコンの内容との違い')
    const tab = squeeze(rxTab().getAttribute('aria-label') ?? rxTab().textContent)
    expect(tab).toContain(`確定${remaining ? 1 : 0}`)
    expect(tab).toContain('取消1')
    expect(screenText()).not.toContain('受付を取り消せます') // できない操作を頼まない
  })

  it.each<[Status, boolean]>([['awaiting_billing', false], ['awaiting_billing', true], ['settled', false]])('PC-V5（会計連携の注意だけ）：%s の受付で残る処方=%s でも、会計連携とレセコンの違いを医事職員に頼む注意が出る。「すべて取消」は残る処方がないときだけ', async (status, remaining) => {
    const w = world()
    w.visits[0] = visit(p1, { status })
    if (remaining) w.rxs.push(rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] }))
    serve(w)
    show()
    await openRx()
    await cancelRx('other')
    await seen(`この受付は「${labelOf(status)}」です。会計連携で送った内容やレセコンの内容との違いを、医事職員に確かめてもらってください。`)
    await seen('下の注意 1件を確かめてください。')
    if (remaining) expect(screenText()).not.toContain('この受付の処方は、すべて取消になりました')
    else await seen('この受付の処方は、すべて取消になりました。')
  })

  it('取り違えの注意は、同じ受付を開いている間は残り、開き直したら出ない（取消した処方の「区分：取り違え」は残る）', async () => {
    serve(world())
    show()
    await openRx()
    await cancelRx('mixup')
    await seen(MIXUP_AFTER)
    await openRx(p1b)
    await openRx(p1)
    expectIn(await card(), '区分：取り違え')
    expect(screenText()).not.toContain('正しい患者・受付の処方は、まだ出ていません')
  })
})

describe('REQ-405・REQ-323 #1071 取消が断られた・失敗した（14.10。PC-V10）', () => {
  const NOT_DONE = '取消にしていません。'
  const closed: [string, (w: World) => void, string[]][] = [
    ['prescription-context-mismatch', (w) => void w.hooks.push({ when: isCancel, reply: () => problem(409, 'prescription-context-mismatch') }), [NOT_DONE, 'この画面は、開いている患者・受付と合いません。', '受付一覧から開き直してください。']],
    ['open-draft-exists', (w) => void (w.rxs[0].draft = draft(2)), ['取消にしていません。訂正の下書きがあります。取消すには、先に訂正の下書きを破棄してください。']],
    ['not-prescription-author（403）', (w) => void w.hooks.push({ when: isCancel, reply: () => problem(403, 'not-prescription-author') }), [NOT_DONE, 'この処方を確定した医師だけが、訂正・取消をできます。']],
    ['encounter-cancelled', (w) => void (w.visits[0].status = 'cancelled'), ['取消にしていません。この受付は取り消されています。受付一覧を読み直してください。']],
  ]
  it.each(closed)('PC-V10（取消の %s だけ）：窓を閉じ、「取消にしていません」を先に書いた文を面の上に出し、フォーカスを body に落とさず、取消したと出さない', async (_, change, texts) => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    change(w)
    sendCancel(d)
    for (const t of texts) await seen(t)
    await waitFor(noDialog)
    expect(focused()).not.toBe(document.body)
    expect(screenText()).not.toContain('を取消にしました')
    expect(calls.filter(isCancel)).toHaveLength(1)
    expect(w.rxs[0].cancellation).toBeNull()
  })

  it.each(['mixup', 'other'] as const)('PC-V10（取消の prescription-already-cancelled だけ。先の取消の区分 %s）：誰がいつ取消したかを出し、自分が取消したとは書かず、取り違えのときだけ注意を出す', async (cause) => {
    const w = world()
    serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d, cause === 'mixup' ? 'other' : 'mixup') // 送る区分は先の取消と逆にして、読み直した区分で決まることを見る
    w.rxs[0].cancellation = cancellation({ cause })
    sendCancel(d)
    await waitFor(noDialog)
    await waitFor(() => expect(screenText()).toMatch(/この処方は、既に取消になっています（(2026\/12\/23)?10:44架空一郎）。一覧を読み直しました。/))
    expect(screenText()).not.toContain('を取消にしました')
    if (cause === 'mixup') await seen('正しい患者・受付の処方は、まだ出ていません')
    else expect(screenText()).not.toContain('正しい患者・受付の処方は、まだ出ていません')
  })

  it('PC-V10（取消の request-id-reused だけ）：取消にしたとも、していないとも言い切らず、読み直した一覧で確かめるよう出す', async () => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    w.hooks.push({ when: isCancel, reply: () => problem(409, 'request-id-reused') })
    const before = calls.filter(isRxList(p1)).length
    sendCancel(d)
    await seen('取消にできたかは、読み直した一覧で確かめてください。')
    expect(screenText()).not.toContain('を取消にしました')
    expect(calls.filter(isRxList(p1)).length).toBeGreaterThan(before)
  })

  it('PC-V10（取消の 500 と 400 だけ）：窓と入力を残し、500 は「処方は変わっていません」と出してもう一度送れる。400 は窓の中に出す', async () => {
    const w = world()
    w.hooks.push({ when: isCancel, reply: () => problem(500, 'x') }, { when: isCancel, reply: () => problem(400, 'cancel-reason-required') })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    sendCancel(d)
    await waitFor(() => expectIn(cancelDialog(), '取消にできませんでした。処方は変わっていません。もう一度［取消にする］を押してください。'))
    expect(reasonBox(d).value).toBe(CANCEL_REASON)
    expect(radioOf(d, 'mixup').checked).toBe(true)
    await waitFor(() => expect(disabled(buttonIn(cancelDialog(), '取消にする'))).toBe(false))
    sendCancel(cancelDialog())
    await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(2))
    await settle()
    expect(reasonBox(cancelDialog()).value).toBe(CANCEL_REASON)
    expect(w.rxs[0].cancellation).toBeNull()
  })
})

describe('REQ-405 #1071 窓を開いている間に別の画面で訂正された（取消の version-not-latest。PC-V10、HZ-136）', () => {
  const VERSION_CHECK = '第2版の内容を確かめた（第1版から替わりました）'
  const versionBox = () => within(cancelDialog()).getByRole<HTMLInputElement>('checkbox', { name: (n) => squeeze(n) === squeeze(VERSION_CHECK) })
  const second = () => ver('rx-p-1', 2, { dispensing: 'inside', lines: [line(1, 'ZX0001', drugX, '3'), line(2, 'ZX0020', drugZ)] })

  async function replaced(status: Status, prepare?: (w: World) => void): Promise<{ w: World; calls: Call[]; release: () => void }> {
    const w = world()
    w.visits[0] = visit(p1, { status })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d, 'mixup')
    w.rxs[0].versions.push(second())
    prepare?.(w)
    const h = hold(isRxList(p1))
    w.hooks.push(h)
    sendCancel(d)
    await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(1))
    return { w, calls, release: h.release }
  }

  it.each<Status>(['in_examination', 'examination_finished'])('PC-V10 (1)(2)(4)：%s の受付で、読み直しの間も替えた直後も続けて押して2つ目の要求が出ず、中身が第2版に替わり、空のチェックを入れて初めて、第2版の versionId と新しい requestId で送る', async (status) => {
    const { w, calls, release } = await replaced(status)
    const press = () => {
      fireEvent.click(buttonIn(cancelDialog(), '取消にする'))
      fireEvent.keyDown(focused(), { key: 'Enter', code: 'Enter' })
      fireEvent.keyUp(focused(), { key: 'Enter', code: 'Enter' })
    }
    await waitFor(() => expectIn(cancelDialog(), '最新の版を読み込んでいます…'))
    press()
    press()
    expect(calls.filter(isCancel)).toHaveLength(1)
    release()
    await waitFor(() => expectIn(cancelDialog(), '取消にしていません。この処方は、別の画面で訂正されて第2版になっています。上の内容を第2版に替えました。内容を確かめて、チェックを入れてから、もう一度［取消にする］を押してください。'))
    const d = cancelDialog()
    press()
    press()
    await settle()
    expect(calls.filter(isCancel)).toHaveLength(1)

    for (const t of ['院内処方　第2版（訂正あり。', '3錠', drugZ]) expectIn(d, t)
    for (const t of ['院外処方　第1版（確定', drugY]) expectNotIn(d, t)
    await waitFor(() => expect(textOf(focused())).toContain(squeeze('院内処方　第2版（訂正あり。')))
    expect(focused().contains(buttonIn(d, '取消にする'))).toBe(false)
    expect(versionBox().checked).toBe(false)
    expect(checks(d).filter((c) => c.checked)).toHaveLength(0)
    expect(checks(d)).toHaveLength(status === 'in_examination' ? 1 : 2)
    expectIn(d, '第2版の内容を確かめたチェックが入っていません')
    expect(radioOf(d, 'mixup').checked).toBe(true)
    expect(reasonBox(d).value).toBe(CANCEL_REASON)
    // #1077 の S2：替わった版のチェックは、区分より前（Tab の順）
    expect(versionBox().compareDocumentPosition(radioOf(d, 'mixup')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()

    fireEvent.click(versionBox())
    if (status !== 'in_examination') expect(disabled(buttonIn(d, '取消にする'))).toBe(true) // 出し直しのチェックも外れている
    for (const c of checks(d)) if (!c.checked) fireEvent.click(c)
    sendCancel(d)
    await seen('を取消にしました')
    const sent = calls.filter(isCancel)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toMatchObject({ ...ctx, versionId: 'rx-p-1-v2', cause: 'mixup', reason: CANCEL_REASON })
    expect(sent[1].body.requestId).not.toBe(sent[0].body.requestId)
    expect(w.rxs[0].cancellation?.cancelledVersionNumber).toBe(2)
  })

  it('PC-V10 (3)：間に受付が会計待ちへ進んでいたら、出し直しの注意・チェック・会計連携の注意が今の状態のものになる', async () => {
    const { release } = await replaced('in_examination', (w) => void (w.visits[0] = visit(p1, { status: 'awaiting_billing' })))
    release()
    await waitFor(() => expectIn(cancelDialog(), 'この受付は「会計待ち」で、状態を戻せないため、取消した処方をこの受付では出し直せません。'))
    const d = cancelDialog()
    expectNotIn(d, '出し直すときは、この受付で新しく処方を書きます。')
    expectIn(d, '医事職員に確かめてもらってください。')
    expect(checks(d)).toHaveLength(2)
  })

  it('PC-V10（もう一度同じ 409 の場合だけ）：替えた第2版を送ってまた version-not-latest なら、第3版に替えて空のチェックからやり直し、第3版の versionId で送るまで取消されない', async () => {
    const { w, calls, release } = await replaced('in_examination')
    release()
    await waitFor(() => expect(versionBox().checked).toBe(false))
    fireEvent.click(versionBox())
    w.rxs[0].versions.push(ver('rx-p-1', 3, { lines: [line(1, 'ZX0001', drugX, '5')] }))
    sendCancel(cancelDialog())
    const third = () => within(cancelDialog()).getByRole<HTMLInputElement>('checkbox', { name: /第3版の内容を確かめた/ })
    await waitFor(() => expect(third().checked).toBe(false))
    expectIn(cancelDialog(), '5錠')
    expect(disabled(buttonIn(cancelDialog(), '取消にする'))).toBe(true)
    expect(w.rxs[0].cancellation).toBeNull()
    fireEvent.click(third())
    sendCancel(cancelDialog())
    await seen('を取消にしました')
    const sent = calls.filter(isCancel)
    expect(sent.map((c) => c.body.versionId)).toEqual(['rx-p-1-v1', 'rx-p-1-v2', 'rx-p-1-v3'])
    expect(new Set(sent.map((c) => c.body.requestId)).size).toBe(3)
  })

  it.each(['処方の一覧', '受付1件'])('PC-V10 (5)：%sの読み直しに失敗したら窓を閉じ、要求を出さず、［読み直す］を頼む文を面の上に出す', async (which) => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    w.rxs[0].versions.push(second())
    w.hooks.push({ when: which === '受付1件' ? isEncounter(p1) : isRxList(p1), reply: () => problem(500, 'x') })
    sendCancel(d)
    await seen('取消にしていません。この処方は、別の画面で訂正されています。最新の内容を読み込めませんでした。［読み直す］を押してください。')
    await waitFor(noDialog)
    expect(focused()).not.toBe(document.body)
    expect(calls.filter(isCancel)).toHaveLength(1)
    expect(w.rxs[0].cancellation).toBeNull()
  })

  it('PC-V10（読み直したら取消になっていた場合だけ）：窓を閉じて「既に取消になっています」の文にし、中身を替えて続けさせない', async () => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    w.rxs[0].versions.push(second())
    // 409 version-not-latest を返した直後（読み直しの前）に、別の画面で取消された
    w.hooks.push({ when: isCancel, reply: (go) => { const r = go(); w.rxs[0].cancellation = cancellation({ cancelledVersionNumber: 2 }); return r } })
    sendCancel(d)
    await seen('この処方は、既に取消になっています')
    await waitFor(noDialog)
    expect(calls.filter(isCancel)).toHaveLength(1)
    expect(screenText()).not.toContain('を取消にしました')
  })
})

describe('REQ-405 #1071 取消の結果が分からない後の確かめ直し（14.10「確かめ直しの答え」。PC-V11、UI-6）', () => {
  async function unknown(w: World = world(), arrived = false) {
    w.hooks.push({ when: isCancel, reply: (go) => { if (arrived) go(); return lost() } })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCancel()
    fillCancel(d)
    sendCancel(d)
    await waitFor(() => expectIn(cancelDialog(), UNKNOWN))
    return { w, calls }
  }
  const again = () => fireEvent.click(screen.getByRole('button', { name: AGAIN }))
  const sameTwice = (calls: Call[], n = 2) => {
    const sent = calls.filter(isCancel)
    expect(sent).toHaveLength(n)
    for (const c of sent) expect(c.body).toEqual(sent[0].body)
  }

  it('分からない間は「していない」と言い切らず、区分と理由を変えられず、確かめ直しは同じ requestId・同じ本文で、届いていた取消を二重にせず完了を出す', async () => {
    const { w, calls } = await unknown(world(), true)
    const d = cancelDialog()
    for (const t of [...SENTENCES_OF_NOT_DONE, '取消にしていません']) expectNotIn(d, t)
    expect(radioOf(d, 'other').disabled).toBe(true)
    expect(reasonBox(d).disabled || reasonBox(d).readOnly).toBe(true)
    const b = buttonIn(d, AGAIN)
    fireEvent.click(b)
    fireEvent.click(b)
    await seen(`${NAMED}を取消にしました`)
    sameTwice(calls)
    expect(w.rxs[0].cancellation).not.toBeNull()
  })

  const decided: [string, () => Response, string][] = [
    ['version-not-latest', () => problem(409, 'version-not-latest', { latestVersionId: 'rx-p-1-v2', latestVersionNumber: 2 }), '別の画面で訂正されて'],
    ['open-draft-exists', () => problem(409, 'open-draft-exists', { versionNumber: 2, author: 'd-1' }), '訂正の下書きがあります。'],
    ['encounter-cancelled', () => problem(409, 'encounter-cancelled'), 'この受付は取り消されています。'],
    ['403 not-prescription-author', () => problem(403, 'not-prescription-author'), 'この処方を確定した医師だけが、訂正・取消をできます。'],
  ]
  it.each(decided)('PC-V11（確かめ直しの答え：%s）：「最初の取消も行われていませんでした。」を、その行の文の前に出す', async (code, reply, text) => {
    const { w, calls } = await unknown()
    if (code === 'version-not-latest') w.rxs[0].versions.push(ver('rx-p-1', 2))
    w.hooks.push({ when: isCancel, reply })
    again()
    await seen('最初の取消も行われていませんでした。')
    await seen(text)
    const t = screenText()
    expect(t.indexOf(squeeze('最初の取消も行われていませんでした。'))).toBeLessThan(t.lastIndexOf(squeeze(text)))
    sameTwice(calls)
    expect(t).not.toContain('を取消にしました')
  })

  it('PC-V11（確かめ直しの答え：prescription-already-cancelled）：表の文のままで、「最初の取消も行われていませんでした」を付けない', async () => {
    const { w, calls } = await unknown()
    w.rxs[0].cancellation = cancellation()
    again()
    await seen('この処方は、既に取消になっています')
    await waitFor(noDialog)
    expect(screenText()).not.toContain('最初の取消も行われていませんでした')
    sameTwice(calls)
  })

  const undecided: [string, () => Response, string | null][] = [
    ['送れない', lost, null],
    ['500', () => problem(500, 'x'), null],
    ['503', () => problem(503, 'x'), null],
    ['権限の 403', () => problem(403, 'forbidden'), 'この操作の権限がありません。'],
    ['符号のない 400（偽造リクエスト対策など、取消の判定より前の断り）', () => new Response('', { status: 400 }), null],
  ]
  it.each(undecided)('PC-V11（確かめ直しの答え：%s）：まだ分からないまま窓と入力を残し、「処方は変わっていません」「取消にできませんでした」「最初の取消も行われていませんでした」を出さず、もう一度同じ取消を確かめられる', async (_, reply, first) => {
    const { w, calls } = await unknown()
    w.hooks.push({ when: isCancel, reply })
    again()
    await seen(STILL_UNKNOWN)
    if (first !== null) await seen(first)
    await settle()
    for (const t of [...SENTENCES_OF_NOT_DONE, '取消にしていません']) expect(screenText()).not.toContain(t)
    expect(reasonBox(cancelDialog()).value).toBe(CANCEL_REASON)
    again()
    await seen(`${NAMED}を取消にしました`)
    sameTwice(calls, 3)
  })

  it.each([
    ['prescription-context-mismatch', () => problem(409, 'prescription-context-mismatch')],
    ['404', () => problem(404, 'not-found')],
    ['request-id-reused', () => problem(409, 'request-id-reused')],
  ])('PC-V11（確かめ直しの答え：%s）：送り直さず窓を閉じ、開き直して確かめるよう出し、していないとは言わない', async (_, reply) => {
    const { w, calls } = await unknown()
    w.hooks.push({ when: isCancel, reply })
    again()
    await seen('取消にできたかどうか確かめられませんでした。受付一覧から開き直して、この処方が取消になっているかを確かめてください。')
    await waitFor(noDialog)
    for (const t of [...SENTENCES_OF_NOT_DONE, '取消にしていません', 'を取消にしました']) expect(screenText()).not.toContain(t)
    sameTwice(calls)
  })

  it.each([[true], [false]])('PC-V11（確かめ直しの答え：401 だけ。ロックの画面の操作は含まない）：最初の取消が届いていた=%s：していないとも、したとも言い切らず、入り直して開いた一覧で取消かどうかが分かる', async (arrived) => {
    const { w } = await unknown(world(), arrived)
    w.hooks.push({ when: isCancel, reply: () => problem(401, 'unauthorized') })
    again()
    await waitFor(() => expect(w.hooks).toHaveLength(0))
    await settle()
    for (const t of [...SENTENCES_OF_NOT_DONE, '取消にしていません', 'を取消にしました']) expect(screenText()).not.toContain(t)
    cleanup()
    show()
    await openRx()
    if (arrived) expectIn(await card(), '取消（架空 一郎')
    else expect(disabled(buttonIn(await card(), '取消にする'))).toBe(false)
  })

  it('分からないまま窓を閉じると、面の上に確かめる道が残り、その処方の操作は押せない。そこから同じ取消を確かめられる', async () => {
    const { calls } = await unknown(world(), true)
    fireEvent.click(buttonIn(cancelDialog(), 'やめる'))
    await waitFor(noDialog)
    await seen(`${NAMED}を取消にできたかどうか、まだ確かめていません。`)
    expect(focused()).not.toBe(document.body)
    for (const name of ['訂正する', '取消にする']) {
      const b = within(panel()).queryByRole('button', { name })
      if (b !== null) expect(disabled(b)).toBe(true)
    }
    again()
    await seen('を取消にしました')
    sameTwice(calls)
  })
})

describe('REQ-405 #1071 遅れて届いた応答で、別の患者・別の受付の画面に取消の窓や中身を出さない（PU-9・PU-10。PC-V16、HZ-007）', () => {
  const two = () => world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2)] }), rx(p1b, undefined, { versions: [ver('rx-p-2', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })
  const late: [string, (c: Call) => boolean, () => Promise<void>][] = [
    ['(1) 取消の前の処方の一覧', isRxList(p1), () => pressCancel()],
    ['(2) 取消の前の受付1件', isEncounter(p1), () => pressCancel()],
    ['(3) 版の一覧', isVersions, async () => void fireEvent.click(buttonIn(await card(), '古い版を見る'))],
  ]
  const elsewhere = [
    ['同じ読みの別の患者 P1\'', false],
    ['同じ患者の別の受付', true],
  ] as const
  const cases = late.flatMap((l) => elsewhere.map((e) => [l[0], e[0], l[1], l[2], e[1]] as const))

  function after(calls: Call[], same: boolean) {
    noDialog()
    expect(calls.filter(isCancel)).toHaveLength(0)
    expect(textOf(panel())).not.toContain(squeeze(drugX))
    if (!same) for (const t of [squeeze(drugX), '0000101']) expect(screenText()).not.toContain(t)
    expect(textOf(panel())).not.toContain('古い版')
    expect(screenText()).not.toContain('取消にしていません')
  }

  it.each(cases)('PC-V16 %s が遅れて、%s を開いた後に届いても、窓も P1 の処方の中身も出ず、取消の要求も出ない', async (_, __, when, press, same) => {
    const w = two()
    if (same) {
      w.visits[1] = visit(p1, { encounterId: 'e-other', acceptedAt: '01:20' })
      w.rxs[1].encounterId = 'e-other'
    }
    const calls = serve(w)
    show()
    await openRx(p1, same ? '09:55' : undefined)
    const h = hold(when)
    w.hooks.push(h)
    await press()
    await waitFor(() => expect(w.hooks).toHaveLength(0))
    if (same) await openRx(p1, '10:20')
    else await openRx(p1b)
    await card(drugZ)
    h.release()
    await settle()
    after(calls, same)
    // 開いている受付の処方は、そのまま取消を始められる
    const d = await openCancel(drugZ)
    expectIn(d, drugZ)
    expectNotIn(d, drugX)
  })

  it.each(elsewhere)('PC-V16 (4) 取消の 409 の後の読み直しが遅れて、%s を開いた後に届いても、窓も P1 の処方の中身も出ない', async (_, same) => {
    const w = two()
    if (same) {
      w.visits[1] = visit(p1, { encounterId: 'e-other', acceptedAt: '01:20' })
      w.rxs[1].encounterId = 'e-other'
    }
    const calls = serve(w)
    show()
    await openRx(p1, same ? '09:55' : undefined)
    const d = await openCancel()
    fillCancel(d)
    w.rxs[0].versions.push(ver('rx-p-1', 3))
    const h = hold(isRxList(p1))
    w.hooks.push(h)
    sendCancel(d)
    await waitFor(() => expect(w.hooks).toHaveLength(0))
    // 読み直しの間に窓を閉じて（または画面を移って）別の患者を開く
    const close = within(cancelDialog()).queryByRole('button', { name: 'やめる' })
    if (close !== null && !disabled(close)) fireEvent.click(close)
    if (same) await openRx(p1, '10:20')
    else await openRx(p1b)
    await card(drugZ)
    h.release()
    await settle()
    after(calls.slice(calls.findIndex(isCancel) + 1), same)
    expect(calls.filter(isCancel)).toHaveLength(1)
  })

  it('PU-9・PU-10・HZ-007（種 1071 の乱数順）：P1 と P1\' の取消の前の読みを止めながら患者を行き来しても、窓が出るときは必ず開いている患者の処方で、取消の要求は人が押すまで出ない', async () => {
    let seed = 1071
    const next = (n: number) => {
      seed = (seed * 48271) % 2147483647
      return seed % n
    }
    const w = two()
    const calls = serve(w)
    show()
    let open = p1
    await openRx(open)
    const drugOf = (who: typeof p1) => (who === p1 ? drugX : drugZ)
    let held: { release: () => void }[] = []
    const log: string[] = []
    let windows = 0
    for (let i = 0; i < 30; i++) {
      const act = ['press-late-list', 'press-late-encounter', 'press', 'switch', 'release'][next(5)]
      log.push(`${act}:${open.patientId}`)
      const at = `種 1071、操作 ${log.join(' → ')}`
      if (act.startsWith('press') && screen.queryByRole('dialog') === null) {
        const b = within(await card(drugOf(open))).queryByRole('button', { name: '取消にする' })
        if (b !== null && !disabled(b)) {
          if (act !== 'press') {
            const h = hold(act === 'press-late-list' ? isRxList(open) : isEncounter(open))
            w.hooks.push(h)
            held.push(h)
          }
          fireEvent.click(b)
        }
      } else if (act === 'switch') {
        const d = screen.queryByRole('dialog')
        if (d !== null) fireEvent.click(buttonIn(d, 'やめる'))
        w.hooks.length = 0
        open = open === p1 ? p1b : p1
        await openRx(open)
      } else if (act === 'release') {
        for (const h of held) h.release()
        held = []
      }
      await settle(10)
      const d = screen.queryByRole('dialog')
      if (d !== null) {
        windows++
        const other = open === p1 ? p1b : p1
        expect(textOf(d), at).toContain(squeeze(drugOf(open)))
        expect(textOf(d), at).not.toContain(squeeze(drugOf(other)))
        expect(textOf(d), at).toContain(open.patientNumber.padStart(7, '0'))
      }
      expect(calls.filter(isCancel), at).toHaveLength(0)
    }
    expect(windows).toBeGreaterThan(3)
  }, 30000)
})
