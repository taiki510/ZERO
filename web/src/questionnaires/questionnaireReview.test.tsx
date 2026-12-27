// #546（問診の画面）の、PR #1125 のレビューと動作確認で直したことの画面の試験。実装のPRで開発担当が書いた。
// 受入条件の試験は *.acceptance.test.tsx（qa が実装より先に書いた）。ここの場面は、どれもレビューが挙げた手順を写したもの。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import {
  answer, asClerk, asDoctor, asNurse, callsTo, checked, confirmation, entry, footButton, group, image, jst, look, nav, nurse, once, openConfirm, openExam, openQuestionnaire, passMinute, penicillin, problem, questionnaire, reply, run, save, serve, show, unansweredOf,
  type Json, type Server,
} from './testkit.test'

const entries = /\/entries$/
const firstImage = /^\/api\/encounters\/e-1\/questionnaires\/images$/
const main = () => screen.getByRole('main')
const field = (name: string) => screen.getByRole('textbox', { name }) as HTMLInputElement
const type = (target: HTMLElement, value: string) => fireEvent.change(target, { target: { value } })
const reread = () => fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)
const pickAnswer = (name: string, value: string) => fireEvent.click(group(name).getByRole('radio', { name: value }))
const posts = (server: Server) => server.calls.filter((c) => c.method === 'POST')
const answersOf = (body: Json) => (body.answers as Json[]).map((a) => [a.itemId, a.presence ?? null, a.text ?? null])
const attach = () => {
  const file = new File([new Uint8Array([137, 80, 78, 71])], 'kakuu.png', { type: 'image/png' })
  fireEvent.change(document.querySelector('input[type="file"]')!, { target: { files: [file] } })
  return file
}
const declaredLine = () => screen.queryByText('患者の申告：')?.closest('p') ?? null
const openPrescriptions = () => fireEvent.click(within(screen.getByRole('tablist', { name: '指示の面' })).getByRole('tab', { name: /^処方/ }))
/** 書き写しを直した後の問診。 */
function rewritten(q: Json, answers: readonly Json[], at: string): Json {
  const versionNumber = Number((q.entry as Json | null)?.versionNumber ?? 0) + 1
  return {
    ...q, changeNumber: Number(q.changeNumber) + 1, entry: entry(answers, { versionNumber, enteredAt: jst(at), enteredBy: nurse }), unansweredStandardKinds: unansweredOf(answers), lastChangeKind: 'entry_saved', lastChangedAt: jst(at),
  }
}
/** 別の職員が、この受付の問診を、番号の小さい別の問診に替えた後（確認済み）。 */
const replaced = () => questionnaire('q-2', [answer('allergies', 'no')], { changeNumber: 2, linkNumber: 2, lastChangeKind: 'linked', lastChangedAt: jst('10:31'), confirmation: confirmation('confirmed', 2, [answer('allergies', 'no')]) })

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
})

describe('HZ-006・HZ-605（セキュリティ M1）：自分が書き込んだ番号は、その問診にだけ当てる。別の問診に替わったら、番号が小さくても知らせる', () => {
  const saved = async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { changeNumber: 9 }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    type(await screen.findByRole('textbox', { name: '主訴' }), 'だるい')
    save()
    await screen.findByText(/書き写しを保存しました/)
    return server
  }

  it('保存の後、書きかけがないとき：60秒の読み直しで、変わったことを知らせる', async () => {
    const server = await saved()
    server.at['e-1'].questionnaire = replaced()
    await passMinute()
    expect(await screen.findByText('問診が変わりました（10:31、結び付けた）。最新の内容を表示しています。')).toBeTruthy()
    expect(checked('アレルギー')).toEqual(['なし'])
  })

  it('保存の後、書きかけがあるとき：この受付から取り消されたと知らせ、入力を残したまま保存を止め、別の問診の確認の状態を出さない', async () => {
    const server = await saved()
    type(field('主訴'), 'のどが渇く')
    server.at['e-1'].questionnaire = replaced()
    server.at['e-1'].unlinked = [{ questionnaireId: 'q-1', unlinkedAt: jst('10:31'), unlinkedBy: nurse, reason: '架空の理由' }]
    const before = posts(server).length
    await passMinute()
    expect(await screen.findByText(/この問診は、この受付から取り消されました（架空 看子、10:31）。入力は画面に残していますが、保存できません。/)).toBeTruthy()
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    expect(screen.queryByRole('region', { name: '確認の状態' })).toBeNull()
    save()
    expect(posts(server)).toHaveLength(before)
  })

  it('自分で取り消した後に別の職員が番号の小さい問診を結び付け、さらに直したときも、どちらも知らせる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { changeNumber: 9 }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.click(await screen.findByRole('button', { name: '結び付けを取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: /結び付けを取り消す/ })
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(run(dialog, '結び付けを取り消す'))
    await screen.findByText(/結び付けを取り消しました/)
    server.at['e-1'].questionnaire = replaced()
    await passMinute()
    expect(await screen.findByText(/問診が変わりました（10:31、結び付けた）/)).toBeTruthy()
    server.at['e-1'].questionnaire = rewritten(server.at['e-1'].questionnaire, penicillin, '10:32')
    await passMinute()
    expect(await screen.findByText(/問診が変わりました（10:32、書き写しを直した）/)).toBeTruthy()
  })
})

