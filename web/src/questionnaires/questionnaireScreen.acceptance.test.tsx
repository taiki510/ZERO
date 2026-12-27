// #546（問診の画面。リスクA）の実装前の受入テスト：画面Q の対象の患者、書き写し、添付、取り違えを直す操作、失敗したときの扱い
// （V-QI-02・V-QI-07・V-QI-08。docs/specs/questionnaire-intake.md 17.4・17.5・17.7・17.11）。qa が書いた。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  ack, answer, asClerk, asDoctor, asNurse, callsTo, checked, chooseReason, clerk, confirmation, disabled, entry, footButton, group, holder, history, image, items, jst, look, nurse, once, openConfirm, openExam, openFromReception, openQuestionnaire,
  passMinute, penicillin, problem, questionnaire, reply, run, save, serve, show, shownImages, state, strip, unansweredOf, visits, type Json, type Kind,
} from './testkit.test'

const entries = /\/entries$/
const main = () => screen.getByRole('main')
const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } })
const notEntered = '未入力（まだ書き写していません）'

describe('REQ-102・REQ-204・HZ-001：対象の患者が分かる', () => {
  it('画像の真上の「見比べる患者」に、氏名・カナ・患者ID・生年月日と年齢・性別を出す。読みは今の患者と受付を名指しする', async () => {
    const server = serve({ 'e-2': questionnaire('q-2', penicillin, { images: [image('img-p2')] }) })
    show(asClerk)
    await openQuestionnaire('e-2')
    for (const text of ['栄子', 'エイコ', '0000104', '1971/08/02', '55歳', '女']) expect(strip().textContent).toContain(text)
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    expect(screen.getByRole('img', { name: '問診票の画像 1枚目（添付 09:58 架空 事務子）' })).toBeTruthy()
    for (const c of server.calls.filter((c) => c.path.includes('questionnaire') && c.path !== '/api/questionnaire-items')) {
      expect(c.query.get('patientId'), c.path).toBe('p-2')
      if (c.path.startsWith('/api/questionnaires/')) expect(c.query.get('encounterId'), c.path).toBe('e-2')
    }
  })
})

describe('V-QI-02・HZ-610：未入力を「なし」と出さない（書き写しの面・確認済みにする窓。診察画面は questionnaireExam）', () => {
  it('答えのないアレルギー・服用中の薬は「未入力」で、どのラジオも選ばれていない。「患者の申告」で、アレルギー・服薬の記録は変わらないと書く', async () => {
    serve({ 'e-1': questionnaire('q-1', [answer('chief_complaint', null, 'めまい')]) })
    show(asClerk)
    await openQuestionnaire('e-1')
    for (const name of ['アレルギー', '服用中の薬']) {
      await waitFor(() => expect(group(name).getByText(notEntered)).toBeTruthy())
      expect(checked(name)).toEqual([])
    }
    expect(main().textContent).toContain('アレルギー・服薬の記録は変わりません')
  })

  it('未入力かどうかはサーバーの unansweredStandardKinds で決める：同じ答えで差し替えると、窓の「未入力」が変わる。医療機関に項目がない種類も「未入力」と出す', async () => {
    const only = [answer('chief_complaint', null, 'めまい')]
    const withoutAllergyItem = items.filter((i) => i.standardKind !== 'allergies')
    for (const [unanswered, shown] of [[['allergies', 'current_medications', 'onset'], true], [['current_medications', 'onset'], false]] as [Kind[], boolean][]) {
      const server = serve({ 'e-1': questionnaire('q-1', only, { unansweredStandardKinds: unanswered }) })
      server.items = withoutAllergyItem
      const view = show(asNurse)
      await openQuestionnaire('e-1')
      const dialog = await openConfirm()
      const allergy = within(dialog).queryAllByRole('row', { name: /^アレルギー/ }).map((r) => r.textContent ?? '').join()
      expect(allergy.includes('未入力')).toBe(shown)
      expect(allergy).not.toContain('なし')
      view.unmount()
    }
  })

  it('選んだ項目だけを送り、選んでいない項目を「なし」として送らない。［未入力に戻す］で送る答えから消える。アレルギーの台帳には書かない（REQ-102 の5）', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', null) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(checked('アレルギー')).toEqual([]))
    fireEvent.click(group('アレルギー').getByRole('radio', { name: 'あり' }))
    type(group('アレルギー').getByRole('textbox'), 'ペニシリン（発疹）')
    fireEvent.click(group('服用中の薬').getByRole('radio', { name: 'なし' }))
    fireEvent.click(group('服用中の薬').getByRole('button', { name: '未入力に戻す' }))
    expect(checked('服用中の薬')).toEqual([])
    expect(group('服用中の薬').getByText(notEntered)).toBeTruthy()
    type(chief(), 'のどが渇く')
    save()
    expect(await screen.findByText(/書き写しを保存しました（\d\d:\d\d）。/)).toBeTruthy()
    const [sent] = callsTo(server, 'POST', entries)
    expect(sent!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: 3, requestId: expect.any(String) })
    const answers = (sent!.body.answers as Json[]).map((a) => [a.itemId, a.presence ?? null, a.text ?? null])
    expect(answers).toHaveLength(2)
    expect(answers).toEqual(expect.arrayContaining([['item-allergies', 'yes', 'ペニシリン（発疹）'], ['item-chief_complaint', null, 'のどが渇く']]))
    expect(server.calls.filter((c) => c.method === 'POST' && /allergies|medical-background/.test(c.path))).toEqual([])
    // 保存した後も、服用中の薬は「未入力」のまま
    expect(checked('服用中の薬')).toEqual([])
    expect(state().textContent).toContain('未確認')
  })
})

