// #84 実装G3 の実装前の受入テスト（qa）。安全設定の確かめ（SM6）の、まとまりへの分け方と、文・値の書き方。
// 期待する文は #84 の【画面の設計】実装G3 のコメント（「設計○節」）から、符号と値の形はサーバーの定数（SecurityHistory.cs・SecurityReviews.cs と、各モジュールの設定の一覧）から写した。
// 記録・409・読み直しは securityReview.acceptance.test.tsx。
import { cleanup, fireEvent, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  applied, arata, arataJoined, boxes, boxOf, calm, cell, changedSetting, checkAll, columns, difference, group, has, hasGroup, hasNot, idleLonger, lockoutTampered, main, openReview, policyValue, posted, pressConfirm, rowIn, rowsOf, saburo,
  sakae, says, serveReview, settingValue, shownGroups, staffValue, unrecorded, type Difference, type GroupName,
} from './securityReviewKit.test'
import { jst, kanriko, mamoru, squeeze, textOf } from './staffKit.test'

const tampered: GroupName = '変更の記録がない差'
const others: GroupName = 'そのほかの変更'
const who = '変えた人・日時・理由'
const unknownWho = '変えた人は、この画面では分かりません。職員が変えたか、ZERO の更新で変わりました。'
const only = async (...differences: Difference[]) => {
  cleanup()
  const server = serveReview({ differences })
  await openReview()
  return server
}
/** まとまりの中の、ただ1つの行。 */
const single = (name: GroupName) => {
  const rows = rowsOf(name)
  expect(rows.map(textOf), `「${name}」の行`).toHaveLength(1)
  return rows[0]!
}

describe('#84 まとまりへの分け方（設計1節の表の1行ずつ）', () => {
  it('category だけでなく項目も見て分け、決まった順に出す。まとまりの中は応答の順', async () => {
    await only(
      difference('invalid', { settingKey: 'billing_link.send_trigger', after: settingValue('staff_operation') }),
      unrecorded('current_mismatch', { before: policyValue(false), after: policyValue(true) }),
      difference('self_approval', { before: policyValue(false), after: policyValue(true) }),
      arataJoined(),
      difference('changed', { staff: sakae, before: staffValue(['dietitian']), after: staffValue(['clerk']) }),
      idleLonger(),
      difference('added', { settingKey: 'orders.lab_review.highlight_after_days', after: settingValue(7) }),
      difference('removed', { settingKey: 'orders.next_visit_guide.overdue_after_days', before: settingValue(30) }),
      difference('mystery_kind', { settingKey: 'billing_link.terminal_busy_resend_max', before: settingValue(3), after: settingValue(5) }),
    )
    expect(shownGroups()).toEqual(['読めない設定（1件）', '変更の記録がない差（1件）', '申請と承認（1件）', '医師の職種を付けた・外した（1件）', 'そのほかの変更（5件）', '変わっていない設定と職員（設定3件、職員2人）'])
    expect(boxes()).toHaveLength(5)
    has(main(), '上の5つのまとまりにチェックを入れると、押せます。')
    const texts = rowsOf(others).map(textOf)
    const order = ['nt-sakae', '操作がないときに', '未確認の検査結果', '次回の目安を「過ぎた」', '自動で送り直す回数'].map((p) => texts.findIndex((t) => t.includes(squeeze(p))))
    expect(order).toEqual([0, 1, 2, 3, 4])
    has(rowIn(others, '自動で送り直す回数'), '不明な種類（mystery_kind）', '5回')
  })

  it('兼務を「別の人が行う」に戻した変更は changed で届くが、「申請と承認」に出す。上の注意は出さない', async () => {
    await only(difference('changed', { before: policyValue(true), after: policyValue(false), changes: [applied(kanriko, mamoru, jst('09:00', '2026-11-02'), '管理者が2人になった')] }))
    const row = single('申請と承認')
    expect(cell(row, '項目')).toBe('申請と承認の決まり')
    expect([cell(row, '前回'), cell(row, '今')]).toEqual(['同じ人が行える', '別の人が行う'])
    expect(hasGroup(others)).toBe(false)
    hasNot(main(), '今は、申請と承認を同じ人が行えます。')
  })

  it('職員と設定の値が無い知らない種類でも、隠さず、記録は止めない', async () => {
    const server = await only(difference('mystery_kind'))
    has(single(others), '不明な種類（mystery_kind）')
    checkAll()
    pressConfirm()
    await says('完了', '安全設定を確かめたと記録しました（08:53）。')
    expect(posted(server)).toHaveLength(1)
  })
})

