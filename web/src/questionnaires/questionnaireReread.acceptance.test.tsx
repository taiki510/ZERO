// #546（問診の画面。リスクA）の実装前の受入テスト：書きかけの間に別の職員の変更が届いたとき、触っていない欄を古い申告で上書きしない。qa が書いた。
// 設計は【画面の設計】のコメント 3-B（https://github.com/taiki510/ZERO/issues/546#issuecomment-8021817271）。docs/specs/questionnaire-intake.md 17.10・17.11 への追加。
// 防ぐ誤り：医事職員が主訴だけを書きかけている間に、看護師がアレルギーを「なし」から「あり」に直す。医事職員が保存すると、画面に残った古い「なし」が送られ、
// 看護師の直しが黙って消える。サーバーは変更の番号しか照らせないので、番号だけを先に進めた画面からの保存は通ってしまう。
import { act, fireEvent, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import {
  answer, asClerk, callsTo, checked, entry, footButton, group, jst, nurse, once, openQuestionnaire, passMinute, questionnaire, save, serve, show, unansweredOf, type Json, type Kind, type Server,
} from './testkit.test'

const entries = /\/entries$/
const main = () => screen.getByRole('main')
const field = (name: string) => screen.getByRole('textbox', { name }) as HTMLInputElement
const chief = () => field('主訴')
const allergyDetail = () => (group('アレルギー').getByRole('textbox') as HTMLInputElement).value
const type = (target: HTMLElement, value: string) => fireEvent.change(target, { target: { value } })
const reread = () => fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)
const settle = () => act(async () => void (await vi.advanceTimersByTimeAsync(100)))
const sent = (server: Server) => callsTo(server, 'POST', entries).map((c) => c.body)
const answersOf = (body: Json) => (body.answers as Json[]).map((a) => [a.itemId, a.presence ?? null, a.text ?? null])

/** 別の職員（架空 看子）が 10:06 に書き写しを直す（サーバーの中だけが変わる）。 */
function otherSaves(server: Server, answers: readonly Json[], at = '10:06'): void {
  const q = server.at['e-1'].questionnaire!
  const version = Number((q.entry as Json | null)?.versionNumber ?? 0) + 1
  server.at['e-1'].questionnaire = {
    ...q, changeNumber: Number(q.changeNumber) + 1, entry: entry(answers, { versionNumber: version, enteredAt: jst(at), enteredBy: nurse }), unansweredStandardKinds: unansweredOf(answers), lastChangeKind: 'entry_saved', lastChangedAt: jst(at),
  }
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:05')) })
})

/** 書きかけのまま、別の職員の変更が画面に届くまでの道。refused は、その間に断られた保存の expectedChangeNumber。 */
const ways: [string, () => Promise<void>, number[]][] = [
  [
    '保存が 409 questionnaire-changed で断られた後',
    async () => {
      save()
      await screen.findByText(/先に変更しました（10:06、書き写しを直した）。最新の内容に読み直しました。あなたの入力は残っています。/)
    },
    [3],
  ],
  [
    '60秒ごとの読み直しの後、［読み直す］を押した後',
    async () => {
      await passMinute()
      await screen.findByText(/問診が変わりました（10:06、書き写しを直した）。あなたの入力は残っています。［読み直す］を押して、最新の内容と見比べてください。/)
      // ［読み直す］までは、書き写しの欄を変えない
      expect(checked('アレルギー')).toEqual(['なし'])
      expect(chief().value).toBe('だるい')
      reread()
    },
    [],
  ],
  [
    '60秒ごとの読み直しの後、［読み直す］を押さずに保存した後（番号だけを先に進めず、サーバーに断らせる）',
    async () => {
      await passMinute()
      await screen.findByText(/問診が変わりました（10:06/)
      save()
      await screen.findByText(/先に変更しました（10:06、書き写しを直した）/)
    },
    [3],
  ],
]

const before = [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]