describe('書き写しの保存が失敗したときの扱い（17.5・17.11）。黙って失う・上書きすることがない', () => {
  it('通信が切れたら入力を残し、同じ内容の送り直しは同じ requestId、内容を変えたら新しい requestId で送る。二度押しでも1回だけ送る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    const held = holder()
    server.first = (c) => (entries.test(c.path) ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), 'だるい')
    const button = footButton('書き写しを保存する')
    fireEvent.click(button)
    fireEvent.click(button)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await held.fail()
    // 応答が届かなかっただけで、サーバーでは保存できているかもしれない。「できなかった」と言い切らない（2026-12-26 の画面の設計の1）
    expect(screen.getByText(/書き写しを保存できたか確かめられませんでした。入力は残っています。/)).toBeTruthy()
    expect(screen.queryByText(/保存できませんでした/)).toBeNull()
    expect(chief().value).toBe('だるい')
    expect(screen.queryByText(/書き写しを保存しました/)).toBeNull()
    save()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await held.fail()
    type(chief(), 'だるい。めまい')
    server.first = () => undefined
    save()
    await screen.findByText(/書き写しを保存しました/)
    const ids = callsTo(server, 'POST', entries).map((c) => c.body.requestId)
    expect(ids).toHaveLength(3)
    expect(ids[1]).toBe(ids[0])
    expect(ids[2]).not.toBe(ids[0])
  })

  it('別の職員が先に変えていたら（409 questionnaire-changed）、誰が・いつ・何をしたかを書き、入力を残し、自動で送り直さない。押し直すと読み直した番号で送る', async () => {
    const q = questionnaire('q-1')
    const server = serve({ 'e-1': q })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), '看護師の書いた主訴')
    server.at['e-1'].questionnaire = { ...q, changeNumber: 4, images: [image('img-new')], lastChangeKind: 'image_attached', lastChangedAt: jst('10:06') }
    save()
    expect(await screen.findByText(/別の職員（架空 事務子）が先に変更しました（10:06、画像を添付した）。最新の内容に読み直しました。あなたの入力は残っています。/)).toBeTruthy()
    expect(chief().value).toBe('看護師の書いた主訴')
    expect(callsTo(server, 'POST', entries)).toHaveLength(1)
    expect(footButton('確認済みにする').disabled).toBe(true)
    save()
    await screen.findByText(/書き写しを保存しました/)
    expect(callsTo(server, 'POST', entries)[1]!.body.expectedChangeNumber).toBe(4)
  })

  it.each(['questionnaire-unlinked', 'questionnaire-context-mismatch'])('編集中にこの受付から取り消されていたら（409 %s）、入力は残すが保存できなくし、結び付け直した先の中身は出さない', async (code) => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), '入力の途中')
    server.at['e-1'] = { questionnaire: null, unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え' }] }
    if (code === 'questionnaire-context-mismatch') server.at['e-2'].questionnaire = questionnaire('q-1', [answer('allergies', 'yes', '架空軟膏Z')], { linkNumber: 2 })
    save()
    expect(await screen.findByText(/この問診は、この受付から取り消されました/)).toBeTruthy()
    expect(chief().value).toBe('入力の途中')
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    expect(main().textContent).not.toContain('架空軟膏Z')
  })

  it('HZ-622：確認済みの問診を直すときは、直す理由を入れるまで保存できず、理由をつけて送る。保存すると「未確認（変更あり）」になる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin) }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(state().textContent).toContain('確認済み'))
    type(chief(), 'だるい')
    const reason = screen.getByRole('textbox', { name: /^直す理由/ })
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    type(reason, '　 ')
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    type(reason, '紙の読み違い')
    save()
    await waitFor(() => expect(state().textContent).toContain('未確認（変更あり）'))
    expect(callsTo(server, 'POST', entries)[0]!.body.correctionReason).toBe('紙の読み違い')
  })

  it('60秒ごとの読み直しで別の職員の変更が届いても、保存していない入力を上書きしない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:00')) })
    const q = questionnaire('q-1')
    const server = serve({ 'e-1': q })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), '入力の途中')
    const other = [answer('chief_complaint', null, '別の職員の主訴')]
    server.at['e-1'].questionnaire = { ...q, changeNumber: 4, entry: entry(other, { versionNumber: 2, enteredBy: nurse }), unansweredStandardKinds: unansweredOf(other), lastChangedAt: jst('10:01') }
    await passMinute()
    await waitFor(() => expect(callsTo(server, 'GET', /\/refresh$/).length).toBeGreaterThan(0))
    expect(chief().value).toBe('入力の途中')
    // 古い番号の入力を、読み直した番号で黙って上書き保存しない：変わったことを知らせてある
    expect(await screen.findByText(/変更しました|変わりました/)).toBeTruthy()
  })
})

