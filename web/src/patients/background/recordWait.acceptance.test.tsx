// #1492（リスクA）の実装前の受入テスト：アレルギー・既往歴・他院の処方薬（と、同じ形の継続管理の連絡）の記録を送って応答を待つ間に書いたものが、知らせなしに消えない。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1492 の本文と申し送り、patient-background.md 6.1・6.2・13.6・13.7節、care-followup.md 8.2・12.6、ui-guidelines.md UI-5-10・UI-6-7、HZ-110。
// 直し方（待つ間は書けなくする・書いた分を残す）は決めない。待つ間に「書けた」ものだけを数え、応答の後に「画面に残る」「記録されている」「消えたと知らせる」のどれかなら通す。
// 書く・押す操作は本物のブラウザに合わせ、書けない欄（readOnly・disabled）、押せないボタン、開いている窓の後ろでは何も起きないように作る（fireEvent だけだと readOnly の欄にも入る）。
// 架空の患者・職員・薬だけを使う。偽のサーバーは shell/unsavedKit.test.tsx に、二重送信の判定・取り消し・服用終了・「なし」を足したもの。
import { act, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../../auth/session'
import { doctor, jst, openFromReception, problem, reply, show, visits, type Call, type Json, type Server } from '../../questionnaires/testkit.test'
import {
  addressForm, banner, before, careTaskPatient, change, click, clinicDoctor, clinicNurse, discard, expectLeaveDialog, navButton, openBasics, openContactForm, openHistoryInExam, openLinkedPatient, sectionOf, serveClinic, settle, stay, writes,
} from '../../shell/unsavedKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

// ---- 偽のサーバーに足すもの ----

type Clinic = {
  server: Server
  /** ほかの職員が P1 のその件（原因・病名・薬の名前）を取り消した。 */
  retract: (name: string) => Promise<void>
  /** ほかの職員が P1 のその件を先に訂正した（アレルギーは症状、既往は補足、薬は用法を value にする。版が進む）。 */
  correct: (name: string, value: string) => Promise<void>
  /** ほかの職員が継続管理の作業を閉じた。以後の書き込みは 409 task-closed（care-followup.md 8.5）。 */
  closeTask: () => void
  /** P1 の件と連絡の中身（ID・版・時刻を除く）。 */
  contents: () => Promise<string[]>
  /** 患者の、いまサーバーにある記録の全部（取り消しの理由・終了の時期・「なし」の出どころを含む）。 */
  state: (patientId?: string) => Promise<string>
}
const offline = (): Response => {
  throw new TypeError('offline')
}

/** アレルギーと既往歴・他院の処方薬の読みの答えにある件（服用終了を除く）。 */
const entriesOf = ([allergies, medical]: Json[]) =>
  [...(allergies!.categories as Json[]).flatMap((x) => x.entries as Json[]), ...((medical!.medicalHistory as Json).entries as Json[]), ...((medical!.outsideMedications as Json).activeEntries as Json[])]
const lists = ['allergies', 'medical-background']

/** P1 に、薬・食物のアレルギー、既往2件、他院の薬2件がある。 */
async function serveBackgrounds(): Promise<Clinic> {
  const { server } = serveClinic()
  const retracted = new Set<string>()
  const ended = new Map<string, string | null>()
  const none: Record<string, Json> = {}
  const reasons: Json[] = []
  const sent = new Map<string, string>()
  const live = (list: unknown) => (list as (Json & { entryId: string })[]).filter((e) => !retracted.has(e.entryId))
  const read = (c: Call, body: Json): Json => {
    const patientId = String(body.patientId)
    if (c.path.includes('/allergies'))
      return {
        ...body,
        categories: (body.categories as Json[]).map((x) => {
          const entries = live(x.entries)
          const confirmed = entries.length === 0 ? (none[`${patientId}:${String(x.category)}`] ?? null) : null
          return { ...x, entries, status: entries.length > 0 ? 'present' : confirmed !== null ? 'none_confirmed' : 'unconfirmed', noneConfirmation: confirmed }
        }),
      }
    const history = body.medicalHistory as Json
    const outside = body.outsideMedications as Json
    const drugs = live(outside.activeEntries)
    const active = drugs.filter((e) => !ended.has(e.entryId))
    return {
      ...body,
      medicalHistory: { ...history, entries: live(history.entries) },
      outsideMedications: {
        ...outside, status: active.length > 0 ? 'active_present' : 'unconfirmed', activeEntries: active,
        discontinuedEntries: drugs.filter((e) => ended.has(e.entryId)).map((e) => ({ ...e, endedPeriod: ended.get(e.entryId), discontinuedOn: '2026-12-17', discontinuedBy: doctor })),
      },
    }
  }
  const rest = server.first
  let taskClosed = false
  server.first = (c) => {
    if (c.path === '/api/care/staff-candidates') return reply({ items: [{ staffId: clinicNurse.staffId, displayName: '架空 看子', roles: ['nurse'], isCurrentUser: true }] })
    if (taskClosed && c.path === '/api/care/tasks/t-3')
      return Promise.resolve(rest(c)!).then(async (r) => reply({ ...((await r.json()) as Json), status: 'done', outcome: 'other', closedAt: jst('10:12'), closedBy: doctor, closeNote: null }))
    if (taskClosed && c.method === 'POST' && c.path.startsWith('/api/care/tasks/t-3/')) return problem(409, 'task-closed')
    if (c.method === 'GET' && /^\/api\/patients\/p-[123]\/(allergies|medical-background)(\/refresh)?$/.test(c.path)) return Promise.resolve(rest(c)!).then(async (r) => reply(read(c, (await r.json()) as Json)))
    if (c.method !== 'POST') return rest(c)
    const entryId = /\/entries\/([^/]+)\//.exec(c.path)?.[1] ?? ''
    if (retracted.has(entryId)) return problem(409, 'background-entry-retracted')
    // 二重送信（6.1・6.2節、care-followup.md 8.2）：同じ鍵・同じ中身なら前の結果を返して足さない。中身が違えば断る
    const key = c.body.requestId ?? c.body.clientRequestId ?? (c.path.endsWith('/versions') ? `${c.path}:${String(c.body.expectedVersionId)}` : null)
    if (typeof key === 'string' && /\/(allergies|medical-background|tasks)\//.test(c.path)) {
      const content = JSON.stringify([c.path, c.body])
      const earlier = sent.get(key)
      if (earlier === content) return reply({ versionId: 'again', stateEventId: null, recordedBy: doctor })
      if (earlier !== undefined) return problem(409, c.path.endsWith('/versions') ? 'version-conflict' : c.body.clientRequestId === undefined ? 'request-id-reused' : 'client-request-id-reused')
      sent.set(key, content)
      return rest(c)
    }
    const write = /^\/api\/patients\/(p-[123])\/.*\/(retraction|discontinuation|reconfirmation|none-confirmations)$/.exec(c.path)
    if (write === null) return rest(c)
    if (c.body.patientId !== write[1]) return problem(409, 'patient-mismatch')
    const record = () => {
      reasons.push({ path: c.path, ...c.body })
      if (write[2] === 'retraction') retracted.add(entryId)
      if (write[2] === 'discontinuation') ended.set(entryId, (c.body.endedPeriod as string | null) ?? null)
      if (write[2] === 'none-confirmations')
        none[`${write[1]}:${/\/categories\/(\w+)\//.exec(c.path)?.[1] ?? ''}`] = { stateEventId: 's-none', confirmedAt: jst('10:12'), confirmedOn: '2026-12-17', confirmedBy: doctor, source: c.body.source, lastCheckedOn: null }
      return reply({ versionId: 'w-1', stateEventId: 's-w', recordedBy: doctor }, 201)
    }
    if (entryId === '') return record()
    // 件への操作は、今の版を指していなければ断る（patient-background.md 5.2節）
    return Promise.all(lists.map(async (p) => (await rest({ ...c, method: 'GET', path: `/api/patients/${write[1]}/${p}` })!).json() as Promise<Json>)).then((all) =>
      entriesOf(all).find((e) => e.entryId === entryId)?.versionId === c.body.expectedVersionId ? record() : problem(409, 'version-conflict'),
    )
  }
  const post = (path: string, body: Json) => fetch(`/api/patients/p-1/${path}`, { method: 'POST', body: JSON.stringify({ ...body, patientId: 'p-1' }) })
  await post('allergies/entries', { requestId: 'r-1', category: 'food', cause: '架空の果物', symptom: null })
  await post('medical-background/medical-history/entries', { requestId: 'r-2', conditionName: '架空の骨折', period: null, note: null, source: 'self_report' })
  for (const [i, drugName] of ['架空薬B', '架空薬C'].entries())
    await post('medical-background/outside-medications/entries', { requestId: `r-${i + 3}`, drugName, dosage: null, prescriber: { kind: 'otc_supplement' }, source: 'self_report' })
  server.calls.length = 0
  const readAll = async () => entriesOf((await Promise.all(lists.map(async (p) => (await fetch(`/api/patients/p-1/${p}`)).json()))) as Json[])
  const named = async (name: string) => {
    const found = (await readAll()).find((e) => [e.cause, e.conditionName, e.drugName].includes(name))
    if (found === undefined) throw new Error(`「${name}」の件がない`)
    return found
  }
  return {
    server,
    retract: async (name) => {
      retracted.add(String((await named(name)).entryId))
    },
    correct: async (name, value) => {
      const { entryId, versionId, version: _version, ...content } = await named(name)
      const [list, field] = 'cause' in content ? ['allergies', 'symptom'] : ['medical-background', 'conditionName' in content ? 'note' : 'dosage']
      expect((await post(`${list}/entries/${String(entryId)}/versions`, { ...content, [field]: value, expectedVersionId: versionId })).status, 'ほかの職員の訂正が通らない').toBe(201)
    },
    closeTask: () => {
      taskClosed = true
    },
    contents: async () => {
      const contacts = ((await (await fetch('/api/care/tasks/t-3')).json()) as Json).contacts as Json[]
      const ids = ['entryId', 'versionId', 'version', 'attemptId', 'recordedAt', 'recordedBy']
      return [...(await readAll()), ...contacts].map((e) => JSON.stringify(Object.entries(e).filter(([k]) => !ids.includes(k)).sort(([x], [y]) => (x < y ? -1 : 1))))
    },
    state: async (patientId = 'p-1') => {
      const parts = await Promise.all([`/api/patients/${patientId}/allergies`, `/api/patients/${patientId}/medical-background`, '/api/care/tasks/t-3'].map(async (p) => (await fetch(p)).text()))
      return JSON.stringify(reasons.filter((r) => r.patientId === patientId)) + parts.join('\n')
    },
  }
}

/** 応答。process は、サーバーがふつうに処理した結果（呼ばなければ何も記録しない）。 */
type Outcome = (process: () => Promise<Response>) => Response | Promise<Response>
const recorded: Outcome = (process) => process()
const refused = (status: number, type: string): Outcome => () => problem(status, type)
const lostAfter: Outcome = async (process) => {
  await process()
  return offline()
}
const unclearAfter: Outcome = async (process) => {
  await process()
  return problem(503, 'commit-outcome-unknown')
}

/** 次の書き込み1つの応答を止める。押す前に呼ぶ。 */
function holdNext(server: Server, path: RegExp) {
  const rest = server.first
  let held = false
  let finish: (o: Outcome) => void = () => undefined
  server.first = (c) => {
    if (held || c.method === 'GET' || !path.test(c.path)) return rest(c)
    held = true
    return new Promise<Response>((ok, ng) => {
      finish = (outcome) => void (async () => ok(await outcome(async () => (await rest(c)) ?? problem(404, 'not-found'))))().catch(ng)
    })
  }
  return {
    sent: () => waitFor(() => expect(held, '記録の要求が送られていない').toBe(true)),
    release: async (outcome: Outcome) => {
      await act(async () => finish(outcome))
      await settle()
    },
  }
}

// ---- 本物のブラウザに合わせた操作 ----

type Box = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement
/** 職員がさわれるか：窓が開いていれば窓の中だけ。押せない・書けないものは除く。 */
const usable = (el: HTMLElement): boolean => {
  const windows = screen.queryAllByRole('dialog')
  if (windows.length > 0 && !windows.at(-1)!.contains(el)) return false
  if (el.matches(':disabled') || el.getAttribute('aria-disabled') === 'true' || el.closest('[inert]') !== null) return false
  return !((el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) && el.readOnly)
}
/** 押せたら真。 */
const press = (name: string | RegExp, scope: HTMLElement | null, nth = 0): boolean => {
  const b = scope === null ? undefined : within(scope).queryAllByRole('button', { name })[nth]
  if (b === undefined || !usable(b)) return false
  fireEvent.click(b)
  return true
}

type Field = {
  name: string
  el: () => Box | null
  /** 入れる値。ラジオは null。 */
  value: string | null
  /** 記録されたときに、サーバーの記録に現れる形。 */
  mark: string
}
const quietly = <T,>(find: () => T): T | null => {
  try {
    return find()
  } catch {
    return null
  }
}
const has = (f: Field): boolean => {
  const el = f.el()
  return el !== null && (f.value === null ? (el as HTMLInputElement).checked : el.value === f.value)
}
/** 書けたら真。書けない欄・ない欄では何もしない。 */
const write = (f: Field): boolean => {
  const el = f.el()
  if (el === null || !usable(el)) return false
  if (f.value === null) fireEvent.click(el)
  else fireEvent.change(el, { target: { value: f.value } })
  expect(has(f), `${f.name}：書けるはずの欄に入らない`).toBe(true)
  return true
}
const inBox = (scope: () => HTMLElement, name: RegExp, value: string, mark = value): Field => ({ name: String(name), el: () => quietly(() => within(scope()).getByRole<HTMLInputElement>('textbox', { name })), value, mark })
const inSelect = (scope: () => HTMLElement, value: string): Field => ({ name: '出どころ', el: () => quietly(() => within(scope()).getByRole<HTMLSelectElement>('combobox', { name: /^出どころ/ })), value, mark: `"${value}"` })
const inRadio = (scope: () => HTMLElement, name: string, mark: string): Field => ({ name, el: () => quietly(() => within(scope()).getByRole<HTMLInputElement>('radio', { name })), value: null, mark })

/** 「書いたものは残っていない」と分かる文。例：「待つ間に書き足した内容は、記録していません」。文は画面の設計が決めるので、ここでは語だけを見る。 */
const lossTold = /(入力|書き足|書きかけ|書いた|入れた|入れて|打った|直して(いた|いる))[^。]*(消えま|消えて|失われ|なくなり|捨てま|残って(い)?ません|記録していません|記録されていません|含まれていません|入っていません)/
const screenText = () => document.body.textContent
const told = () => lossTold.test(screenText())

/** 主張そのもの：待つ間に書いたものは、画面に残るか、記録されているか、消えたと知らせる。 */
async function expectKept(typed: readonly Field[], clinic: Clinic, when: string, patientId?: string): Promise<void> {
  const state = await clinic.state(patientId)
  const lost = typed.filter((f) => !has(f) && !state.includes(f.mark))
  expect(told() ? [] : lost.map((f) => f.name), `${when}：書いたものが、画面にも記録にもなく、消えたことも知らせていない`).toEqual([])
}

// ---- 場面 ----

const allergy = () => sectionOf(/^アレルギー/)
const medical = () => sectionOf(/^既往歴・他院の処方薬/)
const contact = () => screen.getByRole('group', { name: /への連絡を記録する$/ })
const dialog = () => screen.getAllByRole('dialog').at(-1)!
const dialogOpen = () => screen.queryByRole('dialog') !== null
/** 節の中の、その件の行。 */
const entryRow = (section: () => HTMLElement, name: string) =>
  quietly(() => within(section()).getAllByRole('button', { name: '取り消す' }).map((b) => b.closest('li') ?? b.parentElement!.parentElement!).find((r) => r.textContent.includes(name)) ?? null)

type Scene = {
  who: Session
  open: () => Promise<unknown>
  section: () => HTMLElement
  /** 段を開くボタン。 */
  begin: () => boolean
  /** 記録できるまで入れる。 */
  fill: readonly Field[]
  path: RegExp
  /** 待つ間に書き足す・書き直す欄（全部）。 */
  more: readonly Field[]
  /** ［やめる］の後に、別の件を書き始める。 */
  another: { begin: () => boolean; field: Field }
  /** 患者の記録に、今ある件の数。 */
  count: (state: string) => number
}
const count = (of: RegExp) => (state: string) => [...state.matchAll(of)].length
const nurse = { who: clinicNurse, open: () => openBasics('e-1') }
const historyScene = {
  section: medical,
  begin: () => press('＋既往を記録する', medical()),
  fill: [inBox(medical, /^病名/, '架空の高血圧'), inSelect(medical, 'self_report')],
  path: /\/p-1\/medical-background\/medical-history\/entries$/,
  more: [inBox(medical, /^時期/, '架空の春から'), inBox(medical, /^補足/, '架空の補足'), inSelect(medical, 'family_report'), inBox(medical, /^病名/, '架空の高血圧（書き直し）')],
  another: { begin: () => press('＋他院の薬を記録する', medical()), field: inBox(medical, /^薬の名前/, '架空の別の薬') },
  count: count(/"conditionName"/g),
}
const scenes: Record<string, Scene> = {
  アレルギー: {
    ...nurse,
    section: allergy,
    begin: () => press('＋薬のアレルギーを記録する', allergy()),
    fill: [inBox(allergy, /^原因/, '架空鎮痛薬Q')],
    path: /\/p-1\/allergies\/entries$/,
    more: [inBox(allergy, /^症状/, '架空の呼吸困難'), inBox(allergy, /^原因/, '架空鎮痛薬Q（書き直し）')],
    another: { begin: () => press('＋食物のアレルギーを記録する', allergy()), field: inBox(allergy, /^原因/, '架空の木の実') },
    count: count(/"cause"/g),
  },
  既往歴: { ...nurse, ...historyScene },
  他院の処方薬: {
    ...nurse,
    section: medical,
    begin: () => press('＋他院の薬を記録する', medical()),
    fill: [inBox(medical, /^薬の名前/, '架空降圧薬R'), inRadio(medical, '市販薬・サプリメント', '"otc_supplement"'), inSelect(medical, 'self_report')],
    path: /\/p-1\/medical-background\/outside-medications\/entries$/,
    more: [
      inBox(medical, /^用法・用量/, '架空の1日2回'), inRadio(medical, '医療機関', '"institution"'), inBox(medical, /^医療機関の名前/, '架空の別の医院'), inSelect(medical, 'medication_notebook'), inBox(medical, /^薬の名前/, '架空降圧薬R（書き直し）'),
    ],
    another: { begin: () => press('＋既往を記録する', medical()), field: inBox(medical, /^病名/, '架空の別の病気') },
    count: count(/"drugName"/g),
  },
  '既往歴（診察画面）': {
    ...historyScene,
    who: clinicDoctor,
    open: async () => {
      await openFromReception('e-1', '診察画面を開く')
      await openHistoryInExam()
    },
  },
  継続管理の連絡: {
    who: clinicNurse,
    open: openContactForm,
    section: contact,
    begin: () => true,
    fill: [inRadio(contact, 'つながった', '"reached"'), inBox(contact, /^メモ/, '架空の来院の約束')],
    path: /\/t-3\/contacts$/,
    more: [
      inBox(contact, /^メモ/, '架空の来院の約束。家族にも伝えた'), inRadio(contact, 'つながらない', '"not_reached"'), inRadio(contact, '郵送', '"letter"'), inBox(contact, /^試みた日/, '2026/12/16', '2026-12-16T'), inBox(contact, /^時刻/, '08:47', 'T08:47'),
    ],
    another: { begin: () => press('連絡を記録する', document.body), field: inBox(contact, /^メモ/, '架空の別の連絡') },
    count: count(/"attemptId"/g),
  },
}
const reusedType = (name: string) => (name === '継続管理の連絡' ? 'client-request-id-reused' : 'request-id-reused')
const sceneNames = Object.keys(scenes)

const start = async (scene: Pick<Scene, 'who' | 'open'>): Promise<Clinic> => {
  const clinic = await serveBackgrounds()
  show(scene.who)
  await scene.open()
  await settle()
  return clinic
}
const posts = (clinic: Clinic, path: RegExp) => writes(clinic.server).filter((w) => path.test(w)).length
/** 段を開いて記録できるまで入れ、［記録する］を押して、応答を待つ間にする。 */
const waiting = async (scene: Scene) => {
  const clinic = await start(scene)
  const entries = scene.count(await clinic.state())
  expect(scene.begin()).toBe(true)
  for (const f of scene.fill) expect(write(f), f.name).toBe(true)
  const gate = holdNext(clinic.server, scene.path)
  expect(press('記録する', scene.section())).toBe(true)
  await gate.sent()
  await settle()
  return { clinic, gate, entries }
}
/** もう一度送って確かめるボタン（今は［記録する］。名前は 13.7節に［記録されたか確かめる］の例がある）。 */
const resend = (scene: Scene) => press(/^(記録する|.*確かめる)$/, quietly(scene.section))

describe('#1492 受入条件1・2・3（HZ-110）：記録の応答を待つ間に同じ段に書いたものが、応答の後に知らせなしに消えない', () => {
  it.each(sceneNames)('%s：記録された（201）。送ったものは1件だけ記録され、待つ間に書いたものは残る（または待つ間は書けない）', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    const typed = scene.more.filter(write)
    await settle()
    expect(typed.filter((f) => !has(f)).map((f) => f.name), '待つ間に消えた').toEqual([])
    press('記録する', scene.section())
    await settle()
    expect(posts(clinic, scene.path), '待つ間の2回目の押しで、もう1つ送った').toBe(1)
    await gate.release(recorded)
    const state = await clinic.state()
    expect(scene.count(state)).toBe(entries + 1)
    expect(scene.fill.filter((f) => !state.includes(f.mark)).map((f) => f.name), '送ったものが記録にない').toEqual([])
    await expectKept(typed, clinic, `${name}が記録された後`)
  })

  it.each(
    sceneNames.flatMap((name) =>
      ([
        ['400', refused(400, 'validation')],
        ['409（同じ鍵で別の中身）', refused(409, reusedType(name))],
        ['403（権限がない）', refused(403, 'forbidden')],
      ] as [string, Outcome][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：断られた（%s）。送ったものも待つ間に書いたものも残り、また書けて、送り直せば直した中身で記録される', async (name, _what, outcome) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    const typed = scene.more.filter(write)
    await gate.release(outcome)
    expect(scene.count(await clinic.state())).toBe(entries)
    expect(typed.filter((f) => !has(f)).map((f) => f.name), '断られた後に消えた').toEqual([])
    if (typed.length === 0) expect(scene.fill.filter((f) => !has(f)).map((f) => f.name), '断られた後に、送ったものが消えた').toEqual([])
    expect(scene.more.filter((f) => !write(f)).map((f) => f.name), '断られた後も書けないまま').toEqual([])
    await settle()
    expect(press('記録する', scene.section())).toBe(true)
    await settle()
    const state = await clinic.state()
    expect(scene.count(state)).toBe(entries + 1)
    expect(scene.more.filter((f) => !state.includes(f.mark)).map((f) => f.name), '直した中身で記録されていない').toEqual([])
  })

  it.each(
    sceneNames.flatMap((name) =>
      ([
        ['500。記録されていない', refused(500, 'internal-error')],
        ['通信が切れた。記録されていない', offline],
        ['503。実は記録された', unclearAfter],
        ['通信が切れた。実は記録された', lostAfter],
      ] as [string, Outcome][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：記録できたか分からない（%s）。書いたものは残り、もう一度送っても2件にならず、残りも消えない', async (name, _what, outcome) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    const typed = scene.more.filter(write)
    await gate.release(outcome)
    await expectKept(typed, clinic, '結果が分からないとき')
    if (typed.length === 0) expect(scene.fill.filter((f) => !has(f)).map((f) => f.name), '結果が分からないのに、送ったものが消えた').toEqual([])
    // 書ける作りなら、分からない間にも書き足す（待つ間に書けなかった欄も試す）
    const later = scene.more.filter((f) => has(f) || write(f))
    expect(resend(scene), 'もう一度送る操作がない').toBe(true)
    await settle()
    const state = await clinic.state()
    expect(scene.count(state), '1件だけ記録されている').toBe(entries + 1)
    await expectKept(later, clinic, 'もう一度送った後')
  })
})

describe('#1492 受入条件1・2（目的の「別の件」。HZ-110）：待つ間に段を閉じて別の件を書き始めても、前の件の応答で消えない', () => {
  it.each(
    sceneNames.flatMap((name) =>
      ([
        ['記録された', recorded],
        ['断られた（400）', refused(400, 'validation')],
        ['分からない（500）', refused(500, 'internal-error')],
        ['分からない（通信が切れた。実は記録された）', lostAfter],
      ] as [string, Outcome][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：%s。別の件の入力は残る。待つ間に始められない作りなら、応答の後に始められる', async (name, _what, outcome) => {
    const scene = scenes[name]!
    const { clinic, gate } = await waiting(scene)
    const { begin, field } = scene.another
    press('やめる', scene.section())
    const moved = begin() && write(field)
    await gate.release(outcome)
    if (!moved) {
      press('やめる', quietly(scene.section))
      expect(begin(), '応答の後も、別の件を始められない').toBe(true)
      await settle()
      expect(write(field), '応答の後も、別の件を書けない').toBe(true)
    }
    await settle()
    expect(has(field), '別の件の入力が、前の件の応答で消えた').toBe(true)
    expect(posts(clinic, scene.path)).toBe(1)
  })

  it.each(['アレルギー', '既往歴'])('%s：待つ間に、既にある別の件を直し始めても、その入力は残る', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate } = await waiting(scene)
    const [old, field] = name === 'アレルギー' ? ['架空の果物', '架空の木の実'] : ['架空の骨折', '架空の骨折（書き直し）']
    const boxes = () => within(scene.section()).queryAllByRole<HTMLInputElement>('textbox')
    /** 段がなければ開き、書ければ書く。 */
    const edit = (): boolean => {
      press('直す', entryRow(scene.section, old))
      const box = boxes().find((b) => b.value === old)
      if (box === undefined || !usable(box)) return false
      change(box, field)
      return true
    }
    const typed = edit()
    await gate.release(recorded)
    expect(await clinic.state()).toContain(scene.fill[0]!.mark)
    if (!typed) expect(edit(), '応答の後も直せない').toBe(true)
    expect(boxes().map((b) => b.value)).toContain(field)
  })
})

// ---- 訂正 ----

type Correction = { section: () => HTMLElement; old: string; first: Field; more: readonly Field[]; words: string }
const corrections: Record<string, Correction> = {
  アレルギーの訂正: { section: allergy, old: '架空抗菌薬K', first: inBox(allergy, /^症状/, '架空の全身の発疹'), more: [inBox(allergy, /^症状/, '架空の全身の発疹と息苦しさ'), inBox(allergy, /^原因/, '架空抗菌薬K（書き直し）')], words: 'アレルギー' },
  既往歴の訂正: { section: medical, old: '架空の胃潰瘍', first: inBox(medical, /^時期/, '架空の2011年'), more: [inBox(medical, /^時期/, '架空の2011年の秋'), inBox(medical, /^補足/, '架空の手術あり'), inSelect(medical, 'family_report')], words: '既往歴・他院の処方薬' },
  他院の処方薬の訂正: { section: medical, old: '架空薬B', first: inBox(medical, /^用法・用量/, '架空の1日1回'), more: [inBox(medical, /^用法・用量/, '架空の1日3回'), inRadio(medical, '医療機関', '"institution"'), inBox(medical, /^医療機関の名前/, '架空の別の医院')], words: '既往歴・他院の処方薬' },
}
const versions = /\/entries\/[^/]+\/versions$/
const beginCorrection = async (c: Correction) => {
  const clinic = await start(nurse)
  expect(press('直す', entryRow(c.section, c.old))).toBe(true)
  expect(write(c.first)).toBe(true)
  return clinic
}
const sendCorrection = (c: Correction) => {
  expect(press('訂正を確かめる', c.section())).toBe(true)
  expect(press('訂正する', dialog())).toBe(true)
}

describe('#1492 受入条件1・2（HZ-110・UI-5-10）：訂正の応答を待つ間に、窓を閉じて欄に書き足しても、応答の後に知らせなしに消えない', () => {
  const close: Record<string, () => void> = { '［やめる］': () => void press('やめる', dialog()), Esc: () => void fireEvent.keyDown(dialog(), { key: 'Escape' }) }
  it.each(Object.keys(corrections).flatMap((name) => Object.keys(close).map((how) => [name, how] as const)))('%s：窓を%sで閉じてから書く（閉じられない作りでもよい）。訂正された（201）', async (name, how) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const gate = holdNext(clinic.server, versions)
    sendCorrection(c)
    await gate.sent()
    close[how]!()
    const typed = c.more.filter(write)
    await gate.release(recorded)
    expect(await clinic.state(), '送った訂正が記録にない').toContain(c.first.mark)
    await expectKept(typed, clinic, `${name}の後`)
    expect(posts(clinic, versions)).toBe(1)
  })

  it.each(
    Object.keys(corrections).flatMap((name) =>
      ([
        ['断られた（409。先に変えられた）', refused(409, 'version-conflict'), true],
        ['断られた（400）', refused(400, 'validation'), true],
        ['断られた（403）', refused(403, 'forbidden'), true],
        ['分からない（500）', refused(500, 'internal-error'), false],
        ['分からない（通信が切れた。実は記録された）', lostAfter, false],
      ] as [string, Outcome, boolean][]).map(([what, outcome, certain]) => [name, what, outcome, certain] as const),
    ),
  )('%s：%s。直した内容も、待つ間に書いた内容も欄に残る', async (name, _what, outcome, certain) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const gate = holdNext(clinic.server, versions)
    sendCorrection(c)
    await gate.sent()
    close['［やめる］']!()
    const typed = c.more.filter(write)
    await gate.release(outcome)
    await expectKept(typed.length > 0 ? typed : [c.first], clinic, `${name}が通らなかった後`)
    if (dialogOpen()) expect(press('やめる', dialog())).toBe(true)
    await settle()
    if (certain) expect(c.more.filter((f) => !write(f)).map((f) => f.name), '断られた後も書けないまま').toEqual([])
  })
})

// ---- 確かめの窓の中の入力 ----

type Window = { open: () => boolean; first: Field; more: Field; run: string; path: RegExp; /** 対象の件の名前（「なし」には件がない）。 */ old: string | null }
const reasonWindow = (section: () => HTMLElement, old: string): Window => ({
  open: () => press('取り消す', entryRow(section, old)), first: inBox(dialog, /理由/, '架空の取り違え'), more: inBox(dialog, /理由/, '架空の取り違え。正しくは別の人'), run: '取り消す', path: /\/retraction$/, old,
})
const windows: Record<string, Window> = {
  'アレルギーの取り消しの理由': reasonWindow(allergy, '架空抗菌薬K'),
  '既往歴の取り消しの理由': reasonWindow(medical, '架空の胃潰瘍'),
  '他院の薬の取り消しの理由': reasonWindow(medical, '架空薬B'),
  '服用終了の時期': { open: () => press('服用終了にする', entryRow(medical, '架空薬B')), first: inBox(dialog, /終了の時期/, '架空の11月'), more: inBox(dialog, /終了の時期/, '架空の11月の終わり'), run: '服用終了にする', path: /\/discontinuation$/, old: '架空薬B' },
  '「なし」の出どころ': { open: () => press('なし（確認済み）を記録する', quietly(() => within(allergy()).getByRole('row', { name: /^その他/ }))), first: inSelect(dialog, 'self_report'), more: inSelect(dialog, 'family_report'), run: 'なし（確認済み）を記録する', path: /\/none-confirmations$/, old: null },
}

describe('#1492 受入条件1〜3（同じ形の欄。HZ-110）：確かめの窓の中の入力も、応答を待つ間に書き足したものが知らせなしに消えない', () => {
  it.each(
    Object.keys(windows).flatMap((name) =>
      ([
        ['記録された', recorded],
        ['断られた（409。先に変えられた）', refused(409, 'version-conflict')],
        ['分からない（500）', refused(500, 'internal-error')],
        ['分からない（通信が切れた）', offline],
      ] as [string, Outcome][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：%s。書き足したものは記録されるか、窓（閉じていれば、同じ窓を開き直したとき）に残る', async (name, _what, outcome) => {
    const w = windows[name]!
    const clinic = await start(nurse)
    expect(w.open()).toBe(true)
    expect(write(w.first)).toBe(true)
    const gate = holdNext(clinic.server, w.path)
    expect(press(w.run, dialog())).toBe(true)
    await gate.sent()
    const typed = write(w.more) ? w.more : w.first
    await gate.release(outcome)
    if (!dialogOpen()) w.open()
    await settle()
    await expectKept([typed], clinic, `${name}を送った後`)
    expect(posts(clinic, w.path)).toBe(1)
  })

  it.each([
    ['アレルギー', '記録された', allergy, '架空抗菌薬K', '架空の果物', recorded],
    ['アレルギー', '断られた（409）', allergy, '架空抗菌薬K', '架空の果物', refused(409, 'version-conflict')],
    ['既往歴', '記録された', medical, '架空の胃潰瘍', '架空の骨折', recorded],
    ['既往歴', '断られた（409）', medical, '架空の胃潰瘍', '架空の骨折', refused(409, 'version-conflict')],
  ] as [string, string, () => HTMLElement, string, string, Outcome][])('%s：1件目の取り消しを待つ間に窓を閉じ、2件目の取り消しの理由を書く。1件目が%s後も、2件目の理由は残り、2件目は取り消されない', async (_name, _what, section, one, two, outcome) => {
    const clinic = await start(nurse)
    const first = reasonWindow(section, one)
    const second = reasonWindow(section, two)
    const reason = inBox(dialog, /理由/, '架空の2件目の理由')
    first.open()
    write(first.first)
    const gate = holdNext(clinic.server, first.path)
    press('取り消す', dialog())
    await gate.sent()
    press('やめる', dialog())
    const typed = !dialogOpen() && second.open() && write(reason)
    await gate.release(outcome)
    if (!dialogOpen()) expect(second.open(), '応答の後も、2件目の取り消しを始められない').toBe(true)
    await settle()
    if (typed) await expectKept([reason], clinic, '1件目の応答の後')
    expect(posts(clinic, first.path)).toBe(1)
    expect(await clinic.state()).toContain(two)
  })
})

// ---- 次の操作まで続けた場合（実装前の確かめで足りないとされた3点。残っているだけでなく、続けて記録できるか） ----

/** 段を片付けた後に、同じ段を開き直す。 */
const reopen = (scene: Scene) => (scene === scenes.継続管理の連絡 ? scene.another.begin() : scene.begin())
/** 残っている段を送る。残った分を「記録した件の訂正」として送る作りでもよい。 */
const sendLeft = async (section: () => HTMLElement): Promise<boolean> => {
  const pressed = dialogOpen() || press(/^(記録する|.*確かめる)$/, quietly(section))
  const sent = dialogOpen() ? press('訂正する', dialog()) : pressed
  await settle()
  return sent
}
/** 空のままの欄（ラジオは、同じ組のどれも選んでいない）。 */
const blank = (f: Field): boolean => {
  const el = f.el()
  if (el === null) return false
  return f.value === null ? document.querySelectorAll(`input[type="radio"][name="${el.name}"]:checked`).length === 0 : el.value === ''
}
const names = (fields: readonly Field[]) => fields.map((f) => f.name)
const expectNoDuplicate = async (clinic: Clinic) => {
  const contents = await clinic.contents()
  expect(contents.filter((x, i) => contents.indexOf(x) !== i), '同じ中身の件が2件ある').toEqual([])
}

describe('#1492 受入条件1（HZ-110。次の操作まで）：記録された後に残った分を、続けて記録できる', () => {
  it.each(sceneNames.flatMap((name) => [[name, '1つの欄だけ', 1] as const, [name, '全部の欄', 99] as const]))('%s：待つ間に%sを書き足し、201の後にもう一度送ると、書いた内容が記録に入る（残らない作りなら、開き直して入れると記録できる）', async (name, _what, n) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    const more = scene.more.slice(0, n)
    const typed = more.filter(write)
    await gate.release(recorded)
    await expectKept(typed, clinic, `${name}が記録された後`)
    let wanted: readonly Field[] = typed.filter(has)
    if (wanted.length === 0) {
      expect(reopen(scene), '記録された後に、もう一度書き始められない').toBe(true)
      await settle()
      for (const f of [...scene.fill, ...more]) expect(write(f), f.name).toBe(true)
      wanted = more
    }
    for (const f of scene.fill.filter(blank)) expect(write(f), f.name).toBe(true)
    expect(await sendLeft(scene.section), '残った分を送る操作がない').toBe(true)
    const state = await clinic.state()
    expect(names(wanted.filter((f) => !state.includes(f.mark))), '残った分が、もう一度送っても記録に入らない').toEqual([])
    expect([entries + 1, entries + 2]).toContain(scene.count(state))
    await expectNoDuplicate(clinic)
  })

  it.each(Object.keys(corrections))('%s：待つ間に窓を閉じて書き足し、201の後にもう一度訂正すると、書いた内容が記録に入る（残らない作りなら、もう一度［直す］を押して入れると記録できる）', async (name) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const entries = (await clinic.contents()).length
    const gate = holdNext(clinic.server, versions)
    sendCorrection(c)
    await gate.sent()
    press('やめる', dialog())
    const typed = c.more.filter(write)
    await gate.release(recorded)
    await expectKept(typed, clinic, `${name}の後`)
    let wanted: readonly Field[] = typed.filter(has)
    if (wanted.length === 0) {
      expect(press('直す', entryRow(c.section, c.old))).toBe(true)
      expect(names(c.more.filter((f) => !write(f)))).toEqual([])
      wanted = c.more
    }
    expect(await sendLeft(c.section), '残った分を送る操作がない').toBe(true)
    const state = await clinic.state()
    expect(names(wanted.filter((f) => !state.includes(f.mark))), '残った分が、もう一度送っても記録に入らない').toEqual([])
    expect(await clinic.contents()).toHaveLength(entries)
  })
})

describe('#1492 受入条件2（HZ-110。次の操作まで）：失敗や衝突が2回続いた後も、入力が残り、記録まで進める', () => {
  /** どれも記録されていない失敗。certain：2回目が「記録していない」と分かる断り（また書けるはず）。 */
  const twice: [string, (name: string) => readonly [Outcome, Outcome], boolean][] = [
    ['500 → 500', () => [refused(500, 'internal-error'), refused(500, 'internal-error')], false],
    ['切断 → 切断', () => [offline, offline], false],
    ['500 → 400', () => [refused(500, 'internal-error'), refused(400, 'validation')], true],
    ['400 → 400', () => [refused(400, 'validation'), refused(400, 'validation')], true],
    ['403 → 403', () => [refused(403, 'forbidden'), refused(403, 'forbidden')], true],
    ['409 → 409（同じ鍵で別の中身）', (name) => [refused(409, reusedType(name)), refused(409, reusedType(name))], true],
  ]
  it.each(sceneNames.flatMap((name) => twice.map(([what, outcomes, certain]) => [name, what, outcomes, certain] as const)))('%s：%s の後に送ると、書いた中身で1件だけ記録される', async (name, _what, outcomes, certain) => {
    const scene = scenes[name]!
    const [one, two] = outcomes(name)
    const { clinic, gate, entries } = await waiting(scene)
    const all = [...scene.fill, ...scene.more]
    const early = scene.more.slice(0, 1).filter(write)
    await gate.release(one)
    expect(names((early.length > 0 ? early : scene.fill).filter((f) => !has(f))), '1回目の後に消えた').toEqual([])
    scene.more.forEach(write)
    const shown = all.filter(has)
    const second = holdNext(clinic.server, scene.path)
    expect(resend(scene), '1回目の後に、もう一度送る操作がない').toBe(true)
    await second.sent()
    await second.release(two)
    expect(names(shown.filter((f) => !has(f))), '2回目の後に消えた').toEqual([])
    if (certain) expect(names(scene.more.filter((f) => !has(f) && !write(f))), '断られた後も書けないまま').toEqual([])
    const last = all.filter(has)
    expect(last).not.toEqual([])
    expect(resend(scene), '2回目の後に、もう一度送る操作がない').toBe(true)
    await settle()
    const state = await clinic.state()
    expect(scene.count(state), '1件だけ記録されている').toBe(entries + 1)
    expect(names(last.filter((f) => !state.includes(f.mark))), '送った中身が記録にない').toEqual([])
  })

  it.each(sceneNames)('%s：切断（実は記録済み）→ 切断 → 書き足さずにもう一度送っても、1件のまま', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    await gate.release(lostAfter)
    const second = holdNext(clinic.server, scene.path)
    expect(resend(scene)).toBe(true)
    await second.sent()
    await second.release(lostAfter)
    expect(resend(scene), '2回目の後に、もう一度送る操作がない').toBe(true)
    await settle()
    const state = await clinic.state()
    expect(scene.count(state)).toBe(entries + 1)
    expect(names(scene.fill.filter((f) => !state.includes(f.mark)))).toEqual([])
  })

  it.each(sceneNames)('%s：切断（実は記録済み）→ 書き足して送る → 409 → もう一度押すと、書き足した分も記録に入り、同じ中身の件は2件にならない（書き足せない作りなら1件のまま）', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    await gate.release(lostAfter)
    const later = scene.more.filter((f) => has(f) || write(f))
    expect(resend(scene)).toBe(true)
    await settle()
    await expectKept(later, clinic, '書き足して送った後')
    /** 記録に入っていない、書き足した分。消えたと知らせたものは除くが、画面に残ったまま送れないものは除かない。 */
    const pending = async () => {
      const state = await clinic.state()
      return names(later.filter((f) => !state.includes(f.mark) && (has(f) || !told())))
    }
    for (let i = 0; i < 2 && (await pending()).length > 0; i++) await sendLeft(scene.section)
    expect(await pending(), '何度押しても、書き足した分が記録に入らない').toEqual([])
    const state = await clinic.state()
    expect(names(scene.fill.filter((f) => !state.includes(f.mark))), '最初に送ったものが記録にない').toEqual([])
    expect(scene.count(state)).toBeGreaterThan(entries)
    if (later.length === 0) expect(scene.count(state)).toBe(entries + 1)
    await expectNoDuplicate(clinic)
  })

  /** 訂正を送る。前の失敗で窓が開いたままなら、その窓から送る。 */
  const correctAgain = async (c: Correction) => {
    if (!dialogOpen()) expect(press('訂正を確かめる', c.section()), '［訂正を確かめる］を押せない').toBe(true)
    expect(press('訂正する', dialog()), '［訂正する］を押せない').toBe(true)
    await settle()
  }
  it.each(Object.keys(corrections))('%s：ほかの職員が2回続けて先に訂正した（409 → 409）。直した内容が毎回残り、最後は読み直した版で記録される', async (name) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const entries = (await clinic.contents()).length
    await clinic.correct(c.old, '架空の別の職員の訂正1')
    await correctAgain(c)
    expect(has(c.first), '1回目の409で消えた').toBe(true)
    expect(await clinic.state(), '古い版で上書きした').toContain('架空の別の職員の訂正1')
    expect(names(c.more.filter((f) => !write(f))), '409の後に書けない').toEqual([])
    await clinic.correct(c.old, '架空の別の職員の訂正2')
    await correctAgain(c)
    expect(names(c.more.filter((f) => !has(f))), '2回目の409で消えた').toEqual([])
    expect(await clinic.state(), '古い版で上書きした').toContain('架空の別の職員の訂正2')
    await correctAgain(c)
    const state = await clinic.state()
    expect(names(c.more.filter((f) => !state.includes(f.mark))), '読み直した後に送っても、訂正が記録に入らない').toEqual([])
    expect(await clinic.contents()).toHaveLength(entries)
  })

  it.each(
    Object.keys(corrections).flatMap((name) =>
      ([
        ['500 → 500', refused(500, 'internal-error'), refused(500, 'internal-error')],
        ['400 → 400', refused(400, 'validation'), refused(400, 'validation')],
        ['403 → 403', refused(403, 'forbidden'), refused(403, 'forbidden')],
        ['切断（実は記録済み）→ 切断', lostAfter, lostAfter],
      ] as [string, Outcome, Outcome][]).map(([what, one, two]) => [name, what, one, two] as const),
    ),
  )('%s：%s の後にもう一度送ると、直した内容で記録される', async (name, _what, one, two) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const entries = (await clinic.contents()).length
    for (const outcome of [one, two]) {
      const gate = holdNext(clinic.server, versions)
      await correctAgain(c)
      await gate.sent()
      await gate.release(outcome)
      expect(has(c.first), '直した内容が消えた').toBe(true)
    }
    await correctAgain(c)
    expect(await clinic.state()).toContain(c.first.mark)
    expect(await clinic.contents()).toHaveLength(entries)
    expect(dialogOpen(), '訂正できたのに窓が開いたまま').toBe(false)
  })

  it.each(
    Object.keys(windows).flatMap((name) =>
      ([
        ['409 → 409（先に変えられた）', null],
        ['500 → 500', refused(500, 'internal-error')],
        ['400 → 400', refused(400, 'validation')],
        ['403 → 403', refused(403, 'forbidden')],
      ] as [string, Outcome | null][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：%s の後も、最後に入れた内容が窓（閉じていれば、開き直した窓）に残り、送れば記録される', async (name, _what, outcome) => {
    const w = windows[name]!
    const clinic = await start(nurse)
    expect(w.open()).toBe(true)
    for (const [i, input] of [w.first, w.more].entries()) {
      expect(write(input), `${i + 1}回目に書けない`).toBe(true)
      // 409：ほかの職員が件を先に訂正した。件のない「なし」だけは、応答を差し替える
      if (outcome === null && w.old !== null) await clinic.correct(w.old, `架空の別の職員の訂正${i + 1}`)
      const gate = outcome === null && w.old !== null ? null : holdNext(clinic.server, w.path)
      expect(press(w.run, dialog())).toBe(true)
      await gate?.sent()
      await gate?.release(outcome ?? refused(409, 'version-conflict'))
      await settle()
      expect(posts(clinic, w.path)).toBe(i + 1)
      if (!dialogOpen()) expect(w.open(), '窓を開き直せない').toBe(true)
      await settle()
      expect(has(input), `${i + 1}回目の後に、入れた内容が窓に残っていない`).toBe(true)
    }
    expect(press(w.run, dialog())).toBe(true)
    await settle()
    expect(await clinic.state(), '読み直した後に送っても記録されない').toContain(w.more.mark)
    expect(dialogOpen()).toBe(false)
  })

  // A の件が409で閉じた後に、別の件 B の操作をしてから、A の窓を開き直す
  const otherEnd: Window = { ...windows['服用終了の時期']!, old: '架空薬C', open: () => press('服用終了にする', entryRow(medical, '架空薬C')), first: inBox(dialog, /終了の時期/, '架空の8月') }
  const otherReason = (section: () => HTMLElement, old: string): Window => ({ ...reasonWindow(section, old), first: inBox(dialog, /理由/, '架空の別の件の理由') })
  const addAllergy = async () => {
    const scene = scenes.アレルギー!
    expect(scene.begin()).toBe(true)
    for (const f of scene.fill) expect(write(f)).toBe(true)
    expect(press('記録する', allergy())).toBe(true)
  }
  const unchanged = async () => void expect(press('変わりない', entryRow(medical, '架空の骨折'))).toBe(true)
  const pairs: Record<string, { other: Window; light: () => Promise<void> }> = {
    'アレルギーの取り消しの理由': { other: otherReason(allergy, '架空の果物'), light: addAllergy },
    '「なし」の出どころ': { other: otherReason(allergy, '架空の果物'), light: addAllergy },
    '既往歴の取り消しの理由': { other: otherReason(medical, '架空薬C'), light: unchanged },
    '他院の薬の取り消しの理由': { other: otherReason(medical, '架空の骨折'), light: unchanged },
    '服用終了の時期': { other: otherEnd, light: unchanged },
  }
  it.each(Object.keys(pairs).flatMap((name) => (['別の件の窓の操作が記録された', '別の件の窓の操作も409', '窓のない操作（記録の段・変わりない）が記録された'] as const).map((what) => [name, what] as const)))('%s（A）が409で閉じた後に、%s。A の窓を開き直すと、入れた内容が残っている（または、消えたと知らせている）。残っていれば記録できる', async (name, what) => {
    const a = windows[name]!
    const { other, light } = pairs[name]!
    const clinic = await start(nurse)
    const conflict = async (w: Window, input: Field) => {
      expect(w.open()).toBe(true)
      expect(write(input)).toBe(true)
      const gate = holdNext(clinic.server, w.path)
      expect(press(w.run, dialog())).toBe(true)
      await gate.sent()
      await gate.release(refused(409, 'version-conflict'))
      if (dialogOpen()) press('やめる', dialog())
      await settle()
    }
    await conflict(a, a.more)
    let said = false
    if (what === '別の件の窓の操作も409') await conflict(other, other.first)
    else if (what === '別の件の窓の操作が記録された') {
      expect(other.open()).toBe(true)
      expect(write(other.first)).toBe(true)
      expect(press(other.run, dialog())).toBe(true)
      await settle()
      expect(await clinic.state()).toContain(other.first.mark)
    } else await light()
    await settle()
    said = told()
    expect(a.open(), 'A の窓を開き直せない').toBe(true)
    await settle()
    if (!said) await expectKept([a.more], clinic, 'A の窓を開き直した後')
    if (!has(a.more)) expect(write(a.more)).toBe(true)
    expect(press(a.run, dialog())).toBe(true)
    await settle()
    expect(await clinic.state(), 'A に入れた内容が記録にない').toContain(a.more.mark)
    if (what !== '別の件の窓の操作も409') return
    // A を記録した後も、B に入れた内容が残っている
    said = said || told()
    expect(other.open(), 'B の窓を開き直せない').toBe(true)
    await settle()
    if (!said) await expectKept([other.first], clinic, 'B の窓を開き直した後')
  })
})

