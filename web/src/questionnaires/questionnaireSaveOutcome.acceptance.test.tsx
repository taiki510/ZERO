// #546（問診の画面。リスクA）の実装前の受入テスト：書き写しの保存の結果が分からないとき（応答がない・5xx）の後の扱いと、
// 書きかけの間にこの受付から取り消された後の知らせ。期待値は、#546 の【画面の設計】（2026-12-26。「保存の結果が分からないとき、…」）の1と3。qa が書いた。
//   - 届いたか分からない保存を「できなかった」とも「できた」とも言い切らない。次の答えで分かったことだけを書く
//   - 分からないことは、打っても忘れず、別の受付・別の患者には持ち込まない
//   - 取り消された後は、書きかけを残し、続けて押した Enter で消さない
// 架空の患者だけを使う。
import { fireEvent, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { mainText, mulberry32, otherSaves, sentEntries, settle, squeeze } from './itemsKit.test'
import {
  answer, asClerk, clerk, footButton, image, jst, nurse, openQuestionnaire, passMinute, penicillin, problem, questionnaire, reply, save, serve, show, type Call, type Json, type Server,
} from './testkit.test'

const entries = /^\/api\/questionnaires\/([^/]+)\/entries$/
const reads = /^\/api\/encounters\/e-1\/questionnaire$/
const unknownText = '書き写しを保存できたか確かめられませんでした。入力は残っています。'
const askAgain = `${unknownText}通信を確かめて、もう一度［書き写しを保存する］を押してください（二重には保存しません）。`
const askReread = `${unknownText}［読み直す］を押して、今の状態を見てください。`
const sameAsInput = '今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。'
const isSaved = '書き写しは保存されています。'
const detachedText = 'この問診は、この受付から取り消されました（架空 看子、10:12）。入力は画面に残していますが、保存できません。［読み直す］を押すと、入力を捨てて今の状態を出します。'
const noPermission = 'この操作の権限がありません。必要なら管理者に頼んでください。'
const askPrevious = '前の保存ができたかは、［読み直す］で確かめてください。'

const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const type = (value: string) => fireEvent.change(chief(), { target: { value } })
const reread = () => fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
const noticesNow = () => [...document.querySelectorAll<HTMLElement>('[data-kind]')].map((n) => ({ kind: n.dataset.kind, text: squeeze(n.textContent), element: n }))
/** 知らせが、形（エラー・注意・完了・お知らせ）と文のとおりに1つ出るまで待つ。 */
const notice = async (kind: 'error' | 'warning' | 'done' | 'info', text: string) => {
  await waitFor(() => expect(noticesNow().map(({ kind: k, text: t }) => `${k}：${t}`)).toContainEqual(expect.stringMatching(new RegExp(`^${kind}：.*${squeeze(text).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`))))
  return noticesNow().filter((n) => n.kind === kind && n.text.includes(squeeze(text))).map((n) => n.element)
}
const never = (...texts: string[]) => {
  for (const text of texts) expect(mainText()).not.toContain(squeeze(text))
}
const chiefOf = (server: Server) => (((server.at['e-1'].questionnaire?.entry as Json | null)?.answers as Json[] | undefined) ?? []).find((a) => a.standardKind === 'chief_complaint')?.text ?? null
const versionOf = (server: Server) => Number((server.at['e-1'].questionnaire?.entry as Json | null)?.versionNumber ?? 0)

// ---- 保存の口（本物のサーバーの順：結び付けの照らし → requestId → 変更の番号 → 受付の取消。questionnaire-intake.md 6.4） ----

type Step = (call: Call, processed: () => Promise<Response>) => Promise<Response>
/** 届いたが、応答が返らない。 */
const arrived: Step = async (_, processed) => {
  expect((await processed()).status).toBeLessThan(300)
  throw new TypeError('offline')
}
/** 届いていない。 */
const dropped: Step = async () => {
  throw new TypeError('offline')
}
const arrived500: Step = async (_, processed) => {
  expect((await processed()).status).toBeLessThan(300)
  return problem(500, 'internal-error')
}
const dropped503: Step = async () => new Response('<html>503</html>', { status: 503, headers: { 'Content-Type': 'text/html' } })
/** 偽造リクエスト対策の断り（符号がない）。requestId の照らしより前に返る。 */
const forged: Step = async () => reply({ title: 'x', status: 400 }, 400)
const forbidden: Step = async () => problem(403, 'forbidden')

function saving(server: Server): { next: (...steps: Step[]) => void } {
  const prior = new Map<string, { sent: string; made: Json }>()
  const queue: Step[] = []
  const processed = async (c: Call): Promise<Response> => {
    const at = server.at['e-1']
    const id = String(c.body.requestId)
    const sent = JSON.stringify([c.path, { ...c.body, expectedChangeNumber: null }])
    const before = prior.get(id)
    if (c.body.encounterId === 'e-1' && at.questionnaire?.questionnaireId === entries.exec(c.path)![1]) {
      if (before !== undefined) return before.sent === sent ? reply(before.made) : problem(409, 'request-id-reused')
      if (c.body.expectedChangeNumber === at.questionnaire.changeNumber && server.status === 'cancelled') return problem(409, 'encounter-cancelled')
    }
    const r = (await server.answer(c))!
    if (r.status === 201) prior.set(id, { sent, made: (await r.clone().json()) as Json })
    return r
  }
  const other = server.first
  server.first = (c) => {
    if (c.method !== 'POST' || !entries.test(c.path)) return other(c)
    const step = queue.shift()
    return step === undefined ? processed(c) : step(c, () => processed(c))
  }
  return { next: (...steps) => void queue.push(...steps) }
}
/** 問診の読みを、呼ぶたびに n 回だけ失敗させる。 */
const failReads = (server: Server, times = 1) => {
  const before = server.first
  let left = times
  server.first = (c) => (left > 0 && c.method === 'GET' && reads.test(c.path) ? (left--, problem(500, 'internal-error')) : before(c))
}

/** P1 の問診を医事職員が開き、主訴を「だるい」に直したところ。 */
async function draft(over: Json = {}) {
  const server = serve({ 'e-1': questionnaire('q-1', penicillin, over), 'e-2': questionnaire('q-2', [answer('chief_complaint', null, '栄子の主訴')]), 'e-3': questionnaire('q-3', [answer('chief_complaint', null, '再受付の主訴')]) })
  const entry = saving(server)
  show(asClerk)
  await openQuestionnaire('e-1')
  await waitFor(() => expect(chief().value).toBe('のどが渇く'))
  type('だるい')
  return { server, ...entry }
}
/** そこから1回保存して、結果が分からなくなったところ。 */
async function unknown(first: Step, over: Json = {}) {
  const opened = await draft(over)
  opened.next(first)
  save()
  await notice('error', askAgain)
  expect(chief().value).toBe('だるい')
  expect(sentEntries(opened.server)).toHaveLength(1)
  return opened
}
const others = (text: string) => [penicillin[0]!, answer('chief_complaint', null, text)]
const ids = (server: Server) => sentEntries(server).map((b) => b.requestId)

describe('REQ-102：書き写しの保存の結果が分からないとき、「できなかった」とも「保存した」とも言い切らない', () => {
  it.each([
    ['届いたが応答がない', arrived], ['届いていない', dropped], ['届いたが 500', arrived500], ['届く前に 503（本文が読めない）', dropped503],
  ] as const)('%s：同じ文で知らせ、入力を残し、欄は書けるまま。もう一度押すと同じ requestId で送り、保存されるのは1回だけ', async (_, first) => {
    const { server } = await unknown(first)
    never('保存できませんでした', '書き写しを保存しました', isSaved)
    expect(chief().disabled).toBe(false)
    expect(footButton('確認済みにする').disabled).toBe(true)
    save()
    await notice('done', '書き写しを保存しました（')
    never(unknownText, '別の職員')
    expect(ids(server)).toHaveLength(2)
    expect(ids(server)[1]).toBe(ids(server)[0])
    expect([chiefOf(server), versionOf(server)]).toEqual(['だるい', 2])
  })

  it('もう一度押しても応答がなければ、同じ文のまま。入力も残る', async () => {
    const { server, next } = await unknown(arrived)
    next(dropped)
    save()
    await waitFor(() => expect(sentEntries(server)).toHaveLength(2))
    await notice('error', askAgain)
    never('保存できませんでした', '書き写しを保存しました')
    expect(chief().value).toBe('だるい')
    expect(ids(server)[1]).toBe(ids(server)[0])
  })

  it('届いていた保存の後に受付が取り消されても、送り直しは前の保存の答え（200）なので、保存したと知らせる', async () => {
    const { server } = await unknown(arrived)
    server.status = 'cancelled'
    save()
    await notice('done', '書き写しを保存しました（')
    never('保存できませんでした')
    expect(versionOf(server)).toBe(2)
  })
})

describe('REQ-102：送り直しが 200 でも、今の版を書いたのが別の職員なら、自分の書き写しが今の内容だと読ませない', () => {
  it('間に別の職員が書き写しを直していた：注意で、誰が・いつ直したかを書き、欄は今の内容を出す', async () => {
    const { server } = await unknown(arrived)
    otherSaves(server, others('めまい'), '10:31')
    save()
    await notice('warning', 'あなたの書き写しは保存されましたが、その後に別の職員（架空 看子）が書き写しを直しています（10:31）。今の内容を見てください。')
    never('書き写しを保存しました', unknownText)
    expect(chief().value).toBe('めまい')
    expect([chiefOf(server), versionOf(server)]).toEqual(['めまい', 3])
  })

  it('間に別の職員が画像を添付しただけ（書き写しは自分の版のまま）：「書き写しを直しています」と書かず、保存したと知らせる', async () => {
    const { server } = await unknown(arrived)
    const q = server.at['e-1'].questionnaire!
    server.at['e-1'].questionnaire = { ...q, changeNumber: Number(q.changeNumber) + 1, images: [image('img-late', { attachedBy: nurse, attachedAt: jst('10:31') })], lastChangeKind: 'image_attached', lastChangedAt: jst('10:31') }
    save()
    await notice('done', '書き写しを保存しました（')
    never('書き写しを直しています')
  })
})

describe('REQ-102：結果が分からない後の送り直しが断られたとき、読み直した今の内容で分かったことだけを書く', () => {
  it.each([['打たずに', false], ['欄に打った後も忘れず', true]] as const)('403（権限がない）：%s、前の保存ができたかは［読み直す］で確かめるよう書く。読み直すと「書き写しは保存されています。」', async (_, typed) => {
    const { server, next } = await unknown(arrived)
    if (typed) {
      type('だるい。めまい')
      await settle()
      never(unknownText)
      expect(mainText()).toContain('保存していない入力があります。')
    }
    next(forbidden)
    save()
    await notice('error', `${noPermission}${askPrevious}`)
    never('保存できませんでした', '書き写しを保存しました')
    if (typed) type('だるい')
    reread()
    await notice('done', isSaved)
    expect(sentEntries(server)).toHaveLength(2)
    expect(versionOf(server)).toBe(2)
  })

  it('403 でも、前の保存の結果が分かっているときは、「前の保存」のことを書かない', async () => {
    const { next } = await draft()
    next(forbidden)
    save()
    await notice('error', noPermission)
    never(askPrevious, unknownText)
  })

  it('届いていた保存の送り直しが 400（requestId の照らしより前の断り）：今の内容が入力と同じなので、「保存できませんでした」と書かない', async () => {
    const { server, next } = await unknown(arrived)
    next(forged)
    save()
    await notice('info', sameAsInput)
    never('保存できませんでした', unknownText, '保存していない入力があります。')
    expect(chief().value).toBe('だるい')
    expect(versionOf(server)).toBe(2)
  })

  it('届いていない保存の送り直しが 409：間に別の職員が同じ内容を保存していたら、もう一度の保存を頼まない', async () => {
    const { server } = await unknown(dropped)
    otherSaves(server, others('だるい'))
    save()
    await notice('info', sameAsInput)
    never('保存できませんでした', unknownText, 'もう一度［書き写しを保存する］を押してください', '保存していない入力があります。')
    expect([chiefOf(server), versionOf(server)]).toEqual(['だるい', 2])
  })

  it('届いていない保存の送り直しが 409 で、今の内容が入力と違う：「同じです」と書かず、誰が変えたかを書き、入力を残す。別の職員の書き写しを上書きしない', async () => {
    const { server } = await unknown(dropped)
    otherSaves(server, others('めまい'))
    save()
    await notice('warning', '別の職員（架空 看子）が先に変更しました')
    never(sameAsInput, unknownText, '書き写しを保存しました')
    expect(chief().value).toBe('だるい')
    expect(mainText()).toContain('保存していない入力があります。')
    expect([chiefOf(server), versionOf(server)]).toEqual(['めまい', 2])
  })

  it('届いていない保存の送り直しが 409 encounter-cancelled（受付が取り消された）：保存できなかったことを、理由とともに書く', async () => {
    const { server } = await unknown(dropped)
    server.status = 'cancelled'
    save()
    await notice('warning', '保存できませんでした。入力は残っています。この受付は、画面を開いた後に取り消されました。')
    never(sameAsInput, unknownText)
    expect(chief().value).toBe('だるい')
    expect(versionOf(server)).toBe(1)
  })

  it.each([['400', false], ['409', true]] as const)('%s で断られ、読み直しもできない：分からないままだと書き、もう一度の保存でなく［読み直す］を頼む。読めたら、保存されていたことを知らせる', async (_, conflict) => {
    const { server, next } = await unknown(arrived)
    if (conflict) {
      // 中身を変えて保存し（届いていない）、元に戻して保存すると、新しい requestId になり、届いていた1回目のために番号が合わない
      type('めまい')
      next(dropped)
      save()
      await waitFor(() => expect(sentEntries(server)).toHaveLength(2))
      await notice('error', askAgain)
      type('だるい')
    } else next(forged)
    failReads(server)
    save()
    await notice('error', askReread)
    never('保存できませんでした', '書き写しを保存しました', sameAsInput, '通信を確かめて、もう一度［書き写しを保存する］')
    expect(chief().value).toBe('だるい')
    reread()
    await notice('done', isSaved)
    never(unknownText)
    expect(versionOf(server)).toBe(2)
  })
})

describe('REQ-102：結果が分からない後に、保存せず［読み直す］を押したとき', () => {
  it('今の内容が入力と同じ：「書き写しは保存されています。」。送り直さない', async () => {
    const { server } = await unknown(arrived)
    reread()
    await notice('done', isSaved)
    never(unknownText, '保存していない入力があります。')
    expect(chief().value).toBe('だるい')
    expect(sentEntries(server)).toHaveLength(1)
  })

  it('今の内容が入力と違う（届いていなかった）：分からない知らせを消し、「保存されています」と書かず、入力と「保存していない入力があります。」を残す。その後の 403 には「前の保存」を書かない', async () => {
    const { next } = await unknown(dropped)
    reread()
    await waitFor(() => never(unknownText))
    await settle()
    never(unknownText, isSaved, sameAsInput)
    expect(chief().value).toBe('だるい')
    expect(mainText()).toContain('保存していない入力があります。')
    next(forbidden)
    save()
    await notice('error', noPermission)
    never(askPrevious)
  })

  it('読めない：分からない知らせを残す。もう一度押して読めたら、保存されていたことを知らせる', async () => {
    const { server } = await unknown(arrived)
    failReads(server)
    reread()
    await waitFor(() => expect(server.calls.filter((c) => reads.test(c.path))).toHaveLength(2))
    await settle()
    await notice('error', unknownText)
    never(isSaved)
    expect(chief().value).toBe('だるい')
    reread()
    await notice('done', isSaved)
    never(unknownText)
  })
})

describe('REQ-102：409 questionnaire-changed で今の内容が入力と同じなら、押せないボタンを押すよう頼まない（結果が分からない後でなくても）', () => {
  it('別の職員が先に同じ内容を保存していた', async () => {
    const { server } = await draft()
    otherSaves(server, others('だるい'))
    save()
    await notice('info', sameAsInput)
    never('もう一度［書き写しを保存する］を押してください', '保存できませんでした', unknownText)
    expect(versionOf(server)).toBe(2)
  })
})

describe('REQ-204・HZ-006（保存の結果の知らせだけ）：保存の結果が分からないことを、別の患者・同じ患者の別の受付に持ち込まない', () => {
  it.each([['別の患者（架空 栄子）', 'e-2', '栄子の主訴', 'p-2'], ['同じ患者の別の受付', 'e-3', '再受付の主訴', 'p-1']] as const)('%s を開くと、前の知らせも入力も出ず、そこでの 403 に「前の保存」を書かない。送るのは今の患者と受付の分だけ', async (_, key, text, patientId) => {
    const { server, next } = await unknown(arrived)
    await openQuestionnaire(key)
    await waitFor(() => expect(chief().value).toBe(text))
    never(unknownText, isSaved, 'だるい', '保存していない入力があります。')
    type('頭が重い')
    next(forbidden)
    save()
    await notice('error', noPermission)
    never(askPrevious, unknownText)
    const sent = sentEntries(server)
    expect(sent).toHaveLength(2)
    expect(sent[1]).toMatchObject({ patientId, encounterId: key })
    expect(sent[1]!.requestId).not.toBe(sent[0]!.requestId)
  })
})

describe('REQ-204・HZ-605（書きかけの間に取り消された後の知らせだけ）：入力を残し、フォーカスを知らせに置き、続けて押した Enter で入力を消さない', () => {
  const replacement = [answer('allergies', 'yes', '架空軟膏Z'), answer('chief_complaint', null, '別の問診の主訴')]
  /** 別の職員が、この受付から取り消す。replaced なら、別の問診を結び付けるところまで。 */
  const unlink = (server: Server, replaced: boolean) => {
    server.at['e-1'] = {
      questionnaire: replaced ? questionnaire('q-9', replacement, { changeNumber: 9 }) : null,
      unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え' }],
    }
  }
  const situations = [
    ['(a) 保存した', false, true, false], ['(a) 結果が分からない保存を送り直した', false, true, true], ['(b) 60秒の読み直しが届いた', false, false, false],
    ['(c) 別の問診に替わった後に保存した', true, true, false], ['(c) 別の問診に替わり、60秒の読み直しが届いた', true, false, false],
  ] as const
  /** 取り消された知らせを出す。focus は、その直前にフォーカスを置く場所（null は body に落ちたとき）。 */
  const detach = async (replaced: boolean, bySave: boolean, afterUnknown: boolean, focus: (() => HTMLElement) | null) => {
    if (!bySave) vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:13')) })
    const { server } = await (afterUnknown ? unknown(arrived) : draft())
    unlink(server, replaced)
    if (bySave) save()
    // jsdom は、押せなくなった欄からフォーカスを落とさない。ブラウザで起きるとおりに落とす
    if (focus === null) (document.activeElement as HTMLElement | null)?.blur()
    else focus().focus()
    if (!bySave) await passMinute()
    const [element] = await notice('warning', detachedText)
    await settle()
    return { server, element: element! }
  }

  it.each(situations)('%s：注意の形で1つだけ知らせ、フォーカスは［読み直す］でなく知らせに移る。Enter を押しても入力が残る', async (_, replaced, bySave, afterUnknown) => {
    const { server, element } = await detach(replaced, bySave, afterUnknown, null)
    expect(noticesNow().filter((n) => n.kind === 'error').map((n) => n.text)).toEqual([])
    expect(noticesNow().filter((n) => n.text.includes('この受付から取り消されました'))).toHaveLength(1)
    never('保存できませんでした', unknownText, sameAsInput, isSaved)
    const active = document.activeElement as HTMLElement
    expect(active === element || (active !== document.body && active.contains(element) && squeeze(active.textContent) === squeeze(element.textContent)) || element.contains(active), `フォーカスが知らせにない：<${active.tagName}> ${active.textContent?.slice(0, 40)}`).toBe(true)
    expect(active.closest('button')).toBeNull()
    fireEvent.keyDown(active, { key: 'Enter' })
    fireEvent.keyUp(active, { key: 'Enter' })
    await settle()
    expect(chief().value).toBe('だるい')
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    // 替わった先の問診の中身を、書きかけの隣に出さない
    never('架空軟膏Z', '別の問診の主訴')
    expect(sentEntries(server)).toHaveLength((bySave ? 1 : 0) + (afterUnknown ? 1 : 0))
  })

  it.each(situations)('%s：ほかのボタンにフォーカスがあれば、動かさない', async (_, replaced, bySave, afterUnknown) => {
    const back = () => screen.getByRole('button', { name: '受付一覧に戻る' })
    await detach(replaced, bySave, afterUnknown, back)
    expect(document.activeElement).toBe(back())
    expect(chief().value).toBe('だるい')
  })
})

describe('主な防御（保存できたかを偽らない）：主訴の入力・届いて応答のない保存・届いていない保存・ふつうの保存・400 の断り・別の職員の保存・［読み直す］・読み直しの失敗の順番を乱数で入れ替えても、知らせとサーバーの中身が食い違わない（種は 546・1226・8103）', () => {
  it.each([546, 1226, 8103])('種 %i', { timeout: 120_000 }, async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    const { server, next } = await draft()
    const all = ['入力', '前に送った内容に戻す', '届いて応答なし', '届かず応答なし', '保存', '400', '別の職員の保存', '読み直す', '読み直しの失敗'] as const
    type Operation = (typeof all)[number]
    const done = Object.fromEntries(all.map((o) => [o, 0])) as Record<Operation, number>
    const operations: string[] = []
    const lastSent = { chief: null as string | null }
    let unique = 0
    let unsettled = false // 前の保存の結果が、まだ分からない
    let [saidSaved, saidUnknown, saidNot] = [0, 0, 0]
    for (let i = 0; i < 120; i++) {
      const at = () => `種 ${seed}：${operations.join(' → ')}`
      const operation: Operation = pick([...all, '前に送った内容に戻す', '前に送った内容に戻す', '前に送った内容に戻す'])
      const wasUnsettled = unsettled
      const saves = !['入力', '前に送った内容に戻す', '別の職員の保存', '読み直す', '読み直しの失敗'].includes(operation)
      // 保存する操作で、書きかけがなければ、先に書く（飛ばすと、保存の操作が偏って起きなくなる）
      if (saves && footButton('書き写しを保存する').disabled) type(`主訴${++unique}`)
      const before = chief().value
      const versions = versionOf(server)
      if (operation === '入力') type(`主訴${++unique}`)
      else if (operation === '前に送った内容に戻す') {
        if (lastSent.chief === null || lastSent.chief === before) continue
        type(lastSent.chief)
      } else if (operation === '別の職員の保存') otherSaves(server, others(random() < 0.3 ? before : `看護師の主訴${++unique}`))
      else if (operation === '読み直す' || operation === '読み直しの失敗') {
        const count = server.calls.filter((c) => reads.test(c.path)).length
        if (operation === '読み直しの失敗') failReads(server)
        reread()
        await waitFor(() => expect(server.calls.filter((c) => reads.test(c.path)).length, at()).toBeGreaterThan(count))
        if (operation === '読み直す') unsettled = false
      } else {
        const step = { 届いて応答なし: arrived, 届かず応答なし: dropped, 保存: null, 400: forged }[operation]
        // 「届いて応答なし」は、サーバーが断る場面（番号が違う）では起きないので、断られたらその答えを返す
        let answeredBack = true
        next(step === arrived || step === dropped ? async (_, processed) => {
          const r = step === arrived ? await processed() : null
          if (r !== null && r.status >= 300) return r
          answeredBack = false
          throw new TypeError('offline')
        } : step ?? ((_, processed) => processed()))
        const count = sentEntries(server).length
        lastSent.chief = before
        save()
        await waitFor(() => expect(sentEntries(server), at()).toHaveLength(count + 1))
        await settle(30)
        // 答えが返れば（断られても、続く読み直しで）分かる。返らなければ、分からないまま
        unsettled = !answeredBack
      }
      operations.push(operation)
      done[operation]++
      await settle(30)
      const text = mainText()
      const stored = chiefOf(server)
      const now = chief().value
      const has = (s: string) => text.includes(squeeze(s))
      // 書いた内容が、知らせなく消えない：保存・読み直しの後の欄は、書いた内容か、サーバーの今の内容のどちらか
      expect([before, stored], at()).toContain(operation === '入力' || operation === '前に送った内容に戻す' ? before : now)
      // 1回の操作で増える版は、高々1つ
      expect(versionOf(server) - versions, at()).toBeLessThanOrEqual(1)
      if (operation === '別の職員の保存') continue // 画面はまだ知らない
      if (has(isSaved) || has(sameAsInput)) {
        expect(now, at()).toBe(stored)
        saidSaved++
      }
      if (operation === '保存' && has('書き写しを保存しました')) {
        expect([now, stored], at()).toEqual([before, before])
      }
      if (operation === '届いて応答なし' || operation === '届かず応答なし' || operation === '400') {
        never('書き写しを保存しました', isSaved)
        // 答えが返らなかったら、必ず「確かめられませんでした」。言い切らない
        expect(has(unknownText), at()).toBe(unsettled)
        if (unsettled) saidUnknown++
        if (has('保存できませんでした')) {
          // 前の保存の結果が分からないときに言い切ってよいのは、今の内容が入力と違うと分かったときだけ
          expect(unsettled, at()).toBe(false)
          if (wasUnsettled) {
            expect(stored, at()).not.toBe(before)
            saidNot++
          }
        }
      }
      // 分からない知らせが出ているのは、結果の分からない保存が残っているときだけ
      if (has(unknownText)) expect(unsettled, at()).toBe(true)
    }
    for (const o of all) expect(done[o], `「${o}」を一度も行えていない。${operations.join(' → ')}`).toBeGreaterThan(0)
    expect(saidSaved, operations.join(' → ')).toBeGreaterThan(0)
    expect(saidUnknown, operations.join(' → ')).toBeGreaterThan(0)
    expect(saidNot, operations.join(' → ')).toBeGreaterThan(0)
  })
})

