// #84 実装G2 の実装前の受入テスト（qa）。自分のアカウント（SM7）：帯1の件数、知らせの文、確かめた記録とその結果。
// 設計は docs/specs/staff-administration.md 9節・20.2・20.9・20.13 と、#84 の【画面の設計】実装G2 のコメント（かっこの中の番号は、そのコメントの節）。
// 本物のサーバーがだれに何を返すか（自分あてでない・別の医療機関の項目は 404 など）は tests/Zero.Api.Tests/Access/Issue84NoticeTests.cs が確かめる。
// 大きさ・本物の2度押し・ロックは web/e2e/staff-account.e2e.ts。部品と偽のサーバーは accountKit.test.tsx。
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  account, accountButton, accountLabel, acked, ackPath, afterDoublePress, approved, asIchiro, banner, by, byOperator, countPath, dayOf, days, failed, hanako, hasNoText, hasText, headings, ichiro, itemsOf, noticesPath, notice,
  noticeTexts, offline, openAccount, openPasswordButton, policy, record, recordLabel, reset, roles, sameItems, says, serveAccount, setting, showAccount, stoppedAdmin, usage, type Notice,
} from './accountKit.test'
import {
  asKanriko, callsTo, change, focusOnNotice, holder, isDisabled, jst, kanriko, mamoru, navItem, noDialog, once, press, processedOnly, problem, reply, sessionOf, settle, show, spies, squeeze, textOf, type By, type Role, type Server,
} from './staffKit.test'

const d25 = '2026/12/25（金）'
const d24 = '2026/12/24（木）'
const failRead = (server: Server) => once(server, 'GET', noticesPath, () => failed())
const reading = '知らせを読み込めませんでした。［知らせを読み直す］を押してください。'