describe('#1492 受入条件2・3（HZ-110。同じ形の欄）：連絡を書いている間・送って待つ間に、ほかの職員が作業を閉じても、書いたものが知らせなしに消えない', () => {
  const scene = scenes.継続管理の連絡!
  /** 書式が消えても、書いたメモを読むだけの文で示していれば、画面に残っていると数える。 */
  const seen = (f: Field) => has(f) || screenText().includes(f.value ?? f.name)
  const afterClosed = async (clinic: Clinic, entries: number, fields: readonly Field[]) => {
    // 閉じたと読み直した：開いている作業の操作の帯がなくなる
    await waitFor(() => expect(screen.queryByRole('button', { name: '作業を閉じる' }), '閉じた作業として読み直していない').toBeNull())
    expect(scene.count(await clinic.state()), '閉じた作業に連絡が入った').toBe(entries)
    expect(told() ? [] : names(fields.filter((f) => !seen(f))), '書いたものが画面になく、消えたことも知らせていない').toEqual([])
  }
  it('書いている間に閉じられ、送って断られた（409 task-closed）', async () => {
    const clinic = await start(scene)
    const entries = scene.count(await clinic.state())
    for (const f of scene.fill) expect(write(f)).toBe(true)
    clinic.closeTask()
    expect(press('記録する', contact())).toBe(true)
    await settle()
    expect(posts(clinic, scene.path)).toBe(1)
    await afterClosed(clinic, entries, scene.fill)
  })
  it('送って待つ間に閉じられ、断られた（409 task-closed）。待つ間に書き足したものも', async () => {
    const { clinic, gate, entries } = await waiting(scene)
    const typed = scene.more.slice(0, 1).filter(write)
    clinic.closeTask()
    await gate.release(recorded)
    await afterClosed(clinic, entries, [...typed, ...scene.fill.slice(0, typed.length > 0 ? 1 : 2)])
  })
  it('書いている間に閉じられ、連絡でない操作（自分に割り当てる）が断られて読み直した', async () => {
    const clinic = await start(scene)
    const entries = scene.count(await clinic.state())
    for (const f of scene.fill) expect(write(f)).toBe(true)
    clinic.closeTask()
    expect(press('自分に割り当てる', document.body)).toBe(true)
    await settle()
    await afterClosed(clinic, entries, scene.fill)
  })
})