describe('3-B：主訴だけを書きかけた間に、別の職員がアレルギーの申告を直しても、古い申告で上書きしない', () => {
  const changes: [string, Json[], string[], unknown[][]][] = [
    ['「なし」から「あり」', [answer('allergies', 'yes', 'ペニシリン（発疹）'), answer('chief_complaint', null, 'のどが渇く')], ['あり'], [['item-allergies', 'yes', 'ペニシリン（発疹）']]],
    ['「なし」から未入力（HZ-610：「なし」を残さない）', [answer('chief_complaint', null, 'のどが渇く')], [], []],
  ]
  it.each(ways.flatMap(([way, arrive, refused]) => changes.map(([change, ...rest]) => [way, change, arrive, refused, ...rest] as const)))(
    '%s：アレルギーは最新（%s）に替わり、主訴の入力は残る。保存すると、最新のアレルギーと入力した主訴を、読み直した番号で送る',
    async (_, __, arrive, refused, other, shown, kept) => {
      const server = serve({ 'e-1': questionnaire('q-1', before) })
      show(asClerk)
      await openQuestionnaire('e-1')
      await waitFor(() => expect(checked('アレルギー')).toEqual(['なし']))
      type(chief(), 'だるい')
      otherSaves(server, other)
      await arrive()
      await waitFor(() => expect(checked('アレルギー')).toEqual(shown))
      if (shown.length > 0) expect(allergyDetail()).toBe('ペニシリン（発疹）')
      expect(chief().value).toBe('だるい')
      // ここまでに自動の送り直しはない
      await settle()
      expect(sent(server).map((b) => b.expectedChangeNumber)).toEqual(refused)

      save()
      await screen.findByText(/書き写しを保存しました/)
      expect(sent(server)).toHaveLength(refused.length + 1)
      const last = sent(server).at(-1)!
      expect(last.expectedChangeNumber).toBe(4)
      const answers = answersOf(last)
      expect(answers).toHaveLength(kept.length + 1)
      expect(answers).toEqual(expect.arrayContaining([...kept, ['item-chief_complaint', null, 'だるい']]))
      // 断られた保存とは中身が違うので、別の送信として送る
      for (const earlier of sent(server).slice(0, -1)) expect(last.requestId).not.toBe(earlier.requestId)
    },
  )

  it.each(ways.slice(0, 2))('%s：触った欄は入力を残し、欄の下に「今保存されている内容」（答えがなければ「未入力」）を出す。触っていない服用中の薬だけが最新に替わる', async (_, arrive) => {
    const server = serve({ 'e-1': questionnaire('q-1', before) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(checked('アレルギー')).toEqual(['なし']))
    type(chief(), 'だるい')
    // 看護師はアレルギーを「なし」のまま主訴を消し、服用中の薬を足した
    otherSaves(server, [answer('allergies', 'no'), answer('current_medications', 'yes', '架空降圧薬Y')])
    await arrive()
    await waitFor(() => expect(checked('服用中の薬')).toEqual(['あり']))
    expect(chief().value).toBe('だるい')
    const saved = () => main().textContent!.match(/今保存されている内容：\s*[^\s]+/g) ?? []
    expect(saved()).toHaveLength(1)
    expect(saved()[0]).toMatch(/今保存されている内容：\s*未入力/)

    // もう一度、今度は触った欄（アレルギー）を別の職員が「あり」に直す
    fireEvent.click(group('アレルギー').getByRole('radio', { name: '分からない' }))
    otherSaves(server, [answer('allergies', 'yes', 'ペニシリン（発疹）'), answer('current_medications', 'yes', '架空降圧薬Y')])
    save()
    await waitFor(() => expect(main().textContent).toMatch(/今保存されている内容：\s*あり\s*ペニシリン（発疹）/))
    expect(checked('アレルギー')).toEqual(['分からない'])
    expect(chief().value).toBe('だるい')
    save()
    await screen.findByText(/書き写しを保存しました/)
    const last = sent(server).at(-1)!
    expect(last.expectedChangeNumber).toBe(5)
    expect((last.answers as Json[]).map((a) => [a.itemId, a.presence ?? null]).sort()).toEqual([['item-allergies', 'unknown'], ['item-chief_complaint', null], ['item-current_medications', 'yes']])
  })

  it('書きかけがなければ、60秒ごとの読み直しで欄を最新に替えて知らせる。その後に主訴だけを直して保存しても、最新のアレルギーを送る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', before) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(checked('アレルギー')).toEqual(['なし']))
    otherSaves(server, [answer('allergies', 'yes', 'ペニシリン（発疹）'), answer('chief_complaint', null, 'のどが渇く')])
    await passMinute()
    expect(await screen.findByText(/問診が変わりました（10:06、書き写しを直した）。最新の内容を表示しています。/)).toBeTruthy()
    expect(checked('アレルギー')).toEqual(['あり'])
    type(chief(), 'だるい')
    save()
    await screen.findByText(/書き写しを保存しました/)
    expect(sent(server)).toHaveLength(1)
    expect(sent(server)[0]!.expectedChangeNumber).toBe(4)
    expect(answersOf(sent(server)[0]!)).toEqual(expect.arrayContaining([['item-allergies', 'yes', 'ペニシリン（発疹）'], ['item-chief_complaint', null, 'だるい']]))
  })
})

