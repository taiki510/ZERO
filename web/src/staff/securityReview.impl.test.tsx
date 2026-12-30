// #84 実装G3（安全設定の確かめ SM6）の実装者の試験。受入テスト（securityReview*.acceptance.test.tsx）にない場面だけを置く。
// はじめの組は、実装前の確かめ（PR #1518 のセキュリティ）で足すよう求められた2つの場面。部品と偽のサーバーは securityReviewKit.test.tsx。
import { describe, expect, it } from 'vitest'
import {
  applied, arata, boxes, cell, changeBehind, changedSetting, checkAll, confirmButton, confirmPath, difference, diffPath, group, hanakoPromoted, has, hasNot, idleLonger, main, noticeTexts, openReview, policyValue, posted,
  pressConfirm, pressReload, reads, rowIn, rowsOf, says, serveReview, settingValue, staffValue, unrecorded,
} from './securityReviewKit.test'
import { focusOnNotice, isDisabled, jst, kanriko, mamoru, offline, once, problem, reply, spies, squeeze, textOf } from './staffKit.test'
import { waitFor } from '@testing-library/react'

const others = 'そのほかの変更'
const who = '変えた人・日時・理由'
const notAllowed = 'この操作の権限がありません。必要なら管理者に頼んでください。'

describe('#84 実装前の確かめで足した場面（HZ-809）', () => {
  it('結果が分からず、読み直しもできなかった後の［読み直す］：前回も自分の記録でも、記録されていなければ「記録されています」と言わない。見直せば記録できる', async () => {
    const server = serveReview({ previous: { reviewedAt: jst('08:10'), reviewedBy: kanriko } })
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => offline())
    once(server, 'GET', diffPath, () => offline())
    pressConfirm()
    const cannotTell = '確かめたと記録できたか、確かめられませんでした。［読み直す］を押して確かめてください。'
    await says('エラー', cannotTell)
    // もう一度読めなくても、答えの出ていない記録のことを言い続ける
    once(server, 'GET', diffPath, () => offline())
    pressReload()
    await says('エラー', cannotTell)
    pressReload()
    await says('注意', '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていません。もう一度見て、チェックを入れてください。')
    expect([...noticeTexts('お知らせ'), ...noticeTexts('完了'), ...noticeTexts('エラー')]).toEqual([])
    hasNot(main(), '記録されています。')
    expect(server.recorded).toEqual([])
    checkAll()
    pressConfirm()
    await says('完了', '安全設定を確かめたと記録しました（08:53）。')
    expect(server.recorded).toHaveLength(1)
  })

  it.each([
    ['［読み直す］', 0],
    ['記録の後の読み直し', 1],
  ])('内容が出た後の%sが 403：前に読んだ職員の氏名・変更の理由を画面に残さず、セッションを問い直し、記録も押せない', async (_, recorded) => {
    const server = serveReview()
    await openReview()
    has(main(), '架空 新太', '2027年1月に着任する非常勤の医師', '診察中にロックがかかるため')
    checkAll()
    once(server, 'GET', diffPath, () => problem(403, 'forbidden'))
    if (recorded === 0) pressReload()
    else pressConfirm()
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalled())
    await waitFor(() => expect(reads(server)).toBe(2))
    await waitFor(() => hasNot(main(), '架空 新太'))
    hasNot(main(), 'dr-arata', '架空 三郎', '2027年1月に着任する非常勤の医師', '診察中にロックがかかるため', '架空 守')
    if (recorded === 0) await says('エラー', notAllowed)
    expect(boxes()).toEqual([])
    expect(isDisabled(confirmButton())).toBe(true)
    expect(server.recorded).toHaveLength(recorded)
  })

  it('記録を送って 403：前に読んだ内容を残さない', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => problem(403, 'forbidden'))
    pressConfirm()
    await says('エラー', notAllowed)
    hasNot(main(), '架空 新太', '診察中にロックがかかるため')
  })
})