describe('#1492 患者の識別（HZ-006・HZ-007・HZ-110）：待つ間に別の患者を開いて書き始めても、前の患者の応答で消えず、混ざらない', () => {
  it.each(
    ['アレルギー', '既往歴', '他院の処方薬'].flatMap((name) =>
      ([
        ['記録された', recorded],
        ['断られた（409）', refused(409, 'request-id-reused')],
        ['分からない（500）', refused(500, 'internal-error')],
      ] as [string, Outcome][]).map(([what, outcome]) => [name, what, outcome] as const),
    ),
  )('%s：P1 の記録が%s。P2 に書いた入力は残り、P1 の知らせも内容も P2 に出ず、P1 の記録は P1 だけに入る', async (name, what, outcome) => {
    const scene = scenes[name]!
    const { clinic, gate } = await waiting(scene)
    openLinkedPatient('e-2')
    await expectLeaveDialog('P1 の応答を待つ間に P2 を開く')
    discard()
    await waitFor(() => expect(banner().textContent).toContain(visits['e-2'].number))
    await waitFor(() => expect(scene.begin()).toBe(true))
    const mine: Field = { ...scene.fill[0]!, value: '架空の P2 の入力' }
    expect(write(mine)).toBe(true)
    await gate.release(outcome)
    expect(has(mine), 'P2 に書いた入力が、P1 の応答で消えた').toBe(true)
    expect(banner().textContent).toContain(visits['e-2'].number)
    expect(scene.section().textContent).not.toMatch(/記録しました|記録できませんでした|記録できたか|受け付けています/)
    expect(screenText()).not.toContain(scene.fill[0]!.value)
    expect(await clinic.state('p-2')).not.toContain(scene.fill[0]!.mark)
    expect((await clinic.state('p-1')).includes(scene.fill[0]!.mark)).toBe(what === '記録された')
    // P2 の段から送れる（P1 の応答待ちを引きずらない）
    for (const f of scene.fill.slice(1)) expect(write(f), `P2 の${f.name}`).toBe(true)
    expect(press('記録する', scene.section())).toBe(true)
    await settle()
    expect(await clinic.state('p-2')).toContain('架空の P2 の入力')
    expect(await clinic.state('p-1')).not.toContain('架空の P2 の入力')
  })

  it('P1 の「なし（確認済み）」の窓が409で閉じ、残した出どころが、P2 の同じ分類の窓に出ない', async () => {
    const w = windows['「なし」の出どころ']!
    const clinic = await start(nurse)
    expect(w.open()).toBe(true)
    expect(write(w.more)).toBe(true)
    const gate = holdNext(clinic.server, w.path)
    expect(press(w.run, dialog())).toBe(true)
    await gate.sent()
    await gate.release(refused(409, 'version-conflict'))
    if (dialogOpen()) press('やめる', dialog())
    await settle()
    openLinkedPatient('e-2')
    await settle()
    if (dialogOpen()) discard()
    await waitFor(() => expect(banner().textContent).toContain(visits['e-2'].number))
    await waitFor(() => expect(w.open()).toBe(true))
    expect(dialog().textContent).toContain('その他のアレルギー')
    expect((w.more.el() as HTMLSelectElement).value, 'P1 で選んだ出どころが、P2 の窓に入っている').toBe('')
  })
})

