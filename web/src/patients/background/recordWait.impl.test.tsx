// #1492 の実装で決めた振る舞いの試験（書き手は開発担当）。書いたものが知らせなしに消えないことの試験は recordWait.acceptance.test.tsx（受入テスト）。
// ここは、受入テストが決めていないところだけ：待つ間・分からない間の止め方と文、送り直しの鍵、窓の中の失敗、消えた件の知らせ、処方元の選び、患者を閉じたときの文。
// 架空の患者・薬だけを使う。
import { act, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../../auth/session'
import { doctor, jst, openFromReception, problem, reply, show, type Call, type Json, type Server } from '../../questionnaires/testkit.test'
import { addressForm, before, change, click, clinicDoctor, clinicNurse, expectLeaveDialog, navButton, openBasics, openHistoryInExam, sectionOf, serveClinic, settle, stay } from '../../shell/unsavedKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const allergy = () => sectionOf(/^アレルギー/)
const medical = () => sectionOf(/^既往歴・他院の処方薬/)
const dialog = () => screen.getByRole('dialog')
const box = (scope: HTMLElement, name: RegExp) => within(scope).getByRole<HTMLInputElement>('textbox', { name })
const button = (scope: HTMLElement, name: string) => within(scope).getByRole<HTMLButtonElement>('button', { name })
const text = () => document.body.textContent
const offline = (): Response => {
  throw new TypeError('offline')
}

async function open(): Promise<Server> {
  const { server } = serveClinic()
  show(clinicNurse)
  await openBasics('e-1')
  await settle()
  return server
}
/** 当てはまる書き込みに、答えを順に返す（尽きたら、ふつうに処理する）。送った本文を返す。 */
function answers(server: Server, path: RegExp, ...list: (() => Response | Promise<Response>)[]): Json[] {
  const sent: Json[] = []
  before(server, (c: Call) => {
    if (c.method !== 'POST' || !path.test(c.path)) return undefined
    sent.push(c.body)
    return list.shift()?.()
  })
  return sent
}
function held() {
  let resolve: (r: Response) => void = () => undefined
  const promise = new Promise<Response>((r) => {
    resolve = r
  })
  return {
    answer: () => promise,
    release: async (r: Response) => {
      await act(async () => resolve(r))
      await settle()
    },
  }
}
/** 窓に戻ったときの自動の読み直し。 */
const reread = async () => {
  vi.setSystemTime(new Date(Date.now() + 60_000))
  fireEvent.focus(window)
  await settle()
}
const newEntries = /\/p-1\/allergies\/entries$/
const newHistory = /\/p-1\/medical-background\/medical-history\/entries$/
const versions = /\/entries\/[^/]+\/versions$/
const retraction = /\/entries\/[^/]+\/retraction$/

const writeAllergy = () => {
  click('＋薬のアレルギーを記録する', allergy())
  change(box(allergy(), /^原因/), '架空鎮痛薬Q')
}
const writeHistory = () => {
  click('＋既往を記録する', medical())
  change(box(medical(), /^病名/), '架空の高血圧')
  change(within(medical()).getByRole('combobox', { name: /^出どころ/ }), 'self_report')
}
const record = async (scope: () => HTMLElement) => {
  click('記録する', scope())
  await settle()
}
const beginCorrection = (symptom: string) => {
  click('直す', allergy())
  change(box(allergy(), /^症状/), symptom)
}

describe('#1492 HZ-110・UI-5-10：応答を待つ間は、送った段・窓の入力を変えられず、わけを書く', () => {
  it.each([
    ['アレルギー', allergy, writeAllergy, newEntries],
    ['既往歴', medical, writeHistory, newHistory],
  ] as const)('%s の記録の段：欄が全部止まり、［やめる］も押せない。別の段は開かず、待っているからだと書く', async (_name, section, fill, path) => {
    const server = await open()
    const gate = held()
    answers(server, path, gate.answer)
    fill()
    await record(section)
    expect(within(section()).getByText('記録しています。終わるまで書き換えられません。')).toBeTruthy()
    for (const b of within(section()).getAllByRole<HTMLInputElement>('textbox')) expect(b.readOnly, b.name).toBe(true)
    for (const s of within(section()).queryAllByRole<HTMLSelectElement>('combobox')) expect(s.disabled).toBe(true)
    expect(button(section(), '記録しています…').disabled).toBe(true)
    expect(button(section(), 'やめる').disabled).toBe(true)
    fireEvent.click(within(section()).getAllByRole('button', { name: /^＋/ })[0]!)
    expect(within(section()).getByText(/送って、結果を待っているので、開いていません/)).toBeTruthy()
    await gate.release(reply({ versionId: 'v', stateEventId: null, recordedBy: doctor }, 201))
    expect(within(section()).queryByRole('button', { name: 'やめる' })).toBeNull()
  })

  it('他院の処方薬の記録の段：処方元の選びも止まる', async () => {
    const server = await open()
    const gate = held()
    answers(server, /\/outside-medications\/entries$/, gate.answer)
    click('＋他院の薬を記録する', medical())
    change(box(medical(), /^薬の名前/), '架空降圧薬R')
    fireEvent.click(within(medical()).getByRole('radio', { name: '市販薬・サプリメント' }))
    change(within(medical()).getByRole('combobox', { name: /^出どころ/ }), 'self_report')
    await record(medical)
    expect(within(medical()).getAllByRole<HTMLInputElement>('radio').map((r) => r.disabled)).toEqual([true, true])
    await gate.release(problem(400, 'validation'))
    expect(within(medical()).getAllByRole<HTMLInputElement>('radio').map((r) => r.disabled)).toEqual([false, false])
  })

  it('取り消しの窓：理由が止まり、［やめる］でも Esc でも閉じない。記録できたか分からなければ、理由を止めたまま、わけと送り直し方を窓の中に書く', async () => {
    const server = await open()
    const gate = held()
    answers(server, retraction, gate.answer)
    click('取り消す', allergy())
    change(box(dialog(), /^取り消す理由/), '架空の聞き違い')
    click('取り消す', dialog())
    await settle()
    expect(box(dialog(), /^取り消す理由/).readOnly).toBe(true)
    expect(button(dialog(), 'やめる').disabled).toBe(true)
    fireEvent.keyDown(dialog(), { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeNull()
    await gate.release(problem(500, 'internal-error'))
    expect(within(dialog()).getByText(/^記録できたかどうか分かりません/)).toBeTruthy()
    expect(screen.getAllByText(/^記録できたかどうか分かりません/)).toHaveLength(1)
    expect(within(dialog()).getByText('記録できたか分かるまで書き換えられません。もう一度［取り消す］を押すと、同じ内容で確かめます（二重には記録されません）。')).toBeTruthy()
    expect(box(dialog(), /^取り消す理由/)).toMatchObject({ readOnly: true, value: '架空の聞き違い' })
    expect(button(dialog(), 'やめる').disabled).toBe(false)
  })

  it('訂正の窓から送っている間は、訂正の段も止まる。窓は［やめる］でも Esc でも閉じない', async () => {
    const server = await open()
    const gate = held()
    answers(server, versions, gate.answer)
    beginCorrection('架空の発疹とかゆみ')
    click('訂正を確かめる', allergy())
    click('訂正する', dialog())
    await settle()
    expect(box(allergy(), /^症状/).readOnly).toBe(true)
    fireEvent.keyDown(dialog(), { key: 'Escape' })
    expect(button(dialog(), 'やめる').disabled).toBe(true)
    await gate.release(problem(409, 'version-conflict'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(box(allergy(), /^症状/)).toMatchObject({ readOnly: false, value: '架空の発疹とかゆみ' })
  })
})

describe('#1492 patient-background.md 13.7（HZ-110。途中で止まった）：記録できたか分からない間は、同じ内容で確かめ直す', () => {
  it.each([
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['400（偽造リクエスト対策。中身を見る前の断り）', () => new Response('', { status: 400 })],
    ['500', () => problem(500, 'internal-error')],
  ] as const)('通信が切れた後の送り直しが %s でも、入力は止めたまま、同じ requestId・同じ中身で送る。受け付けられたら1件で終わる', async (_what, second) => {
    const server = await open()
    const sent = answers(server, newEntries, offline, second)
    writeAllergy()
    await record(allergy)
    expect(within(allergy()).getByText(/^記録できたか分かるまで書き換えられません。もう一度［記録する］を押すと、同じ内容で確かめます/)).toBeTruthy()
    expect(box(allergy(), /^原因/)).toMatchObject({ readOnly: true, value: '架空鎮痛薬Q' })
    await record(allergy)
    expect(box(allergy(), /^原因/).readOnly).toBe(true)
    expect(text()).toMatch(/まだ分かっていません|記録できたかどうか分かりません/)
    await record(allergy)
    expect(sent).toHaveLength(3)
    expect(sent[1]).toEqual(sent[0])
    expect(sent[2]).toEqual(sent[0])
    expect(within(allergy()).queryByRole('textbox')).toBeNull()
  })

  it('入力の誤り（400）と分かれば、直せるように戻す', async () => {
    const server = await open()
    answers(server, newEntries, offline, () => reply({ status: 400, errors: { cause: ['原因を入れてください'] } }, 400))
    writeAllergy()
    await record(allergy)
    await record(allergy)
    expect(box(allergy(), /^原因/).readOnly).toBe(false)
  })

  it('［やめる］で段を閉じて開き直せば、新しい件として書ける（止めたままにしない）', async () => {
    const server = await open()
    const sent = answers(server, newEntries, offline)
    writeAllergy()
    await record(allergy)
    click('やめる', allergy())
    writeAllergy()
    expect(box(allergy(), /^原因/).readOnly).toBe(false)
    await record(allergy)
    expect(sent[1]!.requestId).not.toBe(sent[0]!.requestId)
  })

  it('409 request-id-reused：入力を残し、次は新しい requestId で送る', async () => {
    const server = await open()
    const sent = answers(server, newEntries, () => problem(409, 'request-id-reused'))
    writeAllergy()
    await record(allergy)
    expect(within(allergy()).getByText('記録できませんでした。入力は残っています。最新の内容を確かめて、もう一度［記録する］を押してください。')).toBeTruthy()
    expect(box(allergy(), /^原因/)).toMatchObject({ readOnly: false, value: '架空鎮痛薬Q' })
    await record(allergy)
    expect(sent[1]!.requestId).not.toBe(sent[0]!.requestId)
    expect({ ...sent[1], requestId: '' }).toEqual({ ...sent[0], requestId: '' })
  })

  it('訂正：分からない後に読み直して版が進んでいても、同じ版・同じ中身で送り直す（1回目が記録されていれば、同じ結果が返る）', async () => {
    const server = await open()
    // 1回目は記録されたが、応答が届かない
    const sent: Json[] = []
    const rest = server.first
    server.first = (c) => {
      if (c.method !== 'POST' || !versions.test(c.path)) return rest(c)
      sent.push(c.body)
      if (sent.length > 1) return reply({ versionId: 'again', stateEventId: null, recordedBy: doctor })
      return Promise.resolve(rest(c)!).then(offline)
    }
    beginCorrection('架空の発疹とかゆみ')
    click('訂正を確かめる', allergy())
    click('訂正する', dialog())
    await settle()
    click('やめる', dialog())
    expect(within(allergy()).getByText(/もう一度［訂正を確かめる］を押すと、同じ内容で確かめます/)).toBeTruthy()
    click('訂正を確かめる', allergy())
    click('訂正する', dialog())
    await settle()
    expect(sent).toHaveLength(2)
    expect(sent[1]).toEqual(sent[0])
    expect(within(allergy()).queryByRole('textbox')).toBeNull()
  })
})

/** ほかの職員が、薬のアレルギーを取り消した。 */
const retractedElsewhere = (server: Server) => {
  const rest = server.first
  server.first = (c) => {
    if (c.method === 'GET' && /\/p-1\/allergies/.test(c.path))
      return Promise.resolve(rest(c)!).then(async (r) => {
        const body = (await r.json()) as Json
        return reply({ ...body, categories: (body.categories as Json[]).map((x) => ({ ...x, entries: [], status: 'unconfirmed' })) })
      })
    return rest(c)
  }
}

/** ほかの職員が、既往歴を取り消した。 */
const historyRetractedElsewhere = (server: Server) => {
  const rest = server.first
  server.first = (c) =>
    c.method === 'GET' && /\/p-1\/medical-background/.test(c.path)
      ? Promise.resolve(rest(c)!).then(async (r) => {
          const body = (await r.json()) as Json
          return reply({ ...body, medicalHistory: { ...(body.medicalHistory as Json), entries: [], status: 'unconfirmed' } })
        })
      : rest(c)
}
/** 他院の薬が1件ある患者にしておく（画面を開く前に）。 */
const addOutsideDrug = async (server: Server) => {
  await fetch('/api/patients/p-1/medical-background/outside-medications/entries', {
    method: 'POST',
    body: JSON.stringify({ requestId: 'r-1', patientId: 'p-1', drugName: '架空薬B', dosage: null, prescriber: { kind: 'otc_supplement' }, source: 'self_report' }),
  })
  server.calls.length = 0
}

describe('#1492 patient-background.md 13.7（HZ-110。PR #1543 の必須）：窓から送って記録できたか分からない間は、理由を止め、同じ版・同じ理由で送り直す', () => {
  const sendReason = async () => {
    click('取り消す', allergy())
    change(box(dialog(), /^取り消す理由/), '架空の聞き違い')
    click('取り消す', dialog())
    await settle()
  }

  it('窓を閉じて開き直しても、前の理由のまま止まっていて、わけが出る。版が進んでいても、前と同じ要求を送る', async () => {
    const server = await open()
    const sent = answers(server, retraction, offline)
    await sendReason()
    click('やめる', dialog())
    // その間に、ほかの職員が同じ件を訂正した
    const rest = server.first
    server.first = (c) =>
      c.method === 'GET' && /\/p-1\/allergies/.test(c.path)
        ? Promise.resolve(rest(c)!).then(async (r) => reply(JSON.parse(JSON.stringify(await r.json()).replaceAll('"versionId":"', '"versionId":"new-')) as Json))
        : rest(c)
    await reread()
    click('取り消す', allergy())
    expect(box(dialog(), /^取り消す理由/)).toMatchObject({ readOnly: true, value: '架空の聞き違い' })
    expect(within(dialog()).getByText(/^記録できたか分かるまで書き換えられません。もう一度［取り消す］を押すと、/)).toBeTruthy()
    click('取り消す', dialog())
    await settle()
    expect(sent).toHaveLength(2)
    expect(sent[1]).toEqual(sent[0])
  })

  it.each([
    ['403', () => problem(403, 'forbidden')],
    ['400（中身を見る前の断り）', () => new Response('', { status: 400 })],
  ] as const)('送り直しが %s でも、前の分は分からないままと書き、理由は止めたまま', async (_what, second) => {
    const server = await open()
    answers(server, retraction, offline, second)
    await sendReason()
    click('取り消す', dialog())
    await settle()
    expect(within(dialog()).getByText(/前に送った分を記録できたかどうかは、まだ分かっていません。$/)).toBeTruthy()
    expect(box(dialog(), /^取り消す理由/).readOnly).toBe(true)
  })

  it('入力の誤り（400）で断られたら、記録されていないと分かるので、また書ける', async () => {
    const server = await open()
    answers(server, retraction, offline, () => reply({ status: 400, errors: { reason: ['理由を入れてください'] } }, 400))
    await sendReason()
    click('取り消す', dialog())
    await settle()
    expect(box(dialog(), /^取り消す理由/)).toMatchObject({ readOnly: false, value: '架空の聞き違い' })
    expect(within(dialog()).queryByText(/^記録できたか分かるまで/)).toBeNull()
  })

  it('409 で断られたら、開き直した窓に理由が残り、また書ける', async () => {
    const server = await open()
    answers(server, retraction, offline, () => problem(409, 'version-conflict'))
    await sendReason()
    click('取り消す', dialog())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    click('取り消す', allergy())
    expect(box(dialog(), /^取り消す理由/)).toMatchObject({ readOnly: false, value: '架空の聞き違い' })
  })

  it('「なし（確認済み）」の窓も同じ：出どころを止め、わけを書く', async () => {
    const server = await open()
    const sent = answers(server, /\/none-confirmations$/, offline, () => reply({ versionId: null, stateEventId: 'n-1', recordedBy: doctor }))
    const other = () => within(allergy()).getByRole('row', { name: /^その他/ })
    click('なし（確認済み）を記録する', other())
    change(within(dialog()).getByRole('combobox'), 'self_report')
    click('なし（確認済み）を記録する', dialog())
    await settle()
    expect(within(dialog()).getByRole<HTMLSelectElement>('combobox')).toMatchObject({ disabled: true, value: 'self_report' })
    expect(within(dialog()).getByText(/^記録できたか分かるまで書き換えられません。もう一度［なし（確認済み）を記録する］を押すと、/)).toBeTruthy()
    click('なし（確認済み）を記録する', dialog())
    await settle()
    expect(sent[1]).toEqual(sent[0])
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('分からないまま窓を閉じて離れようとすると、記録できたか分かっていないと確かめる', async () => {
    const server = await open()
    answers(server, retraction, offline)
    await sendReason()
    click('やめる', dialog())
    fireEvent.click(navButton('受付一覧'))
    expect((await expectLeaveDialog('窓を閉じた後')).textContent).toContain('アレルギーを記録できたか分かっていません')
    await stay()
  })

  it('分からないまま閉じた後に件がなくなった：自分の取り消しか、ほかの職員のものか言い切らず、送った理由を見せる。もうできない操作は頼まない', async () => {
    const server = await open()
    answers(server, retraction, offline)
    await sendReason()
    retractedElsewhere(server)
    await reread()
    click('やめる', dialog())
    await settle()
    expect(
      within(allergy()).getByText('「架空抗菌薬K」の取り消しを送りましたが、その内容で記録できたかどうかは分かっていません（ほかの職員か、別の画面で先に記録されたのかもしれません）。履歴で確かめてください。送った内容：理由 架空の聞き違い'),
    ).toBeTruthy()
    expect(text()).not.toContain('もう一度同じ操作をしてください')
    expect(text()).not.toContain('記録していません')
  })
})

describe('#1492 R6（HZ-110）：直していた件・操作しようとしていた件がなくなったら、書いていた中身を見せる', () => {
  it('訂正が断られて（409）件がなくなった：中身を書き、フォーカスをそこへ移す。閉じると消え、フォーカスは節の見出しへ', async () => {
    const server = await open()
    beginCorrection('架空の発疹とかゆみ')
    click('訂正を確かめる', allergy())
    retractedElsewhere(server)
    answers(server, versions, () => problem(409, 'version-conflict')) // 本物のサーバーは、版の照らしを先に見る
    const send = button(dialog(), '訂正する')
    send.focus()
    fireEvent.click(send)
    await settle()
    const note = within(allergy()).getByText(/^「架空抗菌薬K」を直している間に、この記録が取り消されました/)
    expect(note.textContent).toContain('直していた内容は、今の記録に残っていません：原因 架空抗菌薬K　症状 架空の発疹とかゆみ')
    expect(within(allergy()).getByText(/先に記録が変わりました/)).toBeTruthy()
    expect(within(allergy()).queryByText(/入力は残してあります/), '残っていない入力を、残したと書かない').toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    click('この知らせを閉じる', allergy())
    expect(within(allergy()).queryByText(/取り消されました（ほかの職員か/)).toBeNull()
    expect(document.activeElement?.id).toBe('allergy-title')
  })

  it('書き変えていなければ、段を閉じるだけで知らせない', async () => {
    const server = await open()
    click('直す', allergy())
    retractedElsewhere(server)
    answers(server, newEntries, () => problem(409, 'background-entries-present'))
    click('＋薬のアレルギーを記録する', allergy())
    change(within(allergy()).getAllByRole('textbox', { name: /^原因/ }).at(-1)!, '架空鎮痛薬Q')
    await record(allergy)
    expect(within(allergy()).queryByText(/取り消されました（ほかの職員か/)).toBeNull()
    expect(within(allergy()).getAllByRole('textbox', { name: /^原因/ })).toHaveLength(1)
  })

  it('取り消しの理由を入れて送ったら、先に取り消されていた（409）：理由は記録していないと書き、中身を見せる', async () => {
    const server = await open()
    click('取り消す', allergy())
    change(box(dialog(), /^取り消す理由/), '架空の聞き違い')
    retractedElsewhere(server)
    answers(server, retraction, () => problem(409, 'background-entry-retracted'))
    click('取り消す', dialog())
    await settle()
    expect(within(allergy()).getByText('「架空抗菌薬K」の取り消しの理由に入れた内容は、記録していません：架空の聞き違い')).toBeTruthy()
  })
})

describe('#1492 HZ-110・UI-3-8（PR #1543 の必須）：件がなくなった知らせを閉じるまで、離れる・画面を開き直す前に止める', () => {
  it('離れる前の確かめは、どの患者の何の知らせかを書き、「記録していない入力」「もう一度操作」と書かない（戻っても記録できないため）', async () => {
    const server = await open()
    beginCorrection('架空の発疹とかゆみ')
    retractedElsewhere(server)
    await reread()
    fireEvent.click(navButton('受付一覧'))
    const asked = (await expectLeaveDialog('知らせを閉じていない')).textContent
    expect(asked).toMatch(/架空.+さんのアレルギーに、書いていた内容の知らせが残っています（今の記録には入っていないことがあります）。離れると、その内容は読めなくなります。先に、アレルギーの知らせを確かめてください。/)
    expect(asked).not.toMatch(/記録していない入力|もう一度/)
    await stay()
  })

  it('ほかの件の「変わりない」の応答を待つ間に件がなくなり、知らせがまだ出ていないときに離れても、確かめる', async () => {
    const { server } = serveClinic()
    await addOutsideDrug(server)
    show(clinicNurse)
    await openBasics('e-1')
    await settle()
    const row = (name: string) => within(medical()).getByText(name, { exact: false }).closest('li')!
    fireEvent.click(within(row('胃潰瘍')).getByRole('button', { name: '直す' }))
    change(box(medical(), /^補足/), '架空の大事な補足')
    const gate = held()
    answers(server, /\/reconfirmation$/, gate.answer)
    fireEvent.click(within(row('架空薬B')).getByRole('button', { name: '変わりない' }))
    await settle()
    historyRetractedElsewhere(server)
    await reread()
    expect(within(medical()).queryByRole('textbox', { name: /^補足/ }), '段が残っている').toBeNull()
    expect(text()).not.toContain('架空の大事な補足')
    fireEvent.click(navButton('受付一覧'))
    expect((await expectLeaveDialog('待つ間に件がなくなった')).textContent).toContain('書いていた内容の知らせが残っています')
    await stay()
    await gate.release(reply({ versionId: 'v', stateEventId: null, recordedBy: doctor }, 201))
    expect(within(medical()).getByText(/補足：架空の大事な補足/)).toBeTruthy()
  })

  it('診察画面の［状態を戻す］：見えないタブに知らせが残っている間は進まず、どこで何をするかを書く。閉じれば窓が開く', async () => {
    const physician: Session = { ...clinicDoctor, permissions: [...clinicDoctor.permissions, 'record.physician.write'] }
    const { server } = serveClinic()
    before(server, (c) =>
      c.method === 'GET' && c.path === '/api/encounters/e-1'
        ? reply({
            encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-17', acceptedAt: jst('09:55'), department: { id: 'dep-1', code: '01', name: '糖尿病内科' }, attendingPhysician: { staffId: 'd-1', displayName: '架空 一郎' }, visitKind: 'return',
            status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [],
          })
        : undefined)
    show(physician)
    await openFromReception('e-1', '診察画面を開く')
    await openHistoryInExam()
    fireEvent.click(within(medical()).getAllByRole('button', { name: '直す' })[0]!)
    change(box(medical(), /^補足/), '架空の大事な補足')
    fireEvent.click(screen.getByRole('tab', { name: /^検査結果/ }))
    historyRetractedElsewhere(server)
    await reread()
    click('状態を戻す')
    await screen.findByText(/のタブの既往歴・他院の処方薬に、書いていた内容の知らせが残っています.*状態を戻していません。内容を確かめ、［この知らせを閉じる］を押してから、もう一度［状態を戻す］を押してください。$/)
    expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.click(screen.getByRole('tab', { name: /^病名・既往歴/ }))
    expect(within(medical()).getByText(/補足：架空の大事な補足/)).toBeTruthy()
    click('この知らせを閉じる', medical())
    expect(screen.queryByText(/状態を戻していません/)).toBeNull()
    click('状態を戻す')
    expect(await screen.findByRole('dialog')).toBeTruthy()
  })
})

describe('#1492 他院の処方薬：記録の段と直す段を同時に出しても、処方元の選びが混ざらない（HZ-110）', () => {
  it('記録の段で選んだ処方元が、選ばれた表示になる。直す段の選びも変わらない', async () => {
    const { server } = serveClinic()
    await addOutsideDrug(server)
    show(clinicNurse)
    await openBasics('e-1')
    await settle()
    const row = within(medical()).getByText('架空薬B', { exact: false }).closest('li')!
    fireEvent.click(within(row).getByRole('button', { name: '直す' }))
    click('＋他院の薬を記録する', medical())
    const radios = (name: string) => within(medical()).getAllByRole<HTMLInputElement>('radio', { name })
    expect(radios('市販薬・サプリメント').filter((r) => r.checked)).toHaveLength(1)
    const adding = radios('市販薬・サプリメント').find((r) => !r.checked)!
    fireEvent.click(adding)
    expect(radios('市販薬・サプリメント').map((r) => r.checked)).toEqual([true, true])
    const groups = new Set(within(medical()).getAllByRole<HTMLInputElement>('radio').map((r) => r.name))
    expect(groups.size).toBe(2)
  })
})

describe('#1492 コメント1（HZ-110・HZ-006）：基本情報の読み直しに失敗して患者を閉じたら、失われた入力を患者と節の名前で書く', () => {
  const failReload = (server: Server) => {
    let saved = false
    before(server, (c) => {
      if (c.method === 'POST' && c.path === '/api/patients/p-1/demographics-versions') {
        saved = true
        return reply({ versionId: 'v-2', sameKanaAndBirthDatePatientCount: null, recordedAt: jst('10:12') }, 201)
      }
      return saved && c.method === 'GET' && c.path === '/api/patients/p-1' ? problem(500, 'internal-error') : undefined
    })
  }
  const saveAddress = async () => {
    click('住所・電話番号を変更する')
    change(screen.getByLabelText('住所'), '架空県架空市9-9')
    click('保存する', addressForm())
    await waitFor(() => expect(screen.queryByRole('region', { name: '開いている患者' })?.textContent ?? '').not.toContain('架空抗菌薬K'))
    await settle()
  }

  it('記録していない入力（2つの節）', async () => {
    const server = await open()
    writeAllergy()
    writeHistory()
    failReload(server)
    await saveAddress()
    const alert = screen.getAllByRole('alert').map((e) => e.textContent).join()
    expect(alert).toMatch(/架空.+さん（患者ID \d+）のアレルギーに入れていた、記録していない内容は失われました。/)
    expect(alert).toMatch(/さん（患者ID \d+）の既往歴・他院の処方薬に入れていた、記録していない内容は失われました。/)
  })

  it('送った結果が分からないとき：「記録していない」と言い切らず、開き直して確かめるよう書く', async () => {
    const server = await open()
    answers(server, newEntries, offline)
    writeAllergy()
    await record(allergy)
    failReload(server)
    await saveAddress()
    const alert = screen.getAllByRole('alert').map((e) => e.textContent).join()
    expect(alert).toMatch(/のアレルギーは、送った内容を記録できたか分からないまま、入力が失われました。開き直して、記録されているかを確かめてください。/)
    expect(alert).not.toContain('記録していない内容')
  })

  it('件がなくなった知らせを閉じていないとき：その知らせが失われたと書く', async () => {
    const server = await open()
    beginCorrection('架空の発疹とかゆみ')
    retractedElsewhere(server)
    await reread()
    failReload(server)
    click('住所・電話番号を変更する')
    change(screen.getByLabelText('住所'), '架空県架空市9-9')
    click('保存する', addressForm())
    await waitFor(() => expect(screen.getAllByRole('alert').map((e) => e.textContent).join()).toMatch(/さん（患者ID \d+）のアレルギーに出ていた、書いていた内容の知らせは失われました。開き直して、今の記録を確かめてください。/))
  })

  it('入力がなければ、失われたとは書かない', async () => {
    const server = await open()
    failReload(server)
    await saveAddress()
    expect(screen.getAllByRole('alert').map((e) => e.textContent).join()).not.toContain('失われました')
  })
})