describe('HZ-614（コード M1・臨床安全 M1）：「なし」と薬の名前が一緒に残らない', () => {
  it('「なし」を選んで詳細を書くと、理由を出して保存を止める。「あり」に直すと、詳細を保ったまま保存できる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', []) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByRole('textbox', { name: '主訴' })
    pickAnswer('アレルギー', 'なし')
    type(group('アレルギー').getByRole('textbox'), 'ペニシリン（発疹）')
    expect(group('アレルギー').getByText('「なし」なのに詳細が入っています。選びを直すか、詳細を消してください。')).toBeTruthy()
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    pickAnswer('アレルギー', 'あり')
    save()
    await screen.findByText(/書き写しを保存しました/)
    expect(callsTo(server, 'POST', entries).map((c) => answersOf(c.body))).toEqual([[['item-allergies', 'yes', 'ペニシリン（発疹）']]])
  })

  it('画面を通らずに保存された詳細つきの「なし」は、処方の面に中身ごと出す（詳細のない「なし」は出さない）', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', [answer('allergies', 'no', 'ペニシリン（発疹）')]) })
    show(asDoctor)
    await openExam('e-1')
    openPrescriptions()
    await waitFor(() => expect(declaredLine()?.textContent).toContain('なし　ペニシリン（発疹）'))
    server.at['e-1'].questionnaire = rewritten(server.at['e-1'].questionnaire!, [answer('allergies', 'no')], '10:31')
    await passMinute()
    await waitFor(() => expect(declaredLine()).toBeNull())
  })
})

describe('HZ-625（コード M2）：保存し終えた古い申告が、「保存していない入力」としてよみがえらない', () => {
  it('保存は届いたが応答がない → ［読み直す］ → 看護師が直す → ［読み直す］ → 主訴だけを保存すると、アレルギーは看護師が直した内容で送る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', [answer('chief_complaint', null, 'のどが渇く')]) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByRole('textbox', { name: '主訴' })
    pickAnswer('アレルギー', 'なし')
    once(server, 'POST', entries, () => {
      server.at['e-1'].questionnaire = rewritten(server.at['e-1'].questionnaire!, [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')], '10:30')
      return Promise.reject(new TypeError('offline'))
    })
    save()
    await screen.findByText(/書き写しを保存できたか確かめられませんでした。入力は残っています。/)
    reread()
    await waitFor(() => expect(footButton('書き写しを保存する').disabled).toBe(true))

    server.at['e-1'].questionnaire = rewritten(server.at['e-1'].questionnaire!, [...penicillin, answer('chief_complaint', null, 'のどが渇く')], '10:31')
    reread()
    await waitFor(() => expect(checked('アレルギー')).toEqual(['あり']))
    type(field('主訴'), 'だるい')
    save()
    await screen.findByText(/書き写しを保存しました/)
    expect(answersOf(callsTo(server, 'POST', entries).at(-1)!.body).slice(0, 1)).toEqual([['item-allergies', 'yes', penicillin[0]!.text]])
  })
})

