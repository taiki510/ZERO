// #546（問診の画面。リスクA）の実装前の受入テスト：診察画面の問診のまとまりと、処方の面の申告の行（V-QI-02・V-QI-04。docs/specs/questionnaire-intake.md 17.8・17.9）。qa が書いた。
// 1366×660 での見え方（V-03・V-QI-11）は画面の試験では測れないので、通し試験（web/e2e/questionnaire.e2e.ts）で見る。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  answer, asDoctor, callsTo, confirmation, entry, image, jst, nurse, openExam, passMinute, penicillin, problem, questionnaire, segment, serve, show, shownImages, unansweredOf, type Json, type Kind,
} from './testkit.test'

const orders = () => screen.getByRole('region', { name: '今回の指示' })
/** 処方の面の申告の行（「患者の申告：」から後ろ）。なければ null。 */
const declared = (): string | null => {
  const text = orders().textContent ?? ''
  const from = text.indexOf('患者の申告：')
  return from < 0 ? null : text.slice(from, from + 80)
}
const allergy = (presence: 'yes' | 'no' | 'unknown', text: string | null = null) => [answer('allergies', presence, text), answer('chief_complaint', null, 'のどが渇く')]
const none = [answer('chief_complaint', null, 'のどが渇く')]

describe('QI-20・REQ-102 の3・4：診察画面に「患者の申告」として、確かめた職員・日時つきで出る', () => {
  it('まとまりに、本日・確認の状態・アレルギー・服用中の薬・主訴の申告と、確かめた職員・日時が出る。台帳のアレルギー（架空抗菌薬K）と混ざらない', async () => {
    // 時計を受付の日に合わせる（問診を書いた日が今日のときだけ「本日」と書く。#1071）
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')], confirmation: confirmation('confirmed', 3, penicillin) }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('ペニシリン（発疹）'))
    expect(area.textContent).toContain('本日')
    expect(area.textContent).toContain('確認済み')
    expect(area.textContent).not.toContain('未確認')
    expect(segment(area, '主訴（申告）')).toContain('のどが渇く')
    expect(area.textContent).toMatch(/架空 看子（看護師）/)
    expect(area.textContent).toContain('10:04')
    expect(area.textContent).not.toContain('架空抗菌薬K')
    expect(area.querySelectorAll('input,textarea')).toHaveLength(0) // 読むだけ
  })

  it('問診のない受付（P2）では「この受付に問診はありません。」、読めないときは「問診がないのではありません」で、P1 の問診は出ない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asDoctor)
    let area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('ペニシリン'))
    area = await openExam('e-2')
    await waitFor(() => expect(area.textContent).toContain('この受付に問診はありません。'))
    expect(area.textContent).not.toContain('ペニシリン')
    expect(declared()).toBeNull()
    expect(shownImages()).toEqual([])
    server.first = (c) => (/\/questionnaire$/.test(c.path) ? problem(500, 'internal-error') : undefined)
    area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('問診を読み込めませんでした。問診がないのではありません。'))
    expect(area.textContent).not.toContain('この受付に問診はありません')
  })

  it('［問診票を見る］の窓は対象の患者と画像・書き写しを出し、書き込む操作がない。患者を切り替えると窓も画像も残らない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asDoctor)
    const area = await openExam('e-1')
    expect(callsTo(server, 'GET', /\/content$/)).toEqual([]) // まとまりだけでは画像を読まない
    fireEvent.click(await within(area).findByRole('button', { name: '問診票を見る' }))
    const dialog = await screen.findByRole('dialog', { name: '問診票を見る' })
    for (const text of ['春子', '0000101', '1958/03/14', 'ペニシリン（発疹）']) expect(dialog.textContent).toContain(text)
    await waitFor(() => expect(shownImages()).toEqual(['img-a']))
    for (const name of ['確認済みにする', '書き写しを保存する', 'この画像を取り除く', '結び付けを取り消す']) expect(within(dialog).queryByRole('button', { name }), name).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: '閉じる' }))
    await openExam('e-2')
    expect(screen.queryByRole('dialog', { name: '問診票を見る' })).toBeNull()
    expect(shownImages()).toEqual([])
  })
})