describe('#84 一度も確かめていないとき（設計1.1節。previous が null）', () => {
  it('今の値の全部を「今の設定」「今の職員」で出す。「前回」の列がなく、医師を付けたとも、ZERO の更新で増えたとも書かない', async () => {
    cleanup()
    serveReview({
      previous: null, unchanged: [],
      differences: [
        lockoutTampered(), difference('self_approval', { after: policyValue(true) }), difference('added', { settingKey: 'auth.lockout_duration', after: settingValue(15) }),
        difference('added', { settingKey: 'billing_link.reconciliation_schedule', after: settingValue(false) }), difference('added', { staff: arata, after: staffValue(['physician']) }),
        difference('added', { staff: mamoru, after: staffValue(['clerk', 'admin']) }), difference('added', { staff: saburo, after: staffValue(['physician'], 'disabled') }),
      ],
    })
    await openReview()
    has(main(), '前回：まだありません', 'まだ一度も確かめていないので、今の設定と職員を全部出しています。')
    expect(shownGroups()).toEqual(['変更の記録がない差（1件）', '申請と承認（1件）', '今の設定（2件）', '今の職員（3人）'])
    for (const name of ['申請と承認', '今の設定', '今の職員'] as const) expect(columns(name)).not.toContain('前回')
    has(rowIn('今の設定', 'ロックが続く時間'), '15分')
    has(rowIn('今の職員', 'dr-arata'), '架空 新太', '医師（有効）')
    has(rowIn('今の職員', 'dr-saburo'), '医師（無効）')
    hasNot(main(), 'まだなかった', 'まだいなかった', 'ZERO の更新で増えた設定か', '付いた：医師')
    expect(boxes()).toHaveLength(4)
  })

  it('承認の決まりが「別の人が行う」（added）でも、「申請と承認」に出す', async () => {
    cleanup()
    serveReview({ previous: null, unchanged: [], differences: [difference('added', { after: policyValue(false) })] })
    await openReview()
    has(single('申請と承認'), '申請と承認の決まり', '別の人が行う')
    expect(hasGroup('今の設定')).toBe(false)
  })
})

describe('#84 読めない設定（設計2節）', () => {
  it.each([
    ['今の値がある', settingValue(5), '保存された値を読めないため、「今」の値で動いています。ZERO を動かしている運用者に伝えてください。', '決まった値を使っています'],
    ['値を出せない', null, 'この項目の値を出せません（ZERO の中の誤り）。ZERO を動かしている運用者に伝えてください。', '「今」の値で動いています'],
  ])('%s', async (_, after, text, not) => {
    await only(difference('invalid', { settingKey: 'auth.lockout_failure_count', after }))
    has(group('読めない設定'), '直るまで、確かめた後も出ます。', 'ロックまでの失敗の回数', text)
    hasNot(group('読めない設定'), not)
  })
})