describe('読めない・権限がない・問診がないを、別の文で示す（17.11・UI-6-10）', () => {
  it('問診がない受付は「この受付に問診はありません。」、読み込みの失敗は「問診がないのではありません」。［読み直す］で読める', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    show(asClerk)
    await openQuestionnaire('e-2')
    expect(await screen.findByText('この受付に問診はありません。')).toBeTruthy()
    for (const name of ['問診票の画像を添付する', '書き写しだけで始める', '結び付けを待つ問診から選ぶ', '取り除いた画像から移す']) expect(screen.getByRole('button', { name })).toBeTruthy()
    server.first = (c) => (/\/questionnaire$/.test(c.path) ? problem(500, 'internal-error') : undefined)
    await openQuestionnaire('e-1')
    expect(await screen.findByText(/問診を読み込めませんでした。問診がないのではありません。［読み直す］を押してください。/)).toBeTruthy()
    expect(screen.queryByText('この受付に問診はありません。')).toBeNull()
    server.first = () => undefined
    fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
  })

  // 読むだけの職員（管理栄養士）は、受付一覧でなく栄養指導の一覧から入るので、questionnaireDietitian で確かめる
  it('書き込みを 403 で断られたら、完了と出さず、入力を残し、権限がないと書く', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    once(server, 'POST', entries, () => problem(403, 'forbidden'))
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), 'だるい')
    save()
    expect(await screen.findByText(/この操作の権限がありません。/)).toBeTruthy()
    expect(chief().value).toBe('だるい')
    expect(screen.queryByText(/書き写しを保存しました/)).toBeNull()
  })

  it('取消の受付では、書き写し・添付・確認済みにするを押せず、画像の取り除きと結び付けの取消だけできる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    server.status = 'cancelled'
    show(asClerk)
    // 取消の行は受付一覧で隠れる作りがあるので、出ていなければ表示を切り替える
    fireEvent.click(screen.getByRole('button', { name: '受付一覧' }))
    const hidden = screen.queryByRole('checkbox', { name: /取消/ })
    if (hidden !== null && !(hidden as HTMLInputElement).checked) fireEvent.click(hidden)
    await openQuestionnaire('e-1')
    expect(await screen.findByText(/この受付は取消です。画像の取り除きと、結び付けの取消だけできます。/)).toBeTruthy()
    for (const name of ['書き写しを保存する', '確認済みにする']) expect(footButton(name).disabled, name).toBe(true)
    expect(disabled(screen.getByRole('button', { name: '画像を添付する' }))).toBe(true)
    for (const name of ['この画像を取り除く', '結び付けを取り消す']) expect(disabled(screen.getByRole('button', { name })), name).toBe(false)
  })
})