describe('帯1の［自分のアカウント］と件数（20.2・4。全職種）', () => {
  it.each<[string, Role[], string]>([
    ['医師', ['physician'], 'dr-ichiro'], ['看護師', ['nurse'], 'ns-hanako'], ['管理栄養士', ['dietitian'], 'nt-sakae'], ['医事職員', ['clerk'], 'ck-ichiro'], ['管理者', ['admin'], 'kanriko'],
  ])('%s：［システムの状態］［自分のアカウント］［ロック］［ログアウト］の順に出る。件数があっても、ログインの直後に自動では開かない', async (_, own, userId) => {
    serveAccount([reset('18:20'), reset('18:24')], userId)
    show(sessionOf(userId, '架空 試し', own, userId === 'kanriko' ? asKanriko.permissions : []))
    await accountLabel('自分のアカウント（知らせ 2件）')
    expect(within(banner()).getAllByRole('button').map(textOf)).toEqual(['システムの状態', '自分のアカウント（知らせ2件）', 'ロック', 'ログアウト'])
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('0件と、最初の件数が届くまでは「自分のアカウント」', async () => {
    const server = serveAccount([reset('18:20', undefined, { acknowledged: true })])
    const held = holder()
    once(server, 'GET', countPath, held.hold)
    show(asIchiro)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    expect(textOf(accountButton())).toBe('自分のアカウント')
    await held.deliver(server.answer)
    expect(textOf(accountButton())).toBe('自分のアカウント')
  })

  it('60秒ごとに件数の口だけを読み直す（中身の口は読まない）。読めなければ、前の件数を残さず「（件数を読み込めません）」。次に読めれば戻る', async () => {
    // 待ちの部品（waitFor）は使わず、読み直しの刻みだけを進める。
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'], now: new Date(jst('08:53')) })
    const server = serveAccount([reset('18:20')])
    show(asIchiro)
    await settle()
    expect(textOf(accountButton())).toBe('自分のアカウント（知らせ1件）')
    const minute = async () => {
      const before = callsTo(server, 'GET', countPath).length
      await act(async () => {
        vi.advanceTimersByTime(60_000)
      })
      await settle()
      expect(callsTo(server, 'GET', countPath).length, '件数を読み直していない').toBeGreaterThan(before)
    }
    server.notices.push(reset('08:50', '2026-12-26'))
    await minute()
    expect(textOf(accountButton())).toBe('自分のアカウント（知らせ2件）')
    const normal = server.first
    server.first = (call) => (countPath.test(call.path) ? failed() : normal(call))
    await minute()
    expect(textOf(accountButton())).toBe('自分のアカウント（件数を読み込めません）')
    server.first = normal
    await minute()
    expect(textOf(accountButton())).toBe('自分のアカウント（知らせ2件）')
    expect(callsTo(server, 'GET', noticesPath), '中身の口は監査とセッションに効くので、自動では読まない').toHaveLength(0)
  })

  it('管理者：同じ応答から、左の列の承認待ちの件数と、帯1の知らせの件数を出す（入れ替わらない）。承認待ちは帯1に数えない', async () => {
    serveAccount([reset('18:20', undefined, { target: kanriko }), stoppedAdmin('18:10')], 'kanriko', undefined, [change('roles', 'nt-sakae', 'mamoru', { requestedRoles: ['clerk'] })])
    show()
    await accountLabel('自分のアカウント（知らせ 2件）')
    expect(textOf(navItem(/^申請（/))).toBe('申請（承認待ち1件）')
  })

  it('件数の口の 401 は、ログイン画面へ（今の流れ）', async () => {
    const server = serveAccount([])
    once(server, 'GET', countPath, () => reply(null, 401))
    show(asIchiro)
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalled())
  })
})

describe('開く・閉じる、だれのアカウントか（20.9）', () => {
  it('枠に自分の氏名・利用者ID・職種。伝える相手の文（行った人でない管理者、いなければ運用者）', async () => {
    serveAccount([reset('18:20')])
    await showAccount()
    hasText('架空 一郎', 'dr-ichiro', '職種：医師')
    hasText(
      'ほかの人が、あなたのアカウントに行ったことです。覚えのないものがあれば、［確かめたと記録する］を押さずに、行った人でない管理者にすぐ伝えてください。',
      '伝える管理者がいなければ、ZERO を動かしている運用者に伝えてください。',
    )
  })

  it.each(['閉じる', 'Escape'])('%s で閉じ、フォーカスは帯1の［自分のアカウント］に戻る。画面は移らない', async (how) => {
    serveAccount([reset('18:20')])
    show(asIchiro)
    await settle()
    const before = textOf(screen.getByRole('main'))
    const box = await openAccount()
    if (how === 'Escape') fireEvent.keyDown(box, { key: 'Escape' })
    else press(box, '閉じる')
    await noDialog()
    expect(document.activeElement).toBe(accountButton())
    expect(textOf(screen.getByRole('main'))).toBe(before)
  })

  it('開き直すと、知らせを読み直す（前に読んだ内容を、今のものとして出さない）', async () => {
    const server = serveAccount([reset('18:20')])
    const box = await showAccount()
    press(box, '閉じる')
    await noDialog()
    server.notices.push(reset('08:50', '2026-12-26'))
    await openAccount()
    expect(headings()[0]).toBe('確かめていない知らせ（2件）')
  })

  it('読み・記録に、画面に出している利用者の申告（X-Zero-Screen-User）が付く（別のタブで利用者が替わった後に、その人の知らせを読まない・確かめない）', async () => {
    const server = serveAccount([reset('18:20')])
    await showAccount()
    record('self', d25)
    await settle()
    const sent = server.calls.filter((c) => c.path.startsWith('/api/auth/notices'))
    expect(new Set(sent.map((c) => c.path))).toEqual(new Set(['/api/auth/notices', '/api/auth/notices/count', '/api/auth/notices/ack']))
    expect(sent.filter((c) => c.headers.get('X-Zero-Screen-User') !== 'kakuu/dr-ichiro').map((c) => c.path)).toEqual([])
  })
})

/** 表の行ごとに、1件を1分ずつずらして入れ、出た文の全体を比べる。 */
type Line = { what: string; notice: (time: string) => Notice; text: string }
async function expectLines(lines: Line[], section: 'self' | 'admins', me: 'dr-ichiro' | 'kanriko' | 'mamoru'): Promise<void> {
  const time = (i: number) => `17:${String(59 - i).padStart(2, '0')}`
  serveAccount(lines.map((l, i) => l.notice(time(i))), me)
  await showAccount(me === 'dr-ichiro' ? asIchiro : me === 'kanriko' ? asKanriko : sessionOf('mamoru', '架空 守', ['clerk', 'admin'], asKanriko.permissions))
  const shown = dayOf(section, d25).items
  expect(lines.map((l, i) => `${l.what}｜${shown[i] ?? ''}`)).toEqual(lines.map((l, i) => `${l.what}｜${time(i)}${squeeze(l.text)}`))
  expect(shown).toHaveLength(lines.length)
}
const manager = '架空 守（mamoru）'
const operator = 'ZERO を動かしている運用者'
const role = (over: Partial<Notice>, ...r: [string[], string[]]) => (time: string) => notice('staff_role_change', time, { ...roles(...r), ...over })
const use = (before: string, after: string, over: Partial<Notice> = {}) => (time: string) => notice('user_usage_change', time, { ...usage(before, after), ...over })
const account_ = (kind: string, over: Partial<Notice>) => (time: string) => notice(kind, time, over)

describe('知らせの文：本人あて（2）', () => {
  it('仮のパスワード、認証アプリの3つ、利用の停止・解除・無効・戻しを、だれが行ったかと理由つきで出す。理由がなければ行ごと出さない', async () => {
    await expectLines([
      { what: '仮のパスワード', notice: account_('password_reset', {}), text: `${manager}が、あなたの仮のパスワードを出しました。` },
      { what: '認証アプリの登録', notice: account_('second_factor_change', { action: 'enrolled' }), text: `${manager}が、あなたの認証アプリを登録しました。` },
      { what: '登録し直し', notice: account_('second_factor_change', { action: 're_enrolled' }), text: `${manager}が、あなたの認証アプリを登録し直しました。` },
      { what: '解除', notice: account_('second_factor_change', { action: 'removed' }), text: `${manager}が、あなたの認証アプリを外しました。` },
      { what: '停止', notice: use('active', 'suspended', { reason: '端末をなくした' }), text: `${manager}が、あなたの利用を停止しました。理由：端末をなくした` },
      { what: '停止の解除', notice: use('suspended', 'active', { reason: '見つかった' }), text: `${manager}が、あなたの利用の停止を解除しました。理由：見つかった` },
      { what: '無効（申請を経ていない）', notice: use('suspended', 'disabled', { reason: '退職' }), text: `${manager}が、あなたを無効にしました。理由：退職` },
      { what: '戻し（申請を経ていない）', notice: use('disabled', 'active', { reason: '復職' }), text: `${manager}が、あなたを無効から戻しました。理由：復職` },
    ], 'self', 'dr-ichiro')
  })

  it('職種の変更と、申請を経た利用の変更：前と後、申請した人と承認した人（1.2 の4つ。自分がどちらかなら「あなた」）', async () => {
    const both = `（申請：架空 管理子（kanriko）、承認：${manager}）`
    await expectLines([
      { what: '違う人', notice: role({ ...approved(kanriko, mamoru), reason: '管理も受け持つ' }, ['physician'], ['physician', 'admin']), text: `あなたの職種が変わりました：医師 → 医師・管理者${both}。理由：管理も受け持つ` },
      { what: '自分が申請', notice: role(approved(ichiro, mamoru), ['physician', 'admin'], ['physician']), text: `あなたの職種が変わりました：医師・管理者 → 医師（申請：あなた、承認：${manager}）。` },
      { what: '自分が承認', notice: role(approved(kanriko, ichiro), [], ['physician']), text: 'あなたの職種が変わりました：職種なし → 医師（申請：架空 管理子（kanriko）、承認：あなた）。' },
      { what: '同じ人', notice: role(approved(mamoru, mamoru), ['physician'], ['physician', 'nurse']), text: `あなたの職種が変わりました：医師 → 医師・看護師（申請と承認：${manager}）。` },
      { what: '申請を経ていない', notice: role(by(mamoru), ['nurse'], ['physician']), text: `あなたの職種が変わりました：看護師 → 医師（変えた人：${manager}）。` },
      { what: '無効', notice: use('suspended', 'disabled', { ...approved(kanriko, mamoru), reason: '退職' }), text: `あなたの利用が変わりました：利用停止中 → 無効${both}。理由：退職` },
      { what: '戻し', notice: use('disabled', 'active', approved(mamoru, mamoru)), text: `あなたの利用が変わりました：無効 → 有効（申請と承認：${manager}）。` },
    ], 'self', 'dr-ichiro')
  })

  it('運用者が行ったこと：主語は「ZERO を動かしている運用者」。接続元は届いた文字のまま（IPv6 も）。取り込みの後の再発行に「仮の」と書かない', async () => {
    const reason = '架空 一郎から電話。登録の番号へ折り返して確かめた'
    const unlocked = (trustedSource: string | null) => account_('operator_account_action', { ...byOperator, action: 'unlocked', trustedSource, reason })
    const trusted = (source: string) => `${operator}が、あなたのロックを解きました。あわせて、接続元（インターネットの番地）${source} を、ふだん使う接続元として認めました。理由：${reason}`
    await expectLines([
      { what: 'ロックの解除', notice: unlocked(null), text: `${operator}が、あなたのロックを解きました。理由：${reason}` },
      { what: '接続元つき', notice: unlocked('203.0.113.24'), text: trusted('203.0.113.24') },
      { what: 'IPv6', notice: unlocked('2001:db8:1:2::/64'), text: trusted('2001:db8:1:2::/64') },
      { what: '復旧', notice: account_('operator_account_action', { ...byOperator, action: 'recovered', reason }), text: `${operator}が、あなたの仮のパスワードと、認証アプリの新しい鍵を出しました。理由：${reason}` },
      { what: '取り込みの後', notice: account_('auth_event', { ...byOperator, action: 'imported_admin.reissued' }), text: `${operator}が、データの取り込みの後に、あなたの新しいパスワードと、認証アプリの新しい鍵を設定しました。` },
      { what: '停止', notice: use('active', 'suspended', { ...byOperator, reason }), text: `${operator}が、あなたの利用を停止しました。理由：${reason}` },
      { what: '解除（復旧に伴う）', notice: use('suspended', 'active', { ...byOperator, reason }), text: `${operator}が、あなたの利用の停止を解除しました。理由：${reason}` },
      { what: '無効', notice: use('suspended', 'disabled', { ...byOperator, reason }), text: `${operator}が、あなたを無効にしました。理由：${reason}` },
      { what: '戻し', notice: use('disabled', 'active', { ...byOperator, reason }), text: `${operator}が、あなたを無効から戻しました。理由：${reason}` },
    ], 'self', 'dr-ichiro')
  })

  it('理由は切り詰めず、改行も残す（500文字）', async () => {
    const reason = `電話で確かめた。\n番号は台帳のもの。\n${'あ'.repeat(480)}おわり`
    serveAccount([notice('user_usage_change', '18:20', { ...usage('active', 'suspended'), reason })])
    await showAccount()
    const item = within(dayOf('self', d25).root).getByRole('listitem')
    expect(item.textContent).toContain(reason)
  })
})

const admin = '架空 管理子（kanriko）'
const target: By = { userId: 'kanji', displayName: '架空 幹事' }
/** ほかの管理者あて。読む人は mamoru、行った人は kanriko。 */
const other = (kind: string, over: Partial<Notice>) => (time: string) => notice(kind, time, { audience: 'admins', performedBy: kanriko, target: null, ...over })
const alone = approved(kanriko, kanriko)

describe('知らせの文：ほかの管理者あて（3）', () => {
  it('見出しの下に、確かめる相手（行った人。運用者の変更は運用者）を書く。前の文（「本人に確かめてください」）は出さない', async () => {
    serveAccount([stoppedAdmin('18:10')], 'kanriko')
    await showAccount(asKanriko)
    hasText('1人の管理者だけで決まった変更、申請と承認の決まりの変更、運用者の変更などです。心当たりのないものがあれば、押さずに、行った人に直接会うか電話で確かめてください。運用者の変更は、ZERO を動かしている運用者に確かめてください。')
    hasNoText('本人に確かめてください')
  })

  it('職種と利用：対象の人を氏名と利用者ID で書く。行った人が自分自身を変えたときは「自分の」', async () => {
    await expectLines([
      { what: '職種', notice: other('staff_role_change', { ...alone, target: hanako, ...roles(['nurse'], ['nurse', 'clerk']), reason: '兼ねる' }), text: `${admin}が、架空 花子（ns-hanako）さんの職種を変え、自分で承認しました：看護師 → 看護師・医事職員理由：兼ねる` },
      { what: '自分の職種', notice: other('staff_role_change', { ...alone, target: kanriko, ...roles(['admin'], ['clerk', 'admin']) }), text: `${admin}が、自分の職種を変え、自分で承認しました：管理者 → 医事職員・管理者` },
      { what: '停止', notice: other('user_usage_change', { target, ...usage('active', 'suspended'), reason: '確認のため' }), text: `${admin}が、架空 幹事（kanji）さんの利用を停止しました。理由：確認のため` },
      { what: '解除', notice: other('user_usage_change', { target, ...usage('suspended', 'active') }), text: `${admin}が、架空 幹事（kanji）さんの利用の停止を解除しました。` },
      { what: '自分で承認した無効', notice: other('user_usage_change', { ...alone, target, ...usage('suspended', 'disabled') }), text: `${admin}が、架空 幹事（kanji）さんを無効にし、自分で承認しました。` },
      { what: '自分で承認した戻し', notice: other('user_usage_change', { ...alone, target, ...usage('disabled', 'active') }), text: `${admin}が、架空 幹事（kanji）さんを無効から戻し、自分で承認しました。` },
    ], 'admins', 'mamoru')
  })

  it('運用者の変更：対象の人の「さんの」で書く', async () => {
    const run = (kind: string, over: Partial<Notice>) => other(kind, { ...byOperator, target, ...over })
    await expectLines([
      { what: '停止', notice: run('user_usage_change', usage('active', 'suspended')), text: `${operator}が、架空 幹事（kanji）さんの利用を停止しました。` },
      { what: '解除', notice: run('user_usage_change', usage('suspended', 'active')), text: `${operator}が、架空 幹事（kanji）さんの利用の停止を解除しました。` },
      { what: '無効', notice: run('user_usage_change', usage('active', 'disabled')), text: `${operator}が、架空 幹事（kanji）さんを無効にしました。` },
      { what: '戻し', notice: run('user_usage_change', usage('disabled', 'active')), text: `${operator}が、架空 幹事（kanji）さんを無効から戻しました。` },
      { what: 'ロック', notice: run('operator_account_action', { action: 'unlocked' }), text: `${operator}が、架空 幹事（kanji）さんのロックを解きました。` },
      { what: '接続元', notice: run('operator_account_action', { action: 'unlocked', trustedSource: '203.0.113.24' }), text: `${operator}が、架空 幹事（kanji）さんのロックを解きました。あわせて、接続元（インターネットの番地）203.0.113.24 を、ふだん使う接続元として認めました。` },
      { what: '復旧', notice: run('operator_account_action', { action: 'recovered', reason: '直接会って確かめた' }), text: `${operator}が、架空 幹事（kanji）さんの仮のパスワードと、認証アプリの新しい鍵を出しました。理由：直接会って確かめた` },
      { what: '取り込みの後', notice: run('auth_event', { action: 'imported_admin.reissued' }), text: `${operator}が、データの取り込みの後に、架空 幹事（kanji）さんの新しいパスワードと、認証アプリの新しい鍵を設定しました。` },
    ], 'admins', 'mamoru')
  })

  it('権限の設定：名前（20.7 の6つ）と許す職種。null と空は「なし」。もともとできる職種は並べない。同じ値・知らない設定', async () => {
    const permission = (key: string, before: unknown, after: unknown, over: Partial<Notice> = alone) => other('permission_setting_change', { ...setting(key, before, after), ...over })
    const names: [string, string][] = [
      ['staff.patient_registration_roles', '患者の登録・基本情報の訂正'], ['staff.delegated_entry.record', '代行入力（記録）'], ['staff.delegated_entry.prescription', '代行入力（処方）'],
      ['staff.delegated_entry.lab_order', '代行入力（検査）'], ['staff.delegated_entry.procedure', '代行入力（処置）'], ['staff.prescription_print_roles', '処方箋の印刷'],
    ]
    const prescription = 'staff.delegated_entry.prescription'
    await expectLines([
      ...names.map(([key, name]) => ({ what: key, notice: permission(key, null, ['nurse']), text: `${admin}が、「${name}」を許す職種を変え、自分で承認しました：なし → 看護師` })),
      { what: '空', notice: permission(prescription, ['nurse'], []), text: `${admin}が、「代行入力（処方）」を許す職種を変え、自分で承認しました：看護師 → なし` },
      { what: 'もともとできる職種', notice: permission('staff.patient_registration_roles', ['clerk'], ['clerk', 'nurse']), text: `${admin}が、「患者の登録・基本情報の訂正」を許す職種を変え、自分で承認しました：なし → 看護師` },
      { what: '申請を経ていない', notice: permission(prescription, null, ['nurse'], by(kanriko)), text: `${admin}が、「代行入力（処方）」を許す職種を変えました：なし → 看護師` },
      { what: '同じ値（自分で承認）', notice: permission(prescription, ['nurse'], ['nurse']), text: `${admin}が、「代行入力（処方）」を許す職種を、同じ内容（看護師）で保存し、自分で承認しました。` },
      { what: '同じ値', notice: permission(prescription, ['nurse'], ['nurse'], by(kanriko)), text: `${admin}が、「代行入力（処方）」を許す職種を、同じ内容（看護師）で保存しました。` },
      { what: '知らない設定（値は出さない）', notice: permission('staff.kakuu_future', ['nurse'], ['kakuu-value'], by(kanriko)), text: `${admin}が、不明な設定（staff.kakuu_future）を変えました。` },
    ], 'admins', 'mamoru')
  })

  it('申請と承認の決まり・認証の設定（単位つき。同じ値）・安全設定を確かめた記録', async () => {
    const auth = (key: string, before: unknown, after: unknown) => other('auth_setting_change', { ...setting(key, before, after), reason: '架空の理由' })
    await expectLines([
      { what: '別の管理者が承認', notice: other('approval_policy_change', { ...approved(target, kanriko), ...policy(false, true) }), text: `申請と承認の決まりが変わりました：別の人が行う → 同じ人が行える（申請：架空 幹事（kanji）、承認：${admin}）。` },
      { what: '1人でやめた', notice: other('approval_policy_change', policy(true, false)), text: `${admin}が、申請と承認の決まりを変えました：同じ人が行える → 別の人が行う` },
      { what: '運用者', notice: other('approval_policy_change', { ...byOperator, ...policy(false, true) }), text: `${operator}が、申請と承認の決まりを変えました：別の人が行う → 同じ人が行える` },
      { what: '失敗の回数', notice: auth('auth.lockout_failure_count', 5, 10), text: `${admin}が、ロックまでの失敗の回数を変えました：5回 → 10回理由：架空の理由` },
      { what: 'ロックの時間', notice: auth('auth.lockout_duration', 15, 5), text: `${admin}が、ロックが続く時間を変えました：15分 → 5分理由：架空の理由` },
      { what: '無操作の時間', notice: auth('auth.idle_lock_after', 10, 60), text: `${admin}が、操作がないときに画面をロックするまでの時間を変えました：10分 → 60分理由：架空の理由` },
      { what: '同じ値', notice: auth('auth.lockout_failure_count', 5, 5), text: `${admin}が、ロックまでの失敗の回数を、同じ値（5回）で保存しました。理由：架空の理由` },
      { what: '知らない設定（値は出さない）', notice: auth('auth.kakuu_future', 7, 8), text: `${admin}が、不明な設定（auth.kakuu_future）を変えました。理由：架空の理由` },
      { what: '安全設定', notice: other('security_review', {}), text: `${admin}が、安全設定を確かめたと記録しました。` },
    ], 'admins', 'mamoru')
  })
})

describe('知らない知らせ（3.3）：隠さず、件数に入れ、確かめたと記録させない', () => {
  it.each<[string, Notice, string | null]>([
    ['種類', notice('kakuu_future', '18:20'), 'kakuu_future'],
    ['認証アプリへの操作', notice('second_factor_change', '18:20', { action: 'kakuu-action' }), null],
    ['運用者の操作', notice('operator_account_action', '18:20', { ...byOperator, action: 'kakuu-action' }), null],
    ['利用状態', notice('user_usage_change', '18:20', usage('active', 'kakuu-state')), null],
  ])('%s が分からない：決まった文を出し、その日のボタンを押せない形にして理由を出す。別の日は記録できる', async (_, unknown, value) => {
    const server = serveAccount([unknown, reset('18:10'), reset('09:00', '2026-12-24')])
    await showAccount()
    expect(headings()[0]).toBe('確かめていない知らせ（3件）')
    const day = dayOf('self', d25)
    expect(day.items[0]).toMatch(value === null ? /^18:20この知らせの内容を、この画面では出せません（種類：.+）。ブラウザで画面を読み直してください。/ : new RegExp(`^18:20この知らせの内容を、この画面では出せません（種類：${value}）。ブラウザで画面を読み直してください。`))
    expect(textOf(day.button)).toBe(recordLabel(2))
    expect(isDisabled(day.button!)).toBe(true)
    expect(textOf(day.root)).toContain('記録できない理由：内容を出せない知らせがあります。')
    fireEvent.click(day.button!)
    await settle()
    expect(acked(server)).toEqual([])
    record('self', d24)
    await settle()
    expect(acked(server)).toHaveLength(1)
    expect(unknown.acknowledged).toBe(false)
  })
})

describe('並び・件数・空・読めないとき（4）', () => {
  it('管理者：本人あて → ほかの管理者あて → 確かめたもの（あて先によらず一番下）。日も日の中も新しい順。同じ日でも、あて先ごとに別の枠とボタン', async () => {
    serveAccount([
      reset('09:00', '2026-12-24', { target: kanriko }), reset('18:24', undefined, { target: kanriko }), reset('18:20', undefined, { target: kanriko }), stoppedAdmin('18:22'),
      reset('09:10', '2026-11-02', { target: kanriko, acknowledged: true }), stoppedAdmin('10:00', '2026-12-01', { acknowledged: true }),
    ], 'kanriko')
    await showAccount(asKanriko)
    expect(headings()).toEqual(['確かめていない知らせ（3件）', 'ほかの管理者・運用者が行ったこと（1件）', '確かめた知らせ（90日以内）'])
    expect(days().map((d) => [d.section, d.date, d.items.map((i) => i.slice(0, 5)), textOf(d.button)])).toEqual([
      ['self', d25, ['18:24', '18:20'], recordLabel(2)],
      ['self', d24, ['09:00'], recordLabel(1)],
      ['admins', d25, ['18:22'], recordLabel(1)],
      ['done', '2026/12/01（火）', ['10:00'], ''],
      ['done', '2026/11/02（月）', ['09:10'], ''],
    ])
    expect(within(account()).queryByRole('button', { name: /(すべて|全部|まとめて)/ }), '全部の日をまとめて押すボタンは置かない').toBeNull()
  })

  it('日の区切りは日本時間（世界標準時では前の日になる 08:59 と、日付の変わる 23:59・00:00）', async () => {
    serveAccount([reset('08:59'), reset('00:00'), reset('23:59', '2026-12-24')])
    await showAccount()
    expect(days().map((d) => [d.date, d.items.length])).toEqual([[d25, 2], [d24, 1]])
  })

  it('空の文。管理者でなければ「ほかの管理者・運用者が行ったこと」の見出しも空の文も出さない', async () => {
    serveAccount([], 'kanriko')
    const box = await showAccount(asKanriko)
    hasText('確かめていない知らせはありません。', 'ほかの管理者・運用者が行ったことで、確かめていないものはありません。', '確かめた知らせはありません（90日以内）。')
    press(box, '閉じる')
    await noDialog()
    cleanup()
    serveAccount([])
    await showAccount()
    hasText('確かめていない知らせはありません。', '確かめた知らせはありません（90日以内）。')
    hasNoText('ほかの管理者・運用者が行ったこと')
  })

  it('読み込み中は「知らせを読み込んでいます…」で、「ありません」と書かない。読み込み中も、読めなくても、［パスワードを変える］は使える', async () => {
    const server = serveAccount([reset('18:20')])
    const held = holder()
    once(server, 'GET', noticesPath, held.hold)
    show(asIchiro)
    await settle()
    fireEvent.click(accountButton())
    await waitFor(() => expect(textOf(account())).toContain('知らせを読み込んでいます…'))
    expect(textOf(account())).not.toContain('ありません')
    expect(isDisabled(openPasswordButton()!)).toBe(false)
    await held.deliver(() => failed())
    await says('エラー', reading)
    expect(textOf(account())).not.toMatch(/ありません|に読んだ内容です/)
    expect(isDisabled(openPasswordButton()!)).toBe(false)
    press(account(), '知らせを読み直す')
    await waitFor(() => expect(dayOf('self', d25).items).toHaveLength(1))
    expect(noticeTexts('エラー')).toEqual([])
  })

  it('読みの 403 はセッションを問い直し、401 はログイン画面へ', async () => {
    const server = serveAccount([reset('18:20')])
    once(server, 'GET', noticesPath, () => reply({ status: 403 }, 403))
    const box = await showAccount()
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalled())
    press(box, '閉じる')
    await noDialog()
    once(server, 'GET', noticesPath, () => reply(null, 401))
    fireEvent.click(accountButton())
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalled())
  })
})