describe('#1492 申し送り R6（HZ-110）：直している件を、ほかの職員が先に取り消した。書きかけが知らせなしに消えない', () => {
  const byOwnWrite: Record<string, () => Promise<void>> = {
    アレルギーの訂正: async () => {
      expect(press('＋その他のアレルギーを記録する', allergy())).toBe(true)
      const form = () => within(allergy()).getByRole('heading', { name: /^その他のアレルギーを記録する/ }).parentElement!
      expect(write(inBox(form, /^原因/, '架空の金属'))).toBe(true)
      expect(press('記録する', form())).toBe(true)
    },
    既往歴の訂正: async () => void expect(press('変わりない', entryRow(medical, '架空の骨折'))).toBe(true),
    他院の処方薬の訂正: async () => void expect(press('変わりない', entryRow(medical, '架空薬C'))).toBe(true),
  }
  const triggers: Record<string, (name: string, c: Correction) => Promise<void>> = {
    '自分のほかの記録の後の読み直し': async (name) => byOwnWrite[name]!(),
    '窓に戻ったときの自動の読み直し': async () => {
      vi.setSystemTime(new Date(Date.now() + 60_000))
      fireEvent.focus(window)
    },
    'その訂正を送って断られた（409）後の読み直し': async (_name, c) => sendCorrection(c),
  }
  it.each(Object.keys(corrections).flatMap((name) => Object.keys(triggers).map((t) => [name, t] as const)))('%s：%s で件がなくなっても、直した内容が画面に残るか、残っていないと知らせる', async (name, trigger) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    await clinic.retract(c.old)
    const reads = () => clinic.server.calls.filter((x) => x.method === 'GET' && new RegExp(`/p-1/${c.section === allergy ? 'allergies' : 'medical-background'}`).test(x.path)).length
    const earlier = reads()
    await triggers[trigger]!(name, c)
    await waitFor(() => expect(reads(), '読み直していない').toBeGreaterThan(earlier))
    await settle()
    expect(entryRow(c.section, c.old), '取り消された件が、直せる件として残っている').toBeNull()
    await expectKept([c.first], clinic, '件がなくなった後')
  })
})