describe('REQ-702・HZ-621（PR #933 の臨床安全 R1・セキュリティ M1）：開く理由を求める設定', () => {
  it('患者を開くときに選んだ理由を、問診の読み・画像・履歴・60秒ごとの読み直しのすべてに付ける。読み直しには openToken も付ける', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')], changeNumber: 4, confirmation: confirmation('changed-after-confirmation', 3, penicillin) }) })
    server.reasonRequired = true
    show(asDoctor)
    await openFromReception('e-1', '問診を開く')
    await chooseReason()
    await waitFor(() => expect(shownImages()).toEqual(['img-a']))
    await passMinute()
    const reads = server.calls.filter((c) => c.method === 'GET' && (/\/questionnaire(\/refresh)?$/.test(c.path) || c.path.startsWith('/api/questionnaires/')))
    for (const path of [/\/questionnaire$/, /\/questionnaire\/refresh$/, /\/content$/, /\/history$/]) expect(reads.filter((c) => path.test(c.path)).length, String(path)).toBeGreaterThan(0)
    for (const c of reads) expect(c.query.get('accessReason'), c.path).toBe('other')
    for (const c of reads.filter((c) => c.path.endsWith('/refresh'))) expect(c.headers.get('X-Zero-Open-Token')).toBe('open-e-1')
  })

  it.each(['画面Q', '診察画面'])('%s：60秒ごとの読み直しが 403（理由が要る）になったら、古い申告を出し続けず、読めなくなったことを知らせる。「問診はありません」とも出さない', async (where) => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin) }) })
    show(asDoctor)
    const area = where === '診察画面' ? await openExam('e-1') : (await openQuestionnaire('e-1'), main())
    const seen = () => `${area.textContent ?? ''}${[...area.querySelectorAll('input,textarea')].map((i) => (i as HTMLInputElement).value).join()}`
    await waitFor(() => expect(seen()).toContain('ペニシリン'))
    server.first = (c) => (/\/questionnaire(\/refresh)?$/.test(c.path) ? problem(403, 'access-reason-required') : undefined)
    await passMinute()
    await waitFor(() => expect(seen()).not.toContain('ペニシリン'))
    expect(area.textContent).not.toContain('確認済み')
    expect(area.textContent).not.toContain('問診はありません')
    expect(within(area).getAllByRole('alert').map((a) => a.textContent).join()).toMatch(/問診/)
    if (where === '診察画面') expect(screen.getByRole('region', { name: '今回の指示' }).textContent).not.toContain('患者の申告：')
  })
})

// ---- 画像の添付 ----

const pickFile = (name = 'scan.png', mime = 'image/png') => {
  const input = document.querySelector('input[type="file"]')
  expect(input, '画像を選ぶ input（type=file）が画面にない').not.toBeNull()
  const file = new File([new Uint8Array(10)], name, { type: mime })
  fireEvent.change(input!, { target: { files: [file] } })
  return file
}