describe('主な防御（別の職員が直した申告を黙って戻さない。HZ-625）：入力・別の職員の直し・60秒の経過・［読み直す］・保存・応答の届かない保存の順番を乱数で入れ替えても、通った保存は触った欄だけを変える（種は 546・5462・54602）', () => {
  it.each([546, 5462, 54602])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    const server = serve({ 'e-1': questionnaire('q-1', before) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(checked('アレルギー')).toEqual(['なし']))
    const texts = { chief_complaint: '主訴', onset: '症状が始まった時期' } as const
    /** 前に保存が通ってから、職員が触った欄と、その値。 */
    const touched = new Map<Kind, string>()
    const operations: string[] = []
    const stored = (): Map<Kind, string> => new Map((((server.at['e-1'].questionnaire!.entry as Json).answers as Json[]) ?? []).map((a) => [a.standardKind as Kind, `${String(a.presence)}:${String(a.text)}`]))
    let unique = 0
    let refused = 0
    let kept = 0 // 別の職員の直しの後に、触っていない欄をそのまま残して通った保存
    let othersSinceSave = false
    let lost = 0 // サーバーでは通ったが、応答が届かなかった保存

    for (let i = 0; i < 110; i++) {
      const at = () => `種 ${seed}：${operations.join(' → ')}`
      const operation = pick(['入力', '入力', '別の職員', '別の職員', '60秒', '読み直す', '読み直す', '保存', '保存', '保存（応答が届かない）→ 読み直す'] as const)
      operations.push(operation)
      if (operation === '入力') {
        const kind = pick(['chief_complaint', 'chief_complaint', 'onset', 'onset', 'allergies'] as const)
        if (kind !== 'allergies') {
          const value = `職員の入力${++unique}`
          type(field(texts[kind]), value)
          touched.set(kind, `null:${value}`)
        } else if (!touched.has(kind)) {
          // 別の職員は「あり」か未入力にするので、職員の「なし」「分からない」とは重ならない
          const [label, presence] = checked('アレルギー')[0] === 'なし' ? (['分からない', 'unknown'] as const) : (['なし', 'no'] as const)
          fireEvent.click(group('アレルギー').getByRole('radio', { name: label }))
          touched.set(kind, `${presence}:`)
        }
      } else if (operation === '別の職員') {
        const n = ++unique
        otherSaves(server, [...(random() < 0.7 ? [answer('allergies', 'yes', `別の職員の直し${n}`)] : []), answer('chief_complaint', null, `別の職員の主訴${n}`), ...(random() < 0.5 ? [answer('onset', null, `別の職員の時期${n}`)] : [])])
        othersSinceSave = true
      } else if (operation === '60秒') await passMinute()
      else if (operation === '読み直す') {
        reread()
        await settle()
      } else if (!footButton('書き写しを保存する').disabled) {
        const was = stored()
        const number = Number(server.at['e-1'].questionnaire!.changeNumber)
        const posted = sent(server).length
        const drop = operation !== '保存'
        // サーバーは処理するが、応答が届かない。職員は［読み直す］で今の内容を見る：通っていれば、その欄はもう「触った欄」ではない（PR #1125 のコードの必須 M2）
        if (drop)
          once(server, 'POST', entries, (call) => {
            void server.answer(call)
            return Promise.reject(new TypeError('offline'))
          })
        save()
        await settle()
        await settle()
        if (drop) {
          reread()
          await settle()
        }
        const now = stored()
        if (sent(server).length > posted) expect(sent(server), `自動で送り直さない。${at()}`).toHaveLength(posted + 1)
        if (Number(server.at['e-1'].questionnaire!.changeNumber) === number) {
          if (touched.size > 0 && !drop) refused++
          expect(now, at()).toEqual(was)
        } else {
          for (const kind of ['allergies', 'chief_complaint', 'onset', 'current_medications'] as const) {
            const mine = touched.get(kind)
            if (mine === undefined) expect(now.get(kind), `触っていない欄（${kind}）が変わった。${at()}`).toBe(was.get(kind))
            else if (kind === 'allergies') expect(now.get(kind)?.startsWith(mine), at()).toBe(true)
            else expect(now.get(kind), at()).toBe(mine)
          }
          if (othersSinceSave && touched.size > 0 && !touched.has('allergies')) kept++
          if (drop) lost++
          othersSinceSave = false
          touched.clear()
        }
      }
      // 触った欄の入力は、何が届いても画面に残る
      for (const kind of ['chief_complaint', 'onset'] as const) if (touched.has(kind)) expect(`null:${field(texts[kind]).value}`, at()).toBe(touched.get(kind))
    }
    // 空振りでないこと：断られた保存、別の職員の直しを残して通った保存、応答の届かなかった保存がある
    expect(refused, operations.join(' → ')).toBeGreaterThan(0)
    expect(kept, operations.join(' → ')).toBeGreaterThan(0)
    expect(lost, operations.join(' → ')).toBeGreaterThan(0)
  })
})

/** 種を固定した乱数（依存部品を足さない）。 */
function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