describe('#84 変更の記録がない差（設計3節）', () => {
  it('列は「項目・値・分かっていること・記録にある人・日時・理由」。「前回」とは書かない（応答の before は、前回確かめた値ではない）', async () => {
    await only(lockoutTampered())
    expect(columns(tampered)).toEqual(['項目', '値', '分かっていること', '記録にある人・日時・理由'])
    expect(cell(single(tampered), '項目')).toBe('ロックまでの失敗の回数')
  })

  const key = 'auth.lockout_failure_count'
  const five = settingValue(5)
  const ten = settingValue(10)
  const setting = { settingKey: key, before: five, after: ten }
  const cases: [string, Difference, string, string, string][] = [
    ['current_mismatch', unrecorded('current_mismatch', setting), 'ロックまでの失敗の回数', '最後の記録：5回今：10回', '変えた記録がありません。今の値が、最後の記録と違います。'],
    ['current_mismatch（値は同じ）', unrecorded('current_mismatch', { ...setting, after: five }), 'ロックまでの失敗の回数', '最後の記録：5回今：5回', '値は最後の記録と同じですが、変えた回数が記録と合いません。'],
    ['current_mismatch（最後の記録では、だれにも許していない）', unrecorded('current_mismatch', { settingKey: 'staff.prescription_print_roles', before: settingValue(null), after: settingValue(['nurse']) }), '処方箋の印刷を許す職種', '最後の記録：なし今：看護師', '変えた記録がありません。今の値が、最後の記録と違います。'],
    ['current_mismatch（兼務）', unrecorded('current_mismatch', { before: policyValue(false), after: policyValue(true) }), '申請と承認の決まり', '最後の記録：別の人が行う今：同じ人が行える', '変えた記録がありません。今の値が、最後の記録と違います。'],
    ['audit_mismatch・no_record', unrecorded('audit_mismatch', setting, 'no_record'), 'ロックまでの失敗の回数', '5回→10回', '変更か申請の内容は残っていますが、だれが操作したかの記録がありません。'],
    ['audit_mismatch・no_record（確かめた記録）', unrecorded('audit_mismatch', {}, 'no_record'), '安全設定を確かめた記録', '―', '確かめた記録は残っていますが、だれが操作したかの記録がありません。'],
    ['audit_mismatch・no_record（運用者の操作）', unrecorded('audit_mismatch', { staff: arata }, 'no_record'), '架空新太dr-arata運用者の操作（ロックの解除か、管理者の復旧）', '―', '運用者の操作の内容は残っていますが、だれが操作したかの記録がありません。'],
    ['audit_mismatch・actor_mismatch', unrecorded('audit_mismatch', { ...setting, before: null }, 'actor_mismatch'), 'ロックまでの失敗の回数', '10回', '操作した人が、操作の記録と違います。右に出ている人が行ったとは限りません。'],
    ['audit_mismatch・unexpected_record', unrecorded('audit_mismatch', { staff: arata }, 'unexpected_record'), '架空新太dr-arata運用者の操作（ロックの解除か、管理者の復旧）', '―', '操作の記録には、ふだん使う接続元を認めたとありますが、運用者の操作の内容には残っていません。'],
    ['missing_row（項目が分かる）', unrecorded('missing_row', { ...setting, after: null }), 'ロックまでの失敗の回数', '5回', '申請・承認の決定・変更のどれかの記録が、なくなっています。'],
    ['missing_row（項目が分からない）', unrecorded('missing_row'), '対象の分からない変更', '―', '操作の記録はありますが、変更の内容がなくなっています。だれの、どの設定の変更かは分かりません。'],
    ['request_mismatch', unrecorded('request_mismatch', setting), 'ロックまでの失敗の回数', '5回→10回', '承認された申請と、変更の中身が合いません。右に出ている人が申請・承認した変更とは限りません。'],
    ['知らない理由', unrecorded('new_reason', setting), 'ロックまでの失敗の回数', '5回→10回', '記録が合いません（new_reason）。'],
    ['audit_mismatch・知らない細目', unrecorded('audit_mismatch', setting, 'new_detail'), 'ロックまでの失敗の回数', '5回→10回', '記録が合いません（new_detail）。'],
    ['audit_mismatch・細目なし', unrecorded('audit_mismatch', setting), 'ロックまでの失敗の回数', '5回→10回', '記録が合いません（audit_mismatch）。'],
  ]
  it.each(cases)('%s：項目・値・分かっていることの文の全体', async (_, d, item, value, text) => {
    await only(d)
    const row = single(tampered)
    expect(cell(row, '項目').replace(/[（）](?=dr-arata|運用者)|(?<=dr-arata)）/g, '')).toBe(squeeze(item))
    expect(cell(row, '値')).toBe(value)
    expect(cell(row, '分かっていること')).toBe(squeeze(text))
    hasNot(main(), '監査')
  })

  it('記録にある人は、氏名と利用者ID・日時・理由を出す', async () => {
    await only(unrecorded('audit_mismatch', { ...setting, changes: [applied(kanriko, mamoru, jst('09:06', '2026-11-02'), '架空の理由')] }, 'actor_mismatch'))
    has(single(tampered), '2026/11/02 09:06', '架空 管理子（kanriko）', '架空 守（mamoru）', '架空の理由')
  })

  const scope = 'ほかの設定（会計連携、継続管理など）は、変更の記録とは照らしていません。'
  it('0件：照らした範囲だけを「ありません」と言う。チェックは要らない。1件以上あるときも、照らしていない設定があると言う', async () => {
    await only(idleLonger())
    has(main(), `職員・申請・ログインの設定・職種に許す操作に、変更の記録がない差はありません。${scope}`)
    hasNot(main(), 'ZERO の画面を通らずに変わった跡です。')
    expect(boxes()).toHaveLength(1)
    await only(lockoutTampered())
    has(group(tampered), scope)
    hasNot(main(), '変更の記録がない差はありません')
  })
})