describe('確かめたと記録する（5）', () => {
  const two = () => [reset('18:24'), reset('18:20'), reset('09:00', '2026-12-24')]

  it('200：その日の、画面に出ている項目だけを送る。完了の文、件数・帯1・確かめた知らせに反映。フォーカスは次の日のボタン、最後は空の文', async () => {
    const list = two()
    const server = serveAccount(list)
    await showAccount()
    record('self', d25)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
    expect(acked(server)).toHaveLength(1)
    sameItems(acked(server)[0], list[0]!, list[1]!)
    await waitFor(() => expect(headings()[0]).toBe('確かめていない知らせ（1件）'))
    expect(dayOf('done', d25).items).toHaveLength(2)
    await accountLabel('自分のアカウント（知らせ 1件）')
    await waitFor(() => expect(document.activeElement).toBe(dayOf('self', d24).button))
    // 結果の文は、見出しの上に出す
    const said = Array.from(account().querySelectorAll('strong')).find((s) => textOf(s).startsWith('完了'))!
    const heading = within(account()).getByRole('heading', { name: /^確かめていない知らせ/ })
    expect(said.compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()

    await afterDoublePress()
    record('self', d24)
    await says('完了', `${d24}の1件を確かめたと記録しました（08:53）。`)
    expect(noticeTexts('完了'), '前の結果の文は、次に送ったら消える').toHaveLength(1)
    sameItems(acked(server)[1], list[2]!)
    await focusOnNotice('確かめていない知らせはありません。')
    await accountLabel('自分のアカウント')
  })

  it('同じ日の本人あてとほかの管理者あては、別々に送る。押していない側は確かめたことにならない', async () => {
    const list = [reset('18:24', undefined, { target: kanriko }), stoppedAdmin('18:20')]
    const server = serveAccount(list, 'kanriko')
    await showAccount(asKanriko)
    record('admins', d25)
    await says('完了', `${d25}の1件を確かめたと記録しました（08:53）。`)
    expect(acked(server)).toEqual([itemsOf(list[1]!)])
    expect(headings()).toEqual(['確かめていない知らせ（1件）', 'ほかの管理者・運用者が行ったこと（0件）', '確かめた知らせ（90日以内）'])
  })

  it('読んだ後に同じ日に増えた知らせは、送らない（見ていないものを、確かめたことにしない）。読み直した後に、残りとして出る', async () => {
    const list = two()
    const server = serveAccount(list)
    await showAccount()
    const later = reset('19:00')
    server.notices.push(later)
    record('self', d25)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
    sameItems(acked(server)[0], list[0]!, list[1]!)
    await waitFor(() => expect(dayOf('self', d25).items.map((i) => i.slice(0, 5))).toEqual(['19:00']))
    expect(later.acknowledged).toBe(false)
  })

  it('送信中は「記録しています…」。応答の前に同じボタンをもう一度押しても、1回しか送らない', async () => {
    const server = serveAccount(two())
    await showAccount()
    const held = holder()
    once(server, 'POST', ackPath, held.hold)
    record('self', d25)
    await waitFor(() => expect(textOf(account())).toContain('記録しています…'))
    fireEvent.click(dayOf('self', d25).button!)
    await settle()
    expect(acked(server)).toHaveLength(1)
    await held.deliver(server.answer)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
    expect(acked(server)).toHaveLength(1)
  })

  it('1,000件を超える日は、1,000件までに分けて全部を送る', async () => {
    const list = Array.from({ length: 1001 }, () => reset('18:20'))
    const server = serveAccount(list)
    await showAccount()
    record('self', d25)
    await says('完了', `${d25}の1001件を確かめたと記録しました（08:53）。`)
    const sent = acked(server).map((b) => (b.items as unknown[]).length)
    expect(sent.toSorted((a, b) => b - a)).toEqual([1000, 1])
    expect(list.every((n) => n.acknowledged)).toBe(true)
  })

  it('404：1つも記録されていない。読み直して、注意で「記録していません」。フォーカスは結果の文。今の知らせで記録し直せる', async () => {
    const list = two()
    const server = serveAccount(list)
    await showAccount()
    server.notices = list.slice(1) // 90日を過ぎた、など。先頭の1件は、もう自分あてでない
    record('self', d25)
    await says('注意', '記録していません。知らせの内容が変わりました。読み直した今の知らせを見て、もう一度記録してください。')
    await focusOnNotice('記録していません。')
    expect(noticeTexts('完了')).toEqual([])
    expect(dayOf('self', d25).items).toHaveLength(1)
    await afterDoublePress()
    record('self', d25)
    await says('完了', `${d25}の1件を確かめたと記録しました（08:53）。`)
    expect(acked(server).at(-1)).toEqual(itemsOf(list[1]!))
  })

  it.each<[string, (server: Server) => void]>([
    ['応答がない', (s) => once(s, 'POST', ackPath, processedOnly(s))],
    ['5xx', (s) => once(s, 'POST', ackPath, async (call) => { await s.answer(call); return failed(500) })],
  ])('%s が、サーバーでは済んでいた：読み直して、お知らせで「確かめたと記録されています」', async (_, arrange) => {
    const server = serveAccount(two())
    await showAccount()
    arrange(server)
    record('self', d25)
    await says('お知らせ', `${d25}の2件は、確かめたと記録されています。`)
    expect([noticeTexts('完了'), noticeTexts('注意'), noticeTexts('エラー')]).toEqual([[], [], []])
    expect(acked(server), '勝手に送り直さない').toHaveLength(1)
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
  })

  it.each<[string, () => Response | Promise<Response>]>([['応答がない', offline], ['5xx', () => failed(500)]])('%s で、記録されていなかった：注意で「確かめられませんでした」。「記録していません」と言い切らない。もう一度押せる', async (_, answer) => {
    const server = serveAccount(two())
    await showAccount()
    once(server, 'POST', ackPath, answer)
    record('self', d25)
    await says('注意', '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていない知らせがあります。もう一度、その日のボタンを押してください。')
    await focusOnNotice('確かめたと記録できたか、確かめられませんでした。')
    hasNoText('記録していません', '確かめたと記録しました')
    await afterDoublePress()
    record('self', d25)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
  })

  it('一部だけ済んでいた（別のタブで1件）ときも「記録されています」と言わない', async () => {
    const list = two()
    const server = serveAccount(list)
    await showAccount()
    once(server, 'POST', ackPath, () => {
      list[0]!.acknowledged = true
      return offline()
    })
    record('self', d25)
    await says('注意', '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていない知らせがあります。もう一度、その日のボタンを押してください。')
    hasNoText('確かめたと記録されています')
  })

  it.each<[string, () => Response | Promise<Response>, string]>([
    ['404', () => problem(404, 'not-found'), '記録していません。知らせの内容が変わりました。［知らせを読み直す］を押してください。'],
    ['応答がない', offline, '確かめたと記録できたか、確かめられませんでした。［知らせを読み直す］を押して確かめてください。'],
    ['5xx', () => failed(500), '確かめたと記録できたか、確かめられませんでした。［知らせを読み直す］を押して確かめてください。'],
  ])('%s の後、読み直しもできない：エラーの文。前の内容は、いつ読んだかを添えて残し、記録のボタンを押せない形にする。読み直すと戻る', async (_, answer, text) => {
    const server = serveAccount(two())
    await showAccount()
    once(server, 'POST', ackPath, answer)
    failRead(server)
    vi.setSystemTime(new Date(jst('09:10')))
    record('self', d25)
    await says('エラー', text)
    await focusOnNotice(text.split('。')[0]!)
    hasText('下は 08:53 に読んだ内容です。')
    expect(days().filter((d) => d.section === 'self').map((d) => isDisabled(d.button!))).toEqual([true, true])
    press(account(), '知らせを読み直す')
    await waitFor(() => expect(isDisabled(dayOf('self', d25).button!)).toBe(false))
    hasNoText('に読んだ内容です。')
    expect(acked(server)).toHaveLength(1)
  })

  it('記録はできた（200）が、続く読み直しができない：完了は残し、古い内容の記録のボタンは押せない', async () => {
    const server = serveAccount(two())
    await showAccount()
    failRead(server)
    record('self', d25)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
    await waitFor(() => expect(textOf(account())).toContain(squeeze(`${reading}下は 08:53 に読んだ内容です。`)))
    expect(days().flatMap((d) => (d.button === null ? [] : [isDisabled(d.button)]))).not.toContain(false)
    expect(document.activeElement).not.toBe(document.body)
  })

  it('403：セッションを問い直し、それでも残れば決まった文。401：ログイン画面へ。どちらも、記録したと書かない', async () => {
    const server = serveAccount(two())
    await showAccount()
    once(server, 'POST', ackPath, () => reply({ status: 403 }, 403))
    record('self', d25)
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalled())
    await waitFor(() => expect(textOf(account())).toContain('この操作の権限がありません。必要なら管理者に頼んでください。'))
    hasNoText('確かめたと記録しました', '確かめたと記録されています')
    once(server, 'POST', ackPath, () => reply(null, 401))
    await afterDoublePress()
    record('self', d25)
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalled())
    hasNoText('確かめたと記録しました', '確かめたと記録されています')
  })

  it('記録の応答を待つ間に画面が消えたら（ロックなど）、その後は何も送らない', async () => {
    const server = serveAccount(two())
    const view = show(asIchiro)
    await settle()
    await openAccount()
    const held = holder()
    once(server, 'POST', ackPath, held.hold)
    record('self', d25)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    view.unmount()
    const before = server.calls.length
    await held.deliver(server.answer)
    expect(server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual([])
  })

  it('Enter を押し続けても（キーの繰り返し）、フォーカスが移った先の次の日を、見ないまま記録しない。押し直せば記録できる', async () => {
    const list = two()
    const server = serveAccount(list)
    await showAccount()
    /** ブラウザと同じく、フォーカスのあるボタンは、keydown が止められなければ押される。 */
    const enter = (repeat: boolean) => {
      const at = document.activeElement as HTMLButtonElement
      if (fireEvent.keyDown(at, { key: 'Enter', code: 'Enter', repeat }) && at.tagName === 'BUTTON' && !isDisabled(at)) fireEvent.click(at)
    }
    dayOf('self', d25).button!.focus()
    enter(false)
    await waitFor(() => expect(document.activeElement).toBe(dayOf('self', d24).button))
    await afterDoublePress() // 2度押しを受けない間を過ぎても、キーはまだ押されたまま
    for (let i = 0; i < 5; i++) {
      enter(true)
      await settle()
    }
    expect(acked(server), '押し続けただけで、次の日が記録された').toHaveLength(1)
    expect(list[2]!.acknowledged).toBe(false)
    fireEvent.keyUp(document.activeElement!, { key: 'Enter', code: 'Enter' })
    dayOf('self', d24).button!.focus()
    enter(false)
    await says('完了', `${d24}の1件を確かめたと記録しました（08:53）。`)
    expect(acked(server)).toHaveLength(2)
  })

  it('待つ間に別の操作（パスワードの節を開く）へ移ったら、フォーカスを奪わない', async () => {
    const server = serveAccount(two())
    await showAccount()
    const held = holder()
    once(server, 'POST', ackPath, held.hold)
    record('self', d25)
    fireEvent.click(openPasswordButton()!)
    const field = await within(account()).findByLabelText('今のパスワード')
    field.focus()
    await held.deliver(server.answer)
    await says('完了', `${d25}の2件を確かめたと記録しました（08:53）。`)
    expect(document.activeElement).toBe(field)
  })
})