describe('#84 記録の結果の続き（画面の設計6節）', () => {
  it('409 の後に読み直せず、［読み直す］で読めた：見ていた内容と違う行に印を付け、まだ記録していないことを言う', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    changeBehind(server, (d) => [...d, hanakoPromoted()])
    once(server, 'GET', diffPath, () => reply({ status: 503 }, 503))
    pressConfirm()
    await waitFor(() => expect(noticeTexts('エラー')).toHaveLength(1))
    pressReload()
    await says('注意', '読んだ後に、設定か職員が変わりました。まだ記録していません。変わったところを見て、もう一度チェックを入れてください。')
    await focusOnNotice('まだ記録していません')
    has(rowIn('医師の職種を付けた・外した', 'ns-hanako'), '読んだ後に変わった')
    hasNot(rowIn('医師の職種を付けた・外した', 'dr-arata'), '読んだ後に変わった')
    // 次の［読み直す］では、印も知らせも消える（もう、読んだ内容との違いではない）
    pressReload()
    await waitFor(() => expect(boxes()).toHaveLength(3))
    hasNot(main(), '読んだ後に変わった', 'まだ記録していません')
  })

  it('ほかの断り（400）の後は、チェックを外す。知らせは次の［読み直す］で消える', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => reply({ title: '', status: 400, errors: {} }, 400))
    pressConfirm()
    await says('エラー', '記録できませんでした。［読み直す］を押して、もう一度確かめてください。')
    expect(boxes().map((b) => b.checked)).toEqual([false, false, false])
    expect(isDisabled(confirmButton())).toBe(true)
    pressReload()
    await waitFor(() => expect(boxes()).toHaveLength(3))
    expect(noticeTexts('エラー')).toEqual([])
    expect(posted(server)).toHaveLength(1)
  })
})