describe('#84 変えた人・日時・理由（設計4節）', () => {
  const changed = (...changes: Parameters<typeof changedSetting>[3] & object) => changedSetting('auth.idle_lock_after', 10, 15, changes)
  const at = jst('09:06')
  it.each([
    ['違う人が承認した', applied(kanriko, mamoru, at, '理由の文'), '2026/12/26 09:06　申請：架空 管理子（kanriko）、承認：架空 守（mamoru）　理由：理由の文'],
    ['同じ人が承認した', applied(kanriko, kanriko, at, '理由の文'), '2026/12/26 09:06　申請と承認：架空 管理子（kanriko）　理由：理由の文'],
    ['承認の要らない変更', applied(kanriko, null, at, '理由の文'), '2026/12/26 09:06　変えた人：架空 管理子（kanriko）　理由：理由の文'],
    ['運用者のコマンド', applied(null, null, at, '理由の文'), '2026/12/26 09:06　変えた人：ZERO を動かしている運用者　理由：理由の文'],
    ['理由がない', applied(kanriko, null, at, null), '2026/12/26 09:06　変えた人：架空 管理子（kanriko）'],
  ])('%s：文の全体', async (_, change, text) => {
    await only(changed(change))
    expect(cell(single(others), who)).toBe(squeeze(text))
  })

  it('変更が3つあれば、届いた順に全部出す。理由は切らず、改行も残す', async () => {
    const long = `一行目\n${'長い理由。'.repeat(98)}終わり`
    await only(changed(applied(kanriko, null, jst('08:01'), '一つ目'), applied(mamoru, null, jst('08:02'), long), applied(null, null, jst('08:03'), '三つ目')))
    const row = single(others)
    const text = cell(row, who)
    const places = ['08:01', '一つ目', '08:02', '一行目', '終わり', '08:03', '三つ目'].map((p) => text.indexOf(p))
    expect(places).toEqual([...places].sort((a, b) => a - b))
    expect(places).not.toContain(-1)
    expect(row.textContent).toContain(long)
  })

  it('測定の項目は「範囲か「使う・使わない」の最後の変更」とだけ言う（名前や表示の順の変更は分からない）', async () => {
    const temperature = { name: '体温', unit: 'Cel', rangeLow: 35, rangeHigh: 42, active: true }
    await only(changedSetting('records.measurement_item.i-temp', { ...temperature, rangeLow: 34 }, temperature, [applied(mamoru, null, jst('12:10', '2026-11-02'), null)]))
    expect(cell(single(others), who)).toBe(squeeze('範囲か「使う・使わない」の最後の変更：2026/11/02 12:10　架空 守（mamoru）'))
  })

  it('変えた人が分からない差を、だれも変えていないと読ませない：会計連携の設定・記録のない差にもある設定・増えた設定', async () => {
    await only(changedSetting('billing_link.terminal_busy_resend_max', 3, 0))
    expect(cell(single(others), who)).toBe(squeeze(unknownWho))
    // DB を直に変えて写しとも違うと、サーバーは unrecorded と、changes が空の changed の両方を返す
    await only(lockoutTampered(), changedSetting('auth.lockout_failure_count', 5, 10), changedSetting('billing_link.terminal_busy_resend_max', 3, 0))
    expect(cell(rowIn(others, 'ロックまでの失敗の回数'), who)).toBe(squeeze('変えた記録がありません。上の「変更の記録がない差」を見てください。'))
    expect(cell(rowIn(others, '自動で送り直す回数'), who)).toBe(squeeze(unknownWho))
    await only(difference('added', { settingKey: 'orders.lab_review.highlight_after_days', after: settingValue(7) }))
    expect(cell(single(others), who)).toBe(squeeze('ZERO の更新で増えた設定か、新しく足した項目です。'))
  })

  it('記録のない差にもあるかは、設定だけでなく職員でも、同じ職員かで見分ける', async () => {
    const promoted = (staff: typeof arata) => difference('physician', { staff, before: staffValue(['nurse']), after: staffValue(['physician']) })
    await only(unrecorded('current_mismatch', { staff: arata, before: staffValue(['nurse']), after: staffValue(['physician']) }), promoted(arata), promoted(saburo))
    expect(cell(rowIn('医師の職種を付けた・外した', 'dr-arata'), who)).toBe(squeeze('変えた記録がありません。上の「変更の記録がない差」を見てください。'))
    expect(cell(rowIn('医師の職種を付けた・外した', 'dr-saburo'), who)).toBe(squeeze(unknownWho))
  })
})