describe('#1492 申し送り R5（受入条件2。HZ-110）：既往歴・他院の処方薬と訂正でも、記録できたか分からないときに「記録していない」と言い切らない', () => {
  const unclearOf = (words: string) => `架空　春子さんの${words}を記録できたか分かっていません`
  const inputOf = (words: string) => `架空　春子さんの${words}に、記録していない入力があります`
  const ask = async (where: string): Promise<string> => {
    fireEvent.click(navButton('受付一覧'))
    const said = (await expectLeaveDialog(where)).textContent
    await stay()
    return said
  }
  it.each(['既往歴', '他院の処方薬', '既往歴（診察画面）'])('%s：送る前・送っている間・分からない後・断られた後', async (name) => {
    const scene = scenes[name]!
    const words = '既往歴・他院の処方薬'
    const clinic = await start(scene)
    scene.begin()
    for (const f of scene.fill) write(f)
    expect(await ask('送る前')).toContain(inputOf(words))
    const gate = holdNext(clinic.server, scene.path)
    press('記録する', scene.section())
    await gate.sent()
    expect(await ask('送っている間')).toContain(unclearOf(words))
    await gate.release(lostAfter)
    expect(await ask('分からない後')).toContain(unclearOf(words))
    // 書き直した段は、前の送信の結果を引き継がない。断られたら「記録していない」
    expect(press('やめる', scene.section())).toBe(true)
    scene.begin()
    for (const f of scene.fill) expect(write(f), f.name).toBe(true)
    const again = holdNext(clinic.server, scene.path)
    press('記録する', scene.section())
    await again.sent()
    await again.release(refused(400, 'validation'))
    expect(await ask('断られた後')).toContain(inputOf(words))
  })

  it.each(Object.keys(corrections).flatMap((name) => ([['分からない', lostAfter, unclearOf], ['断られた', refused(400, 'validation'), inputOf]] as [string, Outcome, (w: string) => string][]).map(([what, outcome, says]) => [name, what, outcome, says] as const)))('%s：%s後', async (name, _what, outcome, says) => {
    const c = corrections[name]!
    const clinic = await beginCorrection(c)
    const gate = holdNext(clinic.server, versions)
    sendCorrection(c)
    await gate.sent()
    await gate.release(outcome)
    if (dialogOpen()) press('やめる', dialog())
    await settle()
    expect(await ask('訂正の後')).toContain(says(c.words))
  })
})