describe('REQ-102 の1・HZ-601：画像を添付する', () => {
  it('ファイルのバイト列をそのまま、患者・受付・変更の番号・種類を付けて送り、保存した画像を読み直して出し、見比べを促す。元のファイルの名前は送らない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', null) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText(/問診票（中身なし）/)
    const file = pickFile('架空春子のスキャン.png')
    expect(await screen.findByText(/画像を添付しました（\d\d:\d\d）。画像の氏名・生年月日を、下の「見比べる患者」と見比べてください。/)).toBeTruthy()
    const [sent] = callsTo(server, 'POST', /\/images$/)
    expect(sent!.raw).toBe(file)
    expect(sent!.headers.get('Content-Type')).toBe('image/png')
    expect(Object.fromEntries(sent!.query)).toEqual({ patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: '3', kind: 'questionnaire', requestId: expect.any(String) })
    await waitFor(() => expect(shownImages()).toHaveLength(1))
    expect(shownImages()[0]).toMatch(/^img-new-/) // 端末のファイルでなく、保存した画像
    expect(decodeURIComponent(server.calls.map((c) => `${c.path}?${c.query}`).join())).not.toContain('架空春子')
  })

  it('問診のない受付では、問診の作成と添付を、今の患者と受付を名指しした1つの要求で送る（6.2a。先に問診だけを作らない）。選んだ種類とファイルをそのまま送り、保存した画像を読み直して出す', async () => {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    fireEvent.click(screen.getByRole('radio', { name: '持参の書類' }))
    const file = pickFile('架空春子のスキャン.png')
    expect(await screen.findByText(/画像を添付しました（\d\d:\d\d）。画像の氏名・生年月日を、下の「見比べる患者」と見比べてください。/)).toBeTruthy()
    const sent = server.calls.filter((c) => c.method === 'POST')
    expect(sent.map((c) => c.path)).toEqual(['/api/encounters/e-1/questionnaires/images'])
    expect(Object.fromEntries(sent[0]!.query)).toEqual({ patientId: 'p-1', kind: 'brought_document', requestId: expect.any(String) })
    expect(sent[0]!.raw).toBe(file)
    expect(sent[0]!.headers.get('Content-Type')).toBe('image/png')
    const made = server.at['e-1'].questionnaire!
    await waitFor(() => expect(shownImages()).toEqual((made.images as Json[]).map((i) => i.imageId)))
    expect(screen.queryByText('この受付に問診はありません。')).toBeNull()
    expect(decodeURIComponent(server.calls.map((c) => `${c.path}?${c.query}`).join())).not.toContain('架空春子')
  })

  it.each([
    [415, 'questionnaire-image-format-unsupported', /この形式の画像は添付できません。JPEG か PNG で添付してください/],
    [413, 'questionnaire-image-too-large', /画像が 5 MB を超えています。/],
    [422, 'questionnaire-image-unreadable', /画像を読み取れませんでした。壊れているか、途中で切れています。/],
    [422, 'questionnaire-image-dimensions-too-large', /画像が大きすぎます/],
    [400, 'questionnaire-image-empty', /ファイルが空/],
  ])('HZ-610：問診のない受付で、断られた最初の画像（%i %s）は、理由を書き、「この受付に問診はありません。」のまま。自動で送り直さず、問診だけを作る要求も出さない。選び直せば、新しい requestId で添付できる', async (status, code, text) => {
    const server = serve()
    once(server, 'POST', /\/images$/, () => problem(status, code))
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    pickFile()
    expect(await screen.findByText(text)).toBeTruthy()
    expect(screen.queryByText(/画像を添付しました/)).toBeNull()
    expect(screen.getByText('この受付に問診はありません。')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '確認の状態' })).toBeNull()
    const posts = () => server.calls.filter((c) => c.method === 'POST')
    expect(posts().map((c) => c.path)).toEqual(['/api/encounters/e-1/questionnaires/images'])

    pickFile()
    await screen.findByText(/画像を添付しました/)
    expect(screen.queryByText(text)).toBeNull()
    expect(posts().map((c) => c.path)).toEqual(Array(2).fill('/api/encounters/e-1/questionnaires/images'))
    expect(posts()[1]!.query.get('requestId')).not.toBe(posts()[0]!.query.get('requestId'))
  })

  it.each([
    [415, 'questionnaire-image-format-unsupported', /この形式の画像は添付できません。JPEG か PNG で添付してください/],
    [413, 'questionnaire-image-too-large', /画像が 5 MB を超えています。/],
    [422, 'questionnaire-image-unreadable', /画像を読み取れませんでした。壊れているか、途中で切れています。/],
    [422, 'questionnaire-image-dimensions-too-large', /画像が大きすぎます/],
    [409, 'questionnaire-image-limit', /この問診の画像は 10枚までです。/],
  ])('断られた画像（%i %s）は、理由と次にすることを書き、画像の枚数・書き写し・確認の状態は変わらない', async (status, code, text) => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    once(server, 'POST', /\/images$/, () => problem(status, code))
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-a']))
    pickFile()
    expect(await screen.findByText(text)).toBeTruthy()
    expect(screen.queryByText(/画像を添付しました/)).toBeNull()
    expect(shownImages()).toEqual(['img-a'])
    expect(chief().value).toBe('のどが渇く')
    expect(callsTo(server, 'POST', /\/images$/)).toHaveLength(1)
  })

  it('添付の途中で通信が切れたら、完了と出さない。［添付されたか確かめる］は同じ requestId で送り、二重に添付しない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    once(server, 'POST', /\/images$/, () => Promise.reject(new TypeError('offline')))
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    pickFile()
    await waitFor(() => expect(within(main()).queryAllByRole('alert').length).toBeGreaterThan(0))
    expect(screen.queryByText(/画像を添付しました/)).toBeNull()
    fireEvent.click(within(main()).getByRole('button', { name: '添付されたか確かめる' }))
    await waitFor(() => expect(callsTo(server, 'POST', /\/images$/)).toHaveLength(2))
    const [first, second] = callsTo(server, 'POST', /\/images$/)
    expect(second!.query.get('requestId')).toBe(first!.query.get('requestId'))
  })
})

// ---- 取り違えを直す ----