describe('試験の部品：保存の口の偽のサーバーが、本物と同じ順（requestId → 変更の番号 → 受付の取消）で答える', () => {
  it('同じ requestId の送り直しは、番号が進んだ後・受付の取消の後でも 200 で前の答え。中身が違えば 409。新しい requestId は、番号、取消の順に断る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    saving(server)
    const send = async (requestId: string, expectedChangeNumber: number, text: string) => {
      const r = await fetch('/api/questionnaires/q-1/entries', { method: 'POST', body: JSON.stringify({ requestId, patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber, freeText: null, answers: [{ itemId: 'item-chief_complaint', text }] }) })
      const body = (await r.json()) as Json
      return [r.status, String(body.type ?? '').replace('urn:zero:problem:', '')]
    }
    expect(await send('r-1', 3, 'だるい')).toEqual([201, ''])
    server.status = 'cancelled'
    expect(await send('r-1', 3, 'だるい')).toEqual([200, ''])
    expect(await send('r-1', 3, 'めまい')).toEqual([409, 'request-id-reused'])
    expect(await send('r-2', 3, 'だるい')).toEqual([409, 'questionnaire-changed'])
    expect(await send('r-2', 4, 'だるい')).toEqual([409, 'encounter-cancelled'])
    expect((server.at['e-1'].questionnaire!.entry as Json).enteredBy).toEqual(clerk)
    expect(versionOf(server)).toBe(2)
  })
})