describe('#1492 申し送り（コメント1。途中で止まった。HZ-110）：読み直しに失敗しても、書きかけが知らせなしに消えない', () => {
  const failures: [string, () => Response][] = [['500', () => problem(500, 'internal-error')], ['通信が切れた', offline], ['404', () => problem(404, 'not-found')]]
  it.each(['アレルギー', '既往歴'].flatMap((name) => failures.map(([what, answer]) => [name, what, answer] as const)))('%s の書きかけがあるまま住所を変え、基本情報の読み直しが失敗した（%s）：入力が画面に残るか、どの節の入力が失われたかを知らせる', async (name, _what, answer) => {
    const scene = scenes[name]!
    const clinic = await start(scene)
    scene.begin()
    for (const f of scene.fill) write(f)
    let saved = false
    before(clinic.server, (c) => {
      if (c.method === 'POST' && c.path === '/api/patients/p-1/demographics-versions') {
        saved = true
        return reply({ versionId: 'v-2', sameKanaAndBirthDatePatientCount: null }, 201)
      }
      return saved && c.method === 'GET' && c.path === '/api/patients/p-1' ? answer() : undefined
    })
    click('住所・電話番号を変更する')
    change(screen.getByLabelText('住所'), '架空県架空市9-9')
    click('保存する', addressForm())
    await waitFor(() => expect(saved).toBe(true))
    await settle()
    await expectKept([scene.fill[0]!], clinic, '基本情報の読み直しに失敗した後')
    if (!has(scene.fill[0]!)) expect(screenText(), 'どの節の入力が失われたかがない').toMatch(new RegExp(name))
    expect(writes(clinic.server).filter((w) => scene.path.test(w))).toEqual([])
  })

  it.each(sceneNames.filter((n) => n !== '継続管理の連絡'))('%s：記録の応答も、その後の読み直しも失敗した。［読み直す］で読めたら、送ったものも待つ間に書いたものも残っている', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate } = await waiting(scene)
    const typed = scene.more.filter(write)
    let down = true
    before(clinic.server, (c) => (down && c.method === 'GET' && /\/p-1\/(allergies|medical-background)/.test(c.path) ? problem(500, 'internal-error') : undefined))
    await gate.release(refused(500, 'internal-error'))
    down = false
    expect(press('読み直す', scene.section())).toBe(true)
    await settle()
    await expectKept(typed.length > 0 ? typed : [scene.fill[0]!], clinic, '読み直した後')
  })
})