describe('V-QI-07・HZ-606：画像を取り除く', () => {
  const open = async () => {
    fireEvent.click(screen.getByRole('button', { name: 'この画像を取り除く' }))
    return screen.findByRole('dialog', { name: '画像を取り除く' })
  }
  const reasons = [/^別の患者のもの/, /^読めない/, /^同じ画像の重複/, /^その他/]

  it('理由の4つは初めは選ばれておらず、選ぶまで押せない。「別の患者のもの」は結果の文と後の扱いを示し、送った後は前の患者の画面から画像が消える', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a'), image('img-b')] }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await look(2)
    const dialog = await open()
    for (const text of ['春子', '0000101', '1958/03/14']) expect(dialog.textContent).toContain(text)
    const radios = reasons.map((name) => within(dialog).getByRole('radio', { name }) as HTMLInputElement)
    expect(radios.map((r) => r.checked)).toEqual([false, false, false, false])
    expect(disabled(run(dialog, '画像を取り除く'))).toBe(true)
    fireEvent.click(radios[0]!)
    expect(dialog.textContent).toContain('この患者の画面からは開けなくなり、移す先を待つ画像の一覧に移ります。')
    expect(dialog.textContent).toContain('ほかの患者の氏名は書かないでください。')
    expect(dialog.textContent).not.toContain('この問診の画像はすべて取り除くことになります')
    expect((within(dialog).getByRole('radio', { name: '移す先を待つ' }) as HTMLInputElement).checked).toBe(true)
    fireEvent.click(run(dialog, '画像を取り除く'))
    await waitFor(() => expect(callsTo(server, 'POST', /\/removal$/)).toHaveLength(1))
    const [sent] = callsTo(server, 'POST', /\/removal$/)
    expect(sent!.path).toBe('/api/questionnaires/q-1/images/img-b/removal') // 見ている2枚目
    expect(sent!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: 3, reasonKind: 'wrong_patient', disposition: 'awaiting_transfer' })
    await waitFor(() => expect(shownImages()).not.toContain('img-b'))
  })

  it('「その他」は理由の文がないと押せない。ほかの種類には disposition を送らない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await look(1)
    const dialog = await open()
    fireEvent.click(within(dialog).getByRole('radio', { name: /^その他/ }))
    expect(disabled(run(dialog, '画像を取り除く'))).toBe(true)
    type(within(dialog).getByRole('textbox'), '白紙だった')
    fireEvent.click(run(dialog, '画像を取り除く'))
    await waitFor(() => expect(callsTo(server, 'POST', /\/removal$/)).toHaveLength(1))
    const [sent] = callsTo(server, 'POST', /\/removal$/)
    expect(sent!.body).toMatchObject({ reasonKind: 'other', reason: '白紙だった' })
    expect(sent!.body.disposition ?? null).toBeNull()
  })

  it('HZ-620：取り除きの応答が届かない間は、理由を選び直せない（選び直した理由を前の requestId で送らない）。窓を閉じて読み直し、別の理由で取り除くときは、新しい requestId を使う', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a'), image('img-b')] }) })
    once(server, 'POST', /\/removal$/, () => Promise.reject(new TypeError('offline')))
    show(asClerk)
    await openQuestionnaire('e-1')
    await look(1)
    let dialog = await open()
    const radio = (name: RegExp) => within(dialog).getByRole('radio', { name }) as HTMLInputElement
    fireEvent.click(radio(/^読めない/))
    fireEvent.click(run(dialog, '画像を取り除く'))
    // 結果が分からない間は、同じ中身で確かめるか、閉じるかだけ（中身が変わると同じ送信にならない。コメント 3-C）
    await within(dialog).findByRole('button', { name: '取り除かれたか確かめる' })
    expect(disabled(radio(/^別の患者のもの/))).toBe(true)
    expect(radio(/^読めない/).checked).toBe(true)
    fireEvent.click(run(dialog, '閉じる'))
    // 読み直すと、画像は残っていた（1回目は通っていない）
    expect(await within(main()).findByText(/画像を取り除けたか確かめられませんでした。［読み直す］を押して、今の状態を見てください。/)).toBeTruthy()
    fireEvent.click(within(main()).getAllByRole('button', { name: '読み直す' })[0]!)
    await waitFor(() => expect(within(main()).queryByText(/画像を取り除けたか確かめられませんでした。/)).toBeNull())
    await look(1)
    dialog = await open()
    fireEvent.click(radio(/^別の患者のもの/))
    fireEvent.click(run(dialog, '画像を取り除く'))
    await waitFor(() => expect(callsTo(server, 'POST', /\/removal$/)).toHaveLength(2))
    const [first, second] = callsTo(server, 'POST', /\/removal$/)
    expect(first!.body.reasonKind).toBe('unreadable')
    expect(second!.body).toMatchObject({ reasonKind: 'wrong_patient', disposition: 'awaiting_transfer' })
    expect(second!.body.requestId).not.toBe(first!.body.requestId)
  })

  it('最後の1枚を「別の患者のもの」にするときは、問診ごとの取消を勧め、［結び付けの取消に進む］で取消の窓へ移る', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await look(1)
    const dialog = await open()
    fireEvent.click(within(dialog).getByRole('radio', { name: /^別の患者のもの/ }))
    expect(dialog.textContent).toContain('この問診の画像はすべて取り除くことになります。')
    fireEvent.click(within(dialog).getByRole('button', { name: '結び付けの取消に進む' }))
    expect(await screen.findByRole('dialog', { name: '問診の結び付けを取り消す' })).toBeTruthy()
  })

  it('履歴では、別の患者のものとして取り除いた画像は事実だけを出し、開く操作を出さず、中身を取りに行かない', async () => {
    const q = questionnaire('q-1', penicillin, { images: [image('img-a')], removedImageCount: 1, misfiledImageCount: 1 })
    const server = serve({ 'e-1': q })
    const plain = history(q)
    server.histories['q-1'] = { ...plain, images: [...(plain.images as Json[]), { ...image('img-other'), removal: { reasonKind: 'wrong_patient', reason: null, disposition: 'awaiting_transfer', removedAt: jst('10:08'), removedBy: clerk, changeNumber: 3 }, transferred: false }] }
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.click(await screen.findByRole('button', { name: '問診の履歴を開く' }))
    expect(await screen.findByText(/別の患者のものとして取り除いた画像です（架空 事務子、10:08）。この患者の画面では開けません。/)).toBeTruthy()
    expect(server.calls.filter((c) => c.path.includes('img-other'))).toEqual([])
    expect(shownImages()).not.toContain('img-other')
  })
})