describe('V-QI-02・HZ-610：まとまりと処方の面でも、未入力を「なし」と出さず、サーバーの unansweredStandardKinds で決める', () => {
  it('答えのないアレルギー・服用中の薬は「未入力」', async () => {
    serve({ 'e-1': questionnaire('q-1', none) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(segment(area, 'アレルギー（申告）')).toContain('未入力'))
    for (const label of ['アレルギー（申告）', '服用中の薬（申告）']) {
      expect(segment(area, label)).toContain('未入力')
      expect(segment(area, label)).not.toContain('なし')
    }
    expect(declared()).toMatch(/アレルギー\s*未入力/)
    expect(declared()).not.toContain('なし')
  })

  it('同じ答えのまま unansweredStandardKinds だけを差し替えると、「未入力」の表示が変わる（画面が答えの一覧から推し量らない）', async () => {
    serve({ 'e-1': questionnaire('q-1', none, { unansweredStandardKinds: ['current_medications', 'onset'] satisfies Kind[] }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('のどが渇く'))
    expect(area.textContent).not.toMatch(/アレルギー（申告）\s*未入力/)
    expect(area.textContent).not.toMatch(/アレルギー（申告）\s*なし/)
    expect(segment(area, '服用中の薬（申告）')).toContain('未入力')
  })
})

describe('HZ-610（17.6・17.8・17.9）：画像も書き写しもない問診を、紙の問診票が確認待ちであるとも、アレルギーが未入力であるとも読ませない', () => {
  it('未確認で中身がない：まとまりは「問診票（中身なし）」で、「未確認」「未入力」が出ず、処方の面に申告の行が出ない', async () => {
    serve({ 'e-1': questionnaire('q-1', null) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('問診票（中身なし）'))
    for (const text of ['未確認', '未入力', 'この受付に問診はありません']) expect(area.textContent).not.toContain(text)
    expect(declared()).toBeNull()
  })

  it('対になる場合：画像が1枚あれば、書き写しがなくても「未確認」「アレルギー 未入力」が両方の面に出る', async () => {
    serve({ 'e-1': questionnaire('q-1', null, { images: [image('img-a')] }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('未確認'))
    expect(segment(area, 'アレルギー（申告）')).toContain('未入力')
    expect(area.textContent).not.toContain('中身なし')
    expect(declared()).toMatch(/アレルギー\s*未入力/)
    expect(declared()).toContain('未確認')
  })
})

describe('V-QI-04・HZ-614：処方の面の申告の行を出す条件（17.9 の表の行ごと）', () => {
  const was = (answers: Json[]) => confirmation('changed-after-confirmation', 2, answers)
  const same = (answers: Json[]) => confirmation('confirmed', 3, answers)

  it.each([
    ['あり（未確認）', allergy('yes', 'ペニシリン'), undefined, [/アレルギー\s*あり/, /ペニシリン/, /未確認/]],
    ['あり（確認済み）', allergy('yes', 'ペニシリン'), same(allergy('yes', 'ペニシリン')), [/アレルギー\s*あり/, /確認済み/]],
    ['分からない', allergy('unknown'), undefined, [/アレルギー\s*分からない/, /未確認/]],
    ['未入力', none, undefined, [/アレルギー\s*未入力/, /未確認/]],
    ['未入力（確認済みの時点は あり）', none, was(allergy('yes', 'ペニシリン')), [/アレルギー\s*未入力/, /確認済みの時点は\s*あり/]],
    ['なし（確認済みの時点は あり）', allergy('no'), was(allergy('yes', 'ペニシリン')), [/アレルギー\s*なし/, /未確認（変更あり）/, /確認済みの時点は\s*あり/]],
    ['なし（確認済みの時点は 分からない）', allergy('no'), was(allergy('unknown')), [/アレルギー\s*なし/, /確認済みの時点は\s*分からない/]],
  ])('出す：%s', async (_, answers, confirmed, texts) => {
    serve({ 'e-1': questionnaire('q-1', answers, confirmed === undefined ? {} : { confirmation: confirmed }) })
    show(asDoctor)
    await openExam('e-1')
    await waitFor(() => expect(declared()).not.toBeNull())
    for (const text of texts) expect(declared()).toMatch(text)
    // 台帳の文（帯2と同じ読み）は変わらず、申告は台帳の記録として出ない
    expect(orders().textContent).toContain('アレルギー：あり')
  })

  it.each([
    ['なし（未確認）', undefined],
    ['なし（確認済み）', same(allergy('no'))],
    ['なし（変更あり。確認済みの時点も なし）', was(allergy('no'))],
    ['なし（変更あり。確認済みの時点は 未入力）', was(none)],
  ])('出さない：%s。まとまりには「なし」が出る', async (_, confirmed) => {
    serve({ 'e-1': questionnaire('q-1', allergy('no'), confirmed === undefined ? {} : { confirmation: confirmed }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(segment(area, 'アレルギー（申告）')).toContain('なし'))
    expect(declared()).toBeNull()
    expect(orders().textContent).not.toMatch(/アレルギー\s*なし/)
  })
})

describe('V-QI-04・HZ-408・HZ-611：診察を始めた後の変更が、開き直さずに医師の面へ出る', () => {
  it('60秒ごとの読み直しだけで、「あり」から「なし」への変更が前の値つきで両方の面に出て、履歴の口・人の口・画像を呼ばない。台帳には触れない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    const q = questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin) })
    const server = serve({ 'e-1': q })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('ペニシリン（発疹）'))
    expect(area.textContent).not.toContain('診察を始めた後に問診が変わりました')
    const human = callsTo(server, 'GET', /\/questionnaire$/).length
    const after = allergy('no')
    server.at['e-1'].questionnaire = {
      ...q, changeNumber: 4, entry: entry(after, { versionNumber: 2, enteredAt: jst('10:31') }), unansweredStandardKinds: unansweredOf(after), changeTiming: 'after-examination-started',
      lastChangedAt: jst('10:31'), lastChangeKind: 'entry_saved', confirmation: confirmation('changed-after-confirmation', 3, penicillin),
    }
    await passMinute()
    await waitFor(() => expect(area.textContent).toMatch(/診察を始めた後に問診が変わりました：書き写しを直した（10:31）/))
    expect(area.textContent).toContain('未確認（変更あり）')
    expect(segment(area, 'アレルギー（申告）')).toMatch(/なし.*変わった.*確認済みの時点（10:04）は.*あり：ペニシリン（発疹）/)
    expect(declared()).toMatch(/アレルギー\s*なし/)
    expect(declared()).toMatch(/確認済みの時点は\s*あり/)
    expect(within(area).getAllByRole('status').map((s) => s.textContent).join()).toContain('診察を始めた後に問診が変わりました')
    expect(callsTo(server, 'GET', /\/history$/)).toEqual([])
    expect(callsTo(server, 'GET', /\/content$/)).toEqual([])
    expect(callsTo(server, 'GET', /\/questionnaire$/)).toHaveLength(human)
    expect(callsTo(server, 'GET', /\/refresh$/).filter((c) => c.path.includes('questionnaire')).every((c) => c.headers.get('X-Zero-Open-Token') === 'open-e-1')).toBe(true)
  })

  it.each([
    ['after-examination-finished', 'image_attached', /記録を確定した後に問診が変わりました：画像を添付した（11:02）/],
    ['after-examination-started', 'image_transferred', /診察を始めた後に問診が変わりました：画像を移した（11:02）/],
    ['after-examination-started', 'image_removed', /診察を始めた後に問診が変わりました：画像を取り除いた（11:02）/],
    ['after-examination-started', 'linked', /診察を始めた後に問診が変わりました：結び付けた（11:02）/],
  ])('%s・%s の印は、確認済みにした後も消えない', async (changeTiming, lastChangeKind, text) => {
    serve({ 'e-1': questionnaire('q-1', penicillin, { changeTiming, lastChangeKind, lastChangedAt: jst('11:02'), confirmation: confirmation('confirmed', 3, penicillin, { confirmedAt: jst('11:05'), confirmedByAlsoChanged: true }) }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toMatch(text))
    expect(area.textContent).toContain('書き写しと同じ職員') // V-QI-09：まとまりにも出る
    expect(nurse.displayName).toBe('架空 看子')
  })
})