describe('#84 画面の設計に行がなかった組み合わせで、事実と違うことを書かない', () => {
  const doubtful = 'この項目には、記録が合わないところがあります。ここに出ている人が変えたとは限りません。上の「変更の記録がない差」を見てください。'
  const change = applied(kanriko, mamoru, jst('09:06'), '架空の理由')

  it('承認された申請と合わない変更が「そのほかの変更」にも並ぶ：そこに出る人を、変えた人と言い切らない。ほかの項目には付けない', async () => {
    const key = 'staff.prescription_print_roles'
    const both = { settingKey: key, before: settingValue(null), after: settingValue(['nurse']), changes: [change] }
    serveReview({ differences: [unrecorded('request_mismatch', both), difference('changed', both), idleLonger()] })
    await openReview()
    expect(cell(rowIn(others, '処方箋の印刷を許す職種'), who)).toBe(squeeze(`2026/12/26 09:06　申請：架空 管理子（kanriko）、承認：架空 守（mamoru）　理由：架空の理由${doubtful}`))
    hasNot(rowIn(others, '操作がないときに'), doubtful)
  })

  it('運用者の操作（ロックの解除など）の記録の食い違いは、その職員の職種の変更を疑わせない', async () => {
    serveReview({ differences: [unrecorded('audit_mismatch', { staff: arata }, 'no_record'), difference('physician', { staff: arata, before: staffValue(['nurse']), after: staffValue(['physician']), changes: [change] })] })
    await openReview()
    hasNot(rowIn('医師の職種を付けた・外した', 'dr-arata'), doubtful)
  })

  it('値が違うのに画面の文が同じになる差は、届いた値も添える（「同じ」と読ませない）', async () => {
    const hours = { start: '08:30', end: '19:00', timeZone: 'Asia/Tokyo' }
    serveReview({ differences: [changedSetting('audit.screening.after_hours', hours, { ...hours, timeZone: 'UTC' })] })
    await openReview()
    const row = rowIn(others, '業務時間外')
    for (const [column, zone] of [['前回', 'Asia/Tokyo'], ['今', 'UTC']] as const) expect(cell(row, column)).toBe(squeeze(`業務時間 08:30〜19:00（届いた値：${JSON.stringify({ ...hours, timeZone: zone })}）`))
    hasNot(row, '前回と同じ値')
  })

  it('同じ人が行える決まりが前回のまま：「間に変更があった」とも「変えた人は分かりません」とも書かない。間に変えて戻していれば、そのことと変えた人を出す', async () => {
    const policy = (changes: Parameters<typeof difference>[1] & object = {}) => difference('self_approval', { before: policyValue(true), after: policyValue(true), ...changes })
    const server = serveReview({ differences: [policy()] })
    await openReview()
    const row = () => rowsOf('申請と承認')[0]!
    expect([cell(row(), '今'), cell(row(), who)]).toEqual([squeeze('同じ人が行える 前回と同じ値 同じ人が行える間は、確かめた後も出ます。'), '前回から変わっていません。'])
    server.review.differences = [policy({ changes: [change] })]
    pressReload()
    await waitFor(() => has(row(), '間に変更か保存し直しがあったか', '架空 守（mamoru）'))
  })

  it('読めない設定が前回と同じ値：「間に変更があった」と書かず、読めないことだけを言う', async () => {
    serveReview({ differences: [difference('invalid', { settingKey: 'auth.lockout_duration', before: settingValue(15), after: settingValue(15) })] })
    await openReview()
    has(group('読めない設定'), '15分', '保存された値を読めないため')
    hasNot(group('読めない設定'), '間に変更か保存し直しがあったか', '職員が変えたか、ZERO の更新で変わりました')
  })

  it('一度も確かめていないとき、変えた人の届かない設定に「ZERO の更新で変わりました」と書かない（前回がないので、変わったかは分からない）', async () => {
    serveReview({ previous: null, unchanged: [], differences: [difference('added', { settingKey: 'auth.lockout_duration', after: settingValue(15) })] })
    await openReview()
    expect(cell(rowIn('今の設定', 'ロックが続く時間'), who)).toBe('変えた人は、この画面では分かりません。')
  })

  it('「変更の記録がない差」では、承認した人のいない記録の人を「変えた人」と言い切らない（申請した人・確かめた人・偽の記録の人のことがある）', async () => {
    serveReview({ differences: [unrecorded('audit_mismatch', { changes: [applied(mamoru, null, jst('10:20', '2026-06-01'), null)] }, 'no_record')] })
    await openReview()
    expect(cell(rowsOf('変更の記録がない差')[0]!, '記録にある人・日時・理由')).toBe(squeeze('2026/06/01 10:20　記録にある人：架空 守（mamoru）'))
  })

  it.each<[string, unknown, string]>([
    ['下だけ', { rangeLow: 35, rangeHigh: null }, '35 ℃ 以上、使う'],
    ['上だけ', { rangeLow: null, rangeHigh: 42.5 }, '42.5 ℃ 以下、使う'],
  ])('測定の範囲が片方だけ（%s）', async (_, range, text) => {
    const item = { name: '体温', unit: 'Cel', rangeLow: 34, rangeHigh: 43, active: true }
    serveReview({ differences: [changedSetting('records.measurement_item.i-temp', item, { ...item, ...(range as object) })] })
    await openReview()
    expect(cell(rowIn(others, '体温'), '今')).toBe(squeeze(text))
  })

  it('書かれた理由の改行と、見出しの前回の人の利用者ID を出す', async () => {
    serveReview({ differences: [changedSetting('auth.idle_lock_after', 10, 15, [applied(kanriko, null, jst('08:01'), '一行目\n二行目')])] })
    await openReview()
    expect(textOf(main())).toContain(squeeze('前回：2026/06/01 10:20 架空 守（mamoru）'))
    expect(rowsOf(others)[0]!.textContent).toContain('一行目\n二行目')
  })
})