describe('17.3・17.12（画面2・3）：フォーカスの行き先', () => {
  it('変更ありの問診は、未入力の欄があっても「確認済みのあとの変更」の見出しから始まる', async () => {
    serve({ 'e-1': questionnaire('q-1', [answer('allergies', 'no')], { changeNumber: 4, confirmation: confirmation('changed-after-confirmation', 3, penicillin) }) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(document.activeElement?.textContent).toMatch(/^確認済みのあとの変更/))
    expect(document.activeElement?.tagName).toMatch(/^H\d$/)
  })

  const open = async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(footButton('確認済みにする').disabled).toBe(false))
    // ブラウザは、押したボタンが押せなくなると（履歴を読む間）フォーカスを body に落とす。jsdom は落とさないので、開く前に落としておく
    ;(document.activeElement as HTMLElement).blur()
    return { server, dialog: await openConfirm() }
  }
  it.each([
    ['［やめる］', (dialog: HTMLElement) => fireEvent.click(run(dialog, 'やめる'))],
    ['Esc', (dialog: HTMLElement) => fireEvent.keyDown(dialog, { key: 'Escape' })],
  ])('［確認済みにする］の窓を %s で閉じると、フォーカスは［確認済みにする］に戻る', async (_, close) => {
    const { dialog } = await open()
    close(dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(footButton('確認済みにする')))
  })
  it('確認の結果が分からない窓を［閉じる］で閉じると、フォーカスは残っている知らせに移る', async () => {
    const { server, dialog } = await open()
    once(server, 'POST', /\/confirmations$/, () => Promise.reject(new TypeError('offline')))
    fireEvent.click(run(dialog, '確認済みにする'))
    fireEvent.click(await within(dialog).findByRole('button', { name: '閉じる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement?.textContent).toMatch(/確認済みにできたか確かめられませんでした。/))
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('HZ-610・UI-4-2（画面6）：確認済みにする窓でも、「未入力」は枠つきの印で出し、患者の答えと同じ素の文字にしない', () => {
  it('答えのない項目は印、答えのある項目は素の文字', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    const marks = within(dialog).getAllByText(/^未入力/)
    expect(marks).toHaveLength(unansweredOf(penicillin).length)
    for (const m of marks) expect(m.className).toMatch(/unanswered/)
    expect(within(dialog).getByText(/ペニシリン/).className).not.toMatch(/unanswered/)
  })
})

describe('HZ-610（画面7。17.6・17.8・17.9）：中身のない問診を、確認待ち・未入力と読ませない', () => {
  it('診察画面のまとまりは「問診票（中身なし）」だけを出し、処方の面に申告の行を出さない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', null) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toBe('問診（患者の申告）問診票（中身なし）。画像も書き写しもありません。問診の画面を開く'))
    openPrescriptions()
    expect(declaredLine()).toBeNull()
    // 画像が1枚付くと、確認待ち・未入力として出る
    server.at['e-1'].questionnaire = questionnaire('q-1', null, { changeNumber: 4, images: [image('img-a')] })
    await passMinute()
    await waitFor(() => expect(area.textContent).toContain('未確認'))
    expect(area.textContent).toContain('未入力')
    expect(declaredLine()?.textContent).toContain('未入力')
  })

  it('画面Q の見出しの行と左の列にも「未確認」と出さない', async () => {
    serve({ 'e-1': questionnaire('q-1', null) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('問診票（中身なし）。画像も書き写しもありません。')
    expect(nav().getByRole('button', { name: /^問診/ }).textContent).toBe('問診（中身なし）')
    expect(screen.queryByRole('region', { name: '確認の状態' })).toBeNull()
    expect(within(screen.getByRole('region', { name: '問診' })).queryByText(/未確認/)).toBeNull()
  })

  it('一度確認済みにした後で空になった問診は「未確認（変更あり）」のまま（画像が取り除かれたことを隠さない）。診察を始めた後の変更の印も残る', async () => {
    serve({ 'e-1': questionnaire('q-1', null, { changeNumber: 5, lastChangeKind: 'image_removed', changeTiming: 'after-examination-started', confirmation: confirmation('changed-after-confirmation', 3, [], { confirmedEntryVersionNumber: null, confirmedEntryEnteredBy: null }) }) })
    show(asDoctor)
    const area = await openExam('e-1')
    await waitFor(() => expect(area.textContent).toContain('未確認（変更あり）'))
    expect(area.textContent).not.toContain('中身なし')
    expect(area.textContent).toContain('診察を始めた後に問診が変わりました')
  })
})

describe('REQ-102 の1・HZ-610（動作確認 M1。6.2a）：問診のない受付への最初の添付は、作成と添付を1つの要求で送る', () => {
  const start = async () => {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    return server
  }
  /** 新しい口の答え：問診と画像ができる。 */
  const made = (server: Server) => () => {
    server.at['e-1'].questionnaire = questionnaire('q-made', null, { changeNumber: 2, images: [image('img-made')], lastChangeKind: 'image_attached' })
    return reply({ questionnaireId: 'q-made', imageId: 'img-made', changeNumber: 2, width: 1240, height: 1754, mediaType: 'image/png' }, 201)
  }
  const query = { patientId: 'p-1', kind: 'questionnaire', requestId: expect.any(String) as string }

  it('要求は受付を名指しした1つだけで、ファイルをそのまま送り、添付した画像を読み直して出す', async () => {
    const server = await start()
    once(server, 'POST', firstImage, made(server))
    const file = attach()
    await screen.findByText(/画像を添付しました/)
    await look(1)
    expect(posts(server).map((c) => c.path)).toEqual(['/api/encounters/e-1/questionnaires/images'])
    expect(Object.fromEntries(posts(server)[0]!.query)).toEqual(query)
    expect(posts(server)[0]!.raw).toBe(file)
  })

  it.each([
    [415, 'questionnaire-image-format-unsupported', /この形式の画像は添付できません。/],
    [413, 'questionnaire-image-too-large', /画像が 5 MB を超えています。/],
    [422, 'questionnaire-image-unreadable', /画像を読み取れませんでした。/],
    [422, 'questionnaire-image-dimensions-too-large', /画像が大きすぎます/],
    [400, 'questionnaire-image-empty', /選んだファイルが空です。/],
  ])('断られた画像（%i %s）は理由を出し、「この受付に問診はありません。」のまま、ほかの要求を送らない', async (status, code, text) => {
    const server = await start()
    once(server, 'POST', firstImage, () => problem(status, code))
    attach()
    await screen.findByText(text)
    expect(screen.getByText('この受付に問診はありません。')).toBeTruthy()
    expect(posts(server)).toHaveLength(1)
  })

  it('結果が分からないときの［添付されたか確かめる］は、同じ要求（requestId・患者・受付・種類・ファイル）を送り直す', async () => {
    const server = await start()
    once(server, 'POST', firstImage, () => Promise.reject(new TypeError('offline')))
    attach()
    const check = await screen.findByRole('button', { name: '添付されたか確かめる' })
    once(server, 'POST', firstImage, made(server))
    fireEvent.click(check)
    await screen.findByText(/画像を添付しました/)
    const [a, b] = posts(server)
    expect(posts(server)).toHaveLength(2)
    expect([b!.path, String(b!.query), b!.raw]).toEqual([a!.path, String(a!.query), a!.raw])
  })

  it('別の職員が先に問診を始めていたら、その問診へ自動で添付せず、読み直して知らせる', async () => {
    const server = await start()
    server.at['e-1'].questionnaire = questionnaire('q-1', penicillin)
    once(server, 'POST', firstImage, () => problem(409, 'encounter-has-questionnaire', { questionnaireId: 'q-1' }))
    attach()
    await screen.findByText(/この受付には、別の職員が先に始めた問診があります。/)
    await act(async () => void (await vi.advanceTimersByTimeAsync(100)))
    expect(posts(server)).toHaveLength(1)
    expect(within(main()).queryByText(/画像を添付しました/)).toBeNull()
    expect(checked('アレルギー')).toEqual(['あり'])
  })
})