describe('QI-20 の取消・HZ-605：結び付けを取り消す', () => {
  const open = async () => {
    fireEvent.click(await screen.findByRole('button', { name: '結び付けを取り消す' }))
    return screen.findByRole('dialog', { name: '問診の結び付けを取り消す' })
  }

  it('取り消す受付の患者と、取り消す問診のまとめを出し、理由（空白だけは不可）を入れるまで押せない。取り消した後は「この受付から取り消した問診」だけが残り、画像・書き写しの要素が消える', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-a']))
    const dialog = await open()
    for (const text of ['春子', '0000101', '1958/03/14', '未確認']) expect(dialog.textContent).toContain(text)
    expect(document.activeElement).toBe(run(dialog, 'やめる'))
    expect((within(dialog).getByRole('radio', { name: '結び付け直しを待つ' }) as HTMLInputElement).checked).toBe(true)
    const reason = within(dialog).getByRole('textbox', { name: /^理由/ })
    expect(disabled(run(dialog, '結び付けを取り消す'))).toBe(true)
    type(reason, '　')
    expect(disabled(run(dialog, '結び付けを取り消す'))).toBe(true)
    type(reason, '受付の取り違え')
    fireEvent.click(run(dialog, '結び付けを取り消す'))
    expect(await screen.findByText(/この受付から取り消した問診/)).toBeTruthy()
    expect(callsTo(server, 'POST', /\/unlink$/)[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: 3, reason: '受付の取り違え', disposition: 'awaiting_relink' })
    expect(main().textContent).toContain('架空 看子')
    expect(main().textContent).toContain('受付の取り違え')
    expect(main().textContent).not.toContain('ペニシリン')
    expect(shownImages()).toEqual([])
    expect(screen.queryByRole('group', { name: 'アレルギー' })).toBeNull()
    expect(screen.queryByRole('button', { name: '書き写しを保存する' })).toBeNull()
  })

  it('結果が分からないときは取り消したと言い切らず、送り直しは同じ requestId・同じ内容（1回目が通っていれば 200 で終わる）', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    once(server, 'POST', /\/unlink$/, () => Promise.reject(new TypeError('offline')))
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await open()
    type(within(dialog).getByRole('textbox', { name: /^理由/ }), '受付の取り違え')
    fireEvent.click(run(dialog, '結び付けを取り消す'))
    await waitFor(() => expect(within(document.body).queryAllByRole('alert').length).toBeGreaterThan(0))
    expect(screen.queryByText(/この受付から取り消した問診/)).toBeNull()
    once(server, 'POST', /\/unlink$/, () => {
      server.at['e-1'] = { questionnaire: null, unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え' }] }
      return reply({ changeNumber: 4 })
    })
    fireEvent.click(run(dialog, '取り消されたか確かめる'))
    expect(await screen.findByText(/この受付から取り消した問診/)).toBeTruthy()
    const [first, second] = callsTo(server, 'POST', /\/unlink$/)
    expect(second!.body).toEqual(first!.body)
  })
})