describe('#1492 対照（止めすぎない）', () => {
  it.each(['アレルギー', '既往歴', '他院の処方薬', '継続管理の連絡'])('%s：何も書き足さなければ、記録された後は段が閉じ、続けて別の件を記録できる', async (name) => {
    const scene = scenes[name]!
    const { clinic, gate, entries } = await waiting(scene)
    await gate.release(recorded)
    expect(scene.fill.filter(has).map((f) => f.name), '記録した段が開いたまま').toEqual([])
    expect(told()).toBe(false)
    expect(scene.begin() && (name !== '継続管理の連絡' || scene.another.begin())).toBe(true)
    await settle()
    const next: Field[] = scene.fill.map((f) => (f.value !== null && f.value.startsWith('架空') ? { ...f, value: `${f.value}の2件目` } : f))
    for (const f of next) expect(write(f), f.name).toBe(true)
    expect(press('記録する', scene.section())).toBe(true)
    await settle()
    const state = await clinic.state()
    expect(scene.count(state)).toBe(entries + 2)
    expect(state).toContain('の2件目')
  })

  it('アレルギーの応答を待つ間に、既往歴の段に書いたものは残り、それも記録できる', async () => {
    const { clinic, gate } = await waiting(scenes.アレルギー!)
    const other = scenes.既往歴!
    const typed = other.begin() ? other.fill.filter(write) : []
    await gate.release(recorded)
    expect(typed.filter((f) => !has(f)).map((f) => f.name)).toEqual([])
    if (typed.length === 0) other.begin()
    for (const f of other.fill) expect(has(f) || write(f), f.name).toBe(true)
    expect(press('記録する', medical())).toBe(true)
    await settle()
    const state = await clinic.state()
    for (const f of [...scenes.アレルギー!.fill, ...other.fill]) expect(state).toContain(f.mark)
  })
})