describe('#84 前回と今の書き方（設計4節）', () => {
  it('列は「項目・前回・今・変えた人・日時・理由」。前回と同じ値の差は「前回と同じ値」と、行が出ている理由を言う', async () => {
    await only(changedSetting('auth.idle_lock_after', 10, 10, [applied(kanriko, null, jst('08:10'), '架空の理由')]))
    expect(columns(others)).toEqual(['項目', '前回', '今', who])
    const row = single(others)
    expect(cell(row, '前回')).toBe('10分')
    expect(cell(row, '今')).toBe(squeeze('10分 前回と同じ値 間に変更か保存し直しがあったか、ZERO の更新で扱いが変わりました。'))
  })

  it('値が違う差には「前回と同じ値」と書かない。並び（オブジェクトのキー）の順だけが違うものは同じ値', async () => {
    await only(idleLonger(), changedSetting('audit.screening.bulk_view', { patients: 20, minutes: 10 }, { minutes: 10, patients: 20 }))
    hasNot(rowIn(others, '操作がないときに'), '前回と同じ値')
    has(rowIn(others, '短い時間に'), '前回と同じ値')
  })

  it('片側がない：まだなかった・使われなくなった・まだいなかった', async () => {
    await only(
      difference('added', { settingKey: 'orders.lab_review.highlight_after_days', after: settingValue(7) }), difference('removed', { settingKey: 'orders.next_visit_guide.overdue_after_days', before: settingValue(30) }),
      difference('added', { staff: sakae, after: staffValue(['dietitian']) }),
    )
    const added = rowIn(others, '未確認の検査結果')
    expect([cell(added, '前回'), cell(added, '今')]).toEqual(['まだなかった', '7日'])
    const removed = rowIn(others, '次回の目安を')
    expect([cell(removed, '前回'), cell(removed, '今')]).toEqual(['30日', '使われなくなった'])
    expect(cell(rowIn(others, 'nt-sakae'), '前回')).toBe('まだいなかった')
  })

  it('職員は「医師・管理者（有効）」の形で、変わったところを添える：付いた・外れた・無効になった', async () => {
    await only(
      difference('physician', { staff: arata, before: staffValue(['nurse', 'admin']), after: staffValue(['physician', 'admin']) }),
      difference('physician', { staff: saburo, before: staffValue(['physician']), after: staffValue(['physician'], 'disabled') }),
    )
    const name: GroupName = '医師の職種を付けた・外した'
    const promoted = rowIn(name, 'dr-arata')
    has(promoted, '架空 新太')
    expect(cell(promoted, '前回')).toBe('看護師・管理者（有効）')
    for (const part of ['医師・管理者（有効）', '付いた：医師', '外れた：看護師']) expect(cell(promoted, '今')).toContain(part)
    expect(cell(promoted, '今')).not.toMatch(/(付いた|外れた)：管理者|無効になった/)
    const left = rowIn(name, 'dr-saburo')
    expect(cell(left, '前回')).toBe('医師（有効）')
    for (const part of ['医師（無効）', '無効になった']) expect(cell(left, '今')).toContain(part)
    expect(cell(left, '今')).not.toMatch(/付いた|外れた/)
  })
})