/** 結び付けを待つ問診（7.5）。前の患者は応答にない。 */
const waiting = (questionnaireId: string, images: Json[]) => ({
  list: { questionnaireId, unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え', disposition: 'awaiting_relink', imageCount: images.length, hasEntry: true, changeNumber: 6 },
  detail: {
    questionnaireId, provenance: 'patient-reported', changeNumber: 6, unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え', disposition: 'awaiting_relink',
    entry: entry([answer('current_medications', 'yes', '架空降圧薬Y')]), images, unansweredStandardKinds: ['chief_complaint', 'onset', 'allergies'],
  },
})

describe('V-QI-08（窓の大きさは通し試験）・HZ-607・HZ-608：正しい患者の受付へ結び付け直す・画像を移す', () => {
  it('結び付け先の患者を出し、選んだ問診の画像を全部見てチェックを入れるまで押せない。結び付けた後は「未確認」から始まる', async () => {
    const server = serve()
    const w = waiting('q-9', [image('img-w1'), image('img-w2')])
    server.unlinkedList = [w.list]
    server.unlinkedDetail = { 'q-9': w.detail }
    show(asNurse)
    await openQuestionnaire('e-2')
    fireEvent.click(await screen.findByRole('button', { name: '結び付けを待つ問診から選ぶ' }))
    const dialog = await screen.findByRole('dialog', { name: '問診を結び付ける' })
    for (const text of ['対象の患者（結び付け先）', '栄子', '0000104', '1971/08/02']) expect(dialog.textContent).toContain(text)
    fireEvent.click(await within(dialog).findByRole('option', { name: /受付の取り違え/ }))
    await look(1, dialog)
    // アレルギーは未入力（「なし」でない）
    expect(dialog.textContent).toMatch(/アレルギー（申告）\s*未入力/)
    expect(ack(dialog).disabled).toBe(true)
    expect(dialog.textContent).toContain('まだ見ていない画像があります（2枚目）')
    await look(2, dialog)
    expect(ack(dialog).disabled).toBe(false)
    expect(disabled(run(dialog, '問診を結び付ける'))).toBe(true)
    fireEvent.click(ack(dialog))
    fireEvent.click(run(dialog, '問診を結び付ける'))
    expect(await screen.findByText(/問診を結び付けました（\d\d:\d\d）。確認は引き継がれていません。/)).toBeTruthy()
    const [sent] = callsTo(server, 'POST', /\/questionnaire-links$/)
    expect(sent!.path).toBe('/api/encounters/e-2/questionnaire-links')
    expect(sent!.body).toMatchObject({ patientId: 'p-2', questionnaireId: 'q-9', expectedChangeNumber: 6 })
    expect(state().textContent).toContain('未確認')
  })

  it('別の患者のものとして取り除いた画像を、移す先の患者と見比べてから移す', async () => {
    const server = serve({ 'e-2': questionnaire('q-2', penicillin) })
    server.misfiled = [{ imageId: 'img-m', kind: 'questionnaire', mediaType: 'image/png', width: 1240, height: 1754, removedAt: jst('10:08'), removedBy: clerk, reason: null, disposition: 'awaiting_transfer' }]
    show(asClerk)
    await openQuestionnaire('e-2')
    fireEvent.click(await screen.findByRole('button', { name: '取り除いた画像から移す' }))
    const dialog = await screen.findByRole('dialog', { name: '取り除いた画像を、この問診に移す' })
    for (const text of ['対象の患者（移す先）', '栄子', '0000104', '1971/08/02']) expect(dialog.textContent).toContain(text)
    fireEvent.click(await within(dialog).findByRole('option', { name: /10:08/ }))
    expect(ack(dialog).disabled).toBe(true) // まだ画像が出ていない
    fireEvent.load(await within(dialog).findByRole('img', { name: /移す画像/ }))
    await waitFor(() => expect(ack(dialog).disabled).toBe(false))
    expect(disabled(run(dialog, 'この問診へ移す'))).toBe(true)
    fireEvent.click(ack(dialog))
    fireEvent.click(run(dialog, 'この問診へ移す'))
    await waitFor(() => expect(callsTo(server, 'POST', /\/image-transfers$/)).toHaveLength(1))
    const [sent] = callsTo(server, 'POST', /\/image-transfers$/)
    expect(sent!.path).toBe('/api/questionnaires/q-2/image-transfers')
    expect(sent!.body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2', expectedChangeNumber: 3, sourceImageId: 'img-m' })
  })

  it('窓を開いている間に別の問診を選び直したら、前に選んだ問診の画像が遅れて届いても出さず、見た覚えも持ち越さない（HZ-006）', async () => {
    const server = serve()
    const a = waiting('q-8', [image('img-w8')])
    const b = waiting('q-9', [image('img-w9')])
    server.unlinkedList = [{ ...a.list, reason: '一つ目の理由' }, { ...b.list, reason: '二つ目の理由' }]
    server.unlinkedDetail = { 'q-8': a.detail, 'q-9': b.detail }
    const held = holder()
    server.first = (c) => (c.path.includes('img-w8') ? held.hold(c) : undefined)
    show(asNurse)
    await openQuestionnaire('e-2')
    fireEvent.click(await screen.findByRole('button', { name: '結び付けを待つ問診から選ぶ' }))
    const dialog = await screen.findByRole('dialog', { name: '問診を結び付ける' })
    fireEvent.click(await within(dialog).findByRole('option', { name: /一つ目の理由/ }))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    fireEvent.click(within(dialog).getByRole('option', { name: /二つ目の理由/ }))
    await look(1, dialog)
    fireEvent.click(ack(dialog))
    await held.deliver(0, () => new Response(new Uint8Array(Number(image('img-w8').byteSize)), { status: 200, headers: { 'Content-Type': 'image/png' } }))
    expect(shownImages()).toEqual(['img-w9'])
    // 選び直すと、チェックは外れ、一つ目の画像を見るまで押せない
    fireEvent.click(within(dialog).getByRole('option', { name: /一つ目の理由/ }))
    expect(ack(dialog).checked).toBe(false)
    expect(ack(dialog).disabled).toBe(true)
    expect(visits['e-2'].patientId).toBe('p-2')
  })
})