/** 種を固定した乱数（mulberry32）。 */
function random(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

describe('#1492 操作の順番を変えても成り立つこと（HZ-110）', () => {
  it.each([1496, 14920, 20261231])('種 %i：段を開く・書く・送る・応答が届く・［やめる］・直す・訂正の窓を閉じるをどの順でしても、書いたものは［やめる］を押すまで知らせなしに消えない', async (seed) => {
    const next = random(seed)
    const pick = <T,>(list: readonly T[]): T => list[Math.floor(next() * list.length)]!
    const clinic = await start(nurse)
    const cards = [
      { section: allergy, begin: ['＋薬のアレルギーを記録する', '＋食物のアレルギーを記録する', '＋その他のアレルギーを記録する'], path: /\/allergies\/entries/ },
      { section: medical, begin: ['＋既往を記録する', '＋他院の薬を記録する'], path: /\/medical-background\/.*entries/ },
    ]
    type Card = (typeof cards)[number]
    const gates = new Map<Card, ReturnType<typeof holdNext>>()
    /** 今も残っているはずの、職員が書いた文字。 */
    let live: string[] = []
    let n = 0
    const boxes = (scope: ParentNode) => [...scope.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input:not([type="radio"]), textarea')]
    const values = (scope: ParentNode) => boxes(scope).map((b) => b.value)
    const typeInto = (box: HTMLInputElement | HTMLTextAreaElement) => {
      const value = `架空の入力${++n}番`
      live = [...live.filter((v) => v !== box.value), value]
      change(box, value)
    }
    /** そのボタンのある段。 */
    const formOf = (button: HTMLElement): HTMLElement => {
      let form = button
      while (form.parentElement !== null && form.querySelector('input') === null) form = form.parentElement
      return form
    }
    const send = async (card: Card, name: string, scope: HTMLElement): Promise<boolean> => {
      const b = within(scope).queryByRole('button', { name })
      if (gates.has(card) || b === null || !usable(b)) return false
      const gate = holdNext(clinic.server, card.path)
      fireEvent.click(b)
      await gate.sent()
      gates.set(card, gate)
      return true
    }
    const outcomes: [string, Outcome][] = [['記録された', recorded], ['400', refused(400, 'validation')], ['500', refused(500, 'internal-error')], ['切断。実は記録された', lostAfter]]
    const operations: Record<string, () => Promise<boolean>> = {
      段を開く: async () => {
        const card = pick(cards)
        return press(pick(card.begin), card.section())
      },
      直す: async () => press('直す', pick(cards).section(), Math.floor(next() * 2)),
      書く: async () => {
        const box = pick(boxes(screen.getByRole('main')).filter(usable))
        if (box === undefined) return false
        typeInto(box)
        return true
      },
      送る: async () => {
        // 記録の段がなければ開き、必須の欄を埋めてから送る（直す段と同時に出ていることがあるので、記録の段だけを見る）
        const card = pick(cards)
        if (dialogOpen() || gates.has(card)) return false
        const find = () => within(card.section()).queryByRole('button', { name: '記録する' })
        if (find() === null) press(pick(card.begin), card.section())
        const button = find()
        if (button === null) return false
        const form = formOf(button)
        const required = quietly(() => within(form).getByRole<HTMLInputElement>('textbox', { name: /（必須）/ }))
        if (required !== null && required.value === '' && usable(required)) typeInto(required)
        for (const f of [inSelect(() => form, 'self_report'), inRadio(() => form, '市販薬・サプリメント', '')]) if (f.el() !== null && !has(f)) quietly(() => write(f)) // 記録の段と直す段が同時に出ていると、処方元の選びが表示に出ないことがある（main に前からある。PR の本文）
        return send(card, '記録する', form)
      },
      訂正を送る: async () => {
        const card = pick(cards)
        if (gates.has(card) || !press('訂正を確かめる', card.section())) return false
        return send(card, '訂正する', dialog())
      },
      やめる: async () => {
        if (dialogOpen()) return press('やめる', dialog())
        const section = pick(cards).section()
        const b = pick(within(section).queryAllByRole('button', { name: 'やめる' }))
        if (b === undefined || !usable(b)) return false
        const gone = values(formOf(b))
        fireEvent.click(b)
        live = live.filter((v) => !gone.includes(v))
        return true
      },
      応答が届く: async () => {
        const [card, gate] = [...gates][0] ?? []
        if (card === undefined || gate === undefined) return false
        gates.delete(card)
        const [name, outcome] = pick(outcomes)
        steps.push(name)
        await gate.release(outcome)
        return true
      },
    }
    const names = Object.keys(operations)
    const done = Object.fromEntries(names.map((o) => [o, 0])) as Record<string, number>
    const steps: string[] = []
    for (let i = 0; i < 90; i++) {
      // 応答を待つ間は、書く・段を替える操作を挟んでから応答を届ける。待っていなければ、送るほうへ寄せる
      const name = pick([...names, '書く', ...(gates.size > 0 ? ['書く', 'やめる', '段を開く', '応答が届く'] : ['送る', '送る', '訂正を送る'])])
      steps.push(name)
      if (await operations[name]!()) done[name]!++
      await settle()
      const shown = values(document)
      const missing = live.filter((v) => !shown.includes(v))
      if (missing.length === 0) continue
      const state = await clinic.state()
      const lost = missing.filter((v) => !state.includes(v))
      expect(told() ? [] : lost, `種 ${seed}、操作の列：${steps.join('→')}`).toEqual([])
      live = live.filter((v) => shown.includes(v))
    }
    expect(Object.entries(done).filter(([, k]) => k === 0).map(([o]) => o), '1回も通らなかった操作').toEqual([])
    // 残っているだけでなく、記録まで進める：応答を届けて窓を閉じ、残っている段を（直す段から先に）送り終えると、書いたものが全部記録にある
    for (const gate of gates.values()) await gate.release(recorded)
    if (dialogOpen()) press('やめる', dialog())
    await settle()
    for (const card of cards)
      for (const name of ['訂正を確かめる', '訂正を確かめる', '記録する', '記録する', '記録する']) {
        const button = within(card.section()).queryByRole('button', { name })
        if (button === null) continue
        const form = formOf(button)
        const required = quietly(() => within(form).getByRole<HTMLInputElement>('textbox', { name: /（必須）/ }))
        if (required?.value === '') typeInto(required)
        for (const f of [inSelect(() => form, 'self_report'), inRadio(() => form, '市販薬・サプリメント', '')]) if (f.el() !== null && !has(f)) write(f)
        press(name, card.section())
        if (dialogOpen()) press('訂正する', dialog())
        await settle()
      }
    const state = await clinic.state()
    expect(live.filter((v) => !state.includes(v)), `種 ${seed}：残った段を送っても記録に入らない。操作の列：${steps.join('→')}`).toEqual([])
  })
})

describe('試験の部品：偽のサーバーが、二重送信・取り消し・別の患者を、設計メモのとおりに答える', () => {
  it('同じ鍵・同じ中身は200で足さず、中身が違えば409。取り消した件は読みから消え、P2 には何も入らない', async () => {
    const clinic = await serveBackgrounds()
    const send = async (path: string, body: Json) => (await fetch(`/api/patients/p-1/${path}`, { method: 'POST', body: JSON.stringify({ patientId: 'p-1', ...body }) })).status
    const content = { requestId: 'x-1', category: 'drug', cause: '架空の目印', symptom: null }
    const entries = async () => count(/"cause"/g)(await clinic.state())
    const first = await entries()
    expect([await send('allergies/entries', content), await send('allergies/entries', content), await send('allergies/entries', { ...content, symptom: '架空の症状' })]).toEqual([201, 200, 409])
    expect(await entries()).toBe(first + 1)
    expect(await send('allergies/entries/al-p-1/retraction', { expectedVersionId: 'alv-p-1', reason: '架空の理由' })).toBe(201)
    expect(await send('allergies/entries/al-p-1/retraction', { expectedVersionId: 'alv-p-1', reason: '架空の理由' })).toBe(409)
    expect(await entries()).toBe(first)
    expect(await clinic.state('p-2')).not.toMatch(/架空の目印|架空の理由/)
    expect(careTaskPatient.name).not.toBe('架空　春子')
    // ほかの職員が先に訂正した件は、古い版では取り消せない。閉じた作業には連絡を足せない
    await clinic.correct('架空の胃潰瘍', '架空の別の職員の訂正')
    expect(await send('medical-background/entries/mh-p-1/retraction', { expectedVersionId: 'mhv-p-1', reason: '架空の古い版' })).toBe(409)
    expect(await clinic.state()).toContain('架空の別の職員の訂正')
    clinic.closeTask()
    expect((await fetch('/api/care/tasks/t-3/contacts', { method: 'POST', body: JSON.stringify({ clientRequestId: 'x-2', result: 'reached' }) })).status).toBe(409)
    expect(await clinic.state()).not.toMatch(/架空の古い版|"reached"/)
  })
})