describe('#84 設定の名前と値（設計5節の表の1行ずつ。設定のキーをそのまま出さない）', () => {
  const temperature = { name: '体温', unit: 'Cel', rangeLow: 35, rangeHigh: 42, active: true }
  const labels = { accepted: '受付済み', pre_examined: '予診済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }
  /** キー、名前、前の値とその書き方、今の値とその書き方。 */
  const rows: [string, string, [unknown, string], [unknown, string]][] = [
    ['auth.lockout_failure_count', 'ロックまでの失敗の回数', [5, '5回'], [10, '10回']],
    ['auth.lockout_duration', 'ロックが続く時間', [15, '15分'], [30, '30分']],
    ['auth.idle_lock_after', '操作がないときに画面をロックするまでの時間', [10, '10分'], [15, '15分']],
    ['staff.patient_registration_roles', '患者の登録・基本情報の訂正を許す職種', [null, 'なし'], [['nurse'], '看護師']],
    ['staff.delegated_entry.record', '代行入力（記録）を許す職種', [[], 'なし'], [['clerk'], '医事職員']],
    ['staff.delegated_entry.prescription', '代行入力（処方）を許す職種', [['nurse'], '看護師'], [['clerk'], '医事職員']],
    ['staff.delegated_entry.lab_order', '代行入力（検査）を許す職種', [['nurse'], '看護師'], [null, 'なし']],
    ['staff.delegated_entry.procedure', '代行入力（処置）を許す職種', [['clerk'], '医事職員'], [['nurse'], '看護師']],
    ['staff.prescription_print_roles', '処方箋の印刷を許す職種', [null, 'なし'], [['nurse'], '看護師']],
    ['audit.access_reason_required', '受付のない患者を開くときに理由を選ばせる', [true, '選ばせる'], [false, '選ばせない']],
    ['audit.screening.after_hours', '業務時間外の閲覧を拾う条件', [{ start: '08:30', end: '19:00', timeZone: 'Asia/Tokyo' }, '業務時間 08:30〜19:00'], [null, '使わない']],
    ['audit.screening.bulk_view', '短い時間に多くの患者を開いた閲覧を拾う条件', [null, '使わない'], [{ patients: 20, minutes: 10 }, '10分の間に20人以上']],
    ['billing_link.receipt_visit_owner', 'レセコンの受付の持ち主', [
      'zero', 'ZERO で受付を作り、来院を ZERO からレセコンへ送る'], ['receipt_system', 'レセコンの受付画面で受付を作り、ZERO の受付を結び付ける']],
    ['billing_link.send_trigger', '会計へ送るきっかけ', ['staff_operation', '医事職員の操作で送る'], ['on_physician_finalize', '医師の確定と同時に送る']],
    ['billing_link.terminal_busy_resend_max', 'レセコンが他端末で使用中のときに、自動で送り直す回数', [3, '3回'], [0, '0回（自動で送り直さない）']],
    ['billing_link.terminal_busy_resend_interval', 'レセコンが他端末で使用中のときに、自動で送り直すまでの間隔', [60, '60秒'], [120, '120秒']],
    ['billing_link.reconciliation_schedule', '会計連携の照合を、決まった時刻に行う', [true, '行う'], [false, '行わない']],
    ['billing_link.reconciliation_time', '会計連携の照合の時刻', [1140, '19:00'], [545, '09:05']],
    ['billing_link.settle_on_invoice_found', 'レセコンに伝票が見つかったら、自動で会計済みにする', [false, 'しない'], [true, 'する']],
    ['care.extraction.overdue_days', '予約の日を過ぎた患者を拾う日数', [14, '14日'], [null, '使わない']],
    ['care.extraction.since_last_visit_days', '最終受診からの日数で患者を拾う日数', [null, '使わない'], [90, '90日']],
    ['care.extraction.lab_overdue_days', '検査の結果がない指示を拾う日数', [14, '14日'], [21, '21日']],
    ['care.extraction.next_visit_overdue_days', '次回の目安を過ぎた患者を拾う日数', [14, '14日'], [21, '21日']],
    ['care.extraction.repick_after_close_days', '対応済みにした後の拾い直しの日数', [14, '14日'], [21, '21日']],
    ['care.extraction.early_window_days', '予定より早い受診を数える日数', [7, '7日'], [14, '14日']],
    ['care.visit_classes', '受診に数える区分', [['AMB'], '外来'], [['AMB', 'HH', 'VR'], '外来・訪問・電話']],
    ['orders.lab_review.highlight_after_days', '未確認の検査結果を目立たせるまでの日数', [7, '7日'], [null, '使わない']],
    ['orders.next_visit_guide.overdue_after_days', '次回の目安を「過ぎた」と示すまでの日数', [30, '30日'], [null, '使わない']],
    ['orders.prescription_slip.signature_mode', '処方箋の医師の氏名の刷り方', ['seal', '押印の枠を刷る'], ['signature', '手書きの署名の場所を空ける']],
    ['documents.care_plan.review_highlight_after_months', '療養計画書の見直しを目立たせるまでの月数', [6, '6か月'], [null, '使わない']],
    ['reception.status_labels', '受付の状態の名前', [labels, '標準の名前'], [{ ...labels, examination_finished: '診察済み' }, '診察終了 → 診察済み']],
    ['records.measurement_item.i-temp', '測定の項目「体温」の範囲', [{ ...temperature, rangeLow: null, rangeHigh: null }, '範囲なし、使う'], [{ ...temperature, active: false }, '35〜42 ℃、使わない']],
  ]
  // 測定の範囲は、応答では小数点以下の桁を持たない数で届く（35.0 は 35 になる）ので、「35」「35.0」のどちらでもよい。
  // 受診の区分は、応答の順（符号の順）でも、設計の表の順（外来・電話・訪問）でもよい。
  const shown = (t: string) => t.replace(/(\d)\.0(?=[〜℃])/g, '$1').replace('外来・電話・訪問', '外来・訪問・電話')
  it.each(rows)('%s：%s', async (key, name, [before, beforeText], [after, afterText]) => {
    await only(changedSetting(key, before, after))
    const row = single(others)
    const item = cell(row, '項目')
    // 「同、送り直すまでの間隔」（設計の表）は、1行だけ読んでも何の間隔か分かる言い方ならよい
    if (key.endsWith('resend_interval')) expect(item).toMatch(/送り直すまでの間隔$/)
    else expect(item).toBe(squeeze(name))
    expect([cell(row, '前回'), cell(row, '今')].map(shown)).toEqual([squeeze(beforeText), squeeze(afterText)])
    hasNot(main(), key, '不明な設定')
  })

  it('受付の状態の名前が null なら「標準の名前」。測定の項目は、名前だけが変わったら、前後の名前を出す', async () => {
    await only(changedSetting('reception.status_labels', { ...labels, accepted: '受付ずみ' }, null), changedSetting('records.measurement_item.i-temp', temperature, { ...temperature, name: '腋窩体温' }))
    const status = rowIn(others, '受付の状態の名前')
    expect([cell(status, '前回'), cell(status, '今')]).toEqual(['受付済み→受付ずみ', '標準の名前'])
    has(rowIn(others, '測定の項目「腋窩体温」の範囲'), '名前：体温 → 腋窩体温')
  })

  it('使われなくなった測定の項目も、前の名前で出す（ID を出さない）', async () => {
    await only(difference('removed', { settingKey: 'records.measurement_item.i-temp', before: settingValue(temperature) }))
    expect(cell(single(others), '項目')).toBe('測定の項目「体温」の範囲')
  })

  it('知らない設定は「不明な設定（キー）」と届いた値のままの文字。記録は止めない', async () => {
    const server = await only(changedSetting('new.module.limit', 3, { mode: 'strict', max: 12 }))
    const row = single(others)
    expect(cell(row, '項目')).toBe('不明な設定（new.module.limit）')
    expect(cell(row, '前回')).toBe('3')
    for (const part of ['mode', 'strict', 'max', '12']) expect(cell(row, '今')).toContain(part)
    fireEvent.click(boxOf(others))
    pressConfirm()
    await says('完了', '安全設定を確かめたと記録しました（08:53）。')
    expect(posted(server)).toHaveLength(1)
  })

  const odd: [string, unknown, string[]][] = [
    ['auth.lockout_duration', 'PT15M', ['PT15M']], ['staff.delegated_entry.record', 'everyone', ['everyone']], ['staff.prescription_print_roles', ['robot'], ['robot']], ['audit.access_reason_required', 'perhaps', ['perhaps']],
    ['audit.screening.after_hours', { from: '08:30' }, ['08:30']], ['audit.screening.bulk_view', 'いつも', ['いつも']], ['billing_link.send_trigger', 'on_new_event', ['on_new_event']], ['billing_link.reconciliation_time', '1900', ['1900']],
    ['care.visit_classes', ['AMB', 'ZZZ'], ['ZZZ']], ['care.visit_classes', 7, ['7']], ['reception.status_labels', ['診察済み'], ['診察済み']], ['records.measurement_item.i-temp', '35-42', ['35-42']],
  ]
  it.each(odd)('値の形が思ったものと違う（%s = %j）：届いた文字のまま出し、ほかの行も出す', async (key, value, parts) => {
    await only(changedSetting(key, value, value, [], 'changed'), idleLonger())
    const row = rowsOf(others)[0]!
    for (const part of parts) expect(cell(row, '今')).toContain(part)
    has(rowIn(others, '操作がないときに'), '15分')
    hasNot(main(), '読み込めませんでした', 'undefined', 'NaN', '[object Object]')
  })
})

describe('#84 変わっていない設定と職員（設計7節）', () => {
  it('開くと「項目・今の値」の2列。知らない設定も隠さない', async () => {
    cleanup()
    serveReview({ differences: [idleLonger()], unchanged: [...calm(), { settingKey: 'new.module.limit', staff: null, after: settingValue(3) }] })
    await openReview()
    const name: GroupName = '変わっていない設定と職員'
    expect(shownGroups()).toContain('変わっていない設定と職員（設定4件、職員2人）')
    fireEvent.click(within(group(name)).getByRole('button', { name: '一覧を開く' }))
    expect(columns(name)).toEqual(['項目', '今の値'])
    expect(rowsOf(name)).toHaveLength(6)
    has(rowIn(name, '不明な設定（new.module.limit）'), '3')
  })
})
