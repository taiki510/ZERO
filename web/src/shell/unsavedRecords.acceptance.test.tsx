// #1386（リスクA）の実装前の受入テスト（受入条件1・2・4）：アレルギー・既往歴・他院の処方薬の記録の段、継続管理の連絡の記録、設定の3画面の入力を、確かめなしに捨てない。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1386 の本文、#1363 の【画面の設計】（条件は1か所。入力があるあいだだけ出す）、web-shell.md 2.2、UI-3-8・UI-5-8・UI-6-3、HZ-110。
// 「移るのをやめた・移れなかった」（受入条件3）は unsavedStayed.acceptance.test.tsx。
// 確かめの文は、患者に結び付く入力では失う患者の氏名（別の患者を開くなら両方。UI-3-8）だけを見る。ほかの言い回しは決めない。
import { configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { callsTo, openFromReception, problem, show, visits, type Server } from '../questionnaires/testkit.test'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  asAdmin, banner, before, careTaskPatient, change, click, clinicDoctor, clinicNurse, currentNav, discard, addressForm, expectLeaveDialog, facilityName, leaveDialog, logoutTitle, navButton, openBasics, openContactForm, openHistoryInExam, openLinkedPatient, sectionOf, serveClinic, settle, stay, writes,
} from './unsavedKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const typed = '架空の書きかけ'
const haruko = '架空　春子'
const allergy = () => sectionOf(/^アレルギー/)
const medical = () => sectionOf(/^既往歴・他院の処方薬/)
const text = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole<HTMLInputElement>('textbox', { name })
const radio = (name: string, scope: HTMLElement = document.body) => within(scope).getByRole<HTMLInputElement>('radio', { name })
const source = () => within(medical()).getByRole<HTMLSelectElement>('combobox', { name: /^出どころ/ })
const contact = () => screen.getByRole('group', { name: /への連絡を記録する$/ })

type Scene = {
  who: Session
  /** 画面を開き、記録・訂正の段があれば開く（まだ何も入れていない）。 */
  open: () => Promise<unknown>
  /** 入力を1つ入れる。 */
  enter: () => void
  /** 入れた値が、今も画面に残っているか。段や画面がなければ偽。 */
  has: () => boolean
  /** 入力をなくす（消す・元に戻す・選び直す・［やめる］）。 */
  undo: () => void
  /** 患者に結び付く入力なら、失う患者の氏名。設定の画面は null。 */
  patient: string | null
  /** 移る先（左の列）。 */
  to: string
}
const shows = (find: () => HTMLInputElement | HTMLSelectElement, value: string) => () => {
  try {
    return find().value === value
  } catch {
    return false
  }
}
const isOn = (find: () => HTMLInputElement) => () => {
  try {
    return find().checked
  } catch {
    return false
  }
}
const nurseAt = { who: clinicNurse, patient: haruko, to: '受付一覧' }
const onBasics = (press: () => void) => async () => {
  await openBasics('e-1')
  press()
}
const addAllergy = (label: string) => onBasics(() => click(`＋${label}のアレルギーを記録する`))
const care = { who: clinicNurse, patient: careTaskPatient.name, to: '受付一覧', open: openContactForm }
const setting = (name: string, ready: () => Promise<unknown>) => ({
  who: asAdmin,
  patient: null,
  to: '継続管理の設定',
  open: async () => {
    fireEvent.click(navButton(name))
    await ready()
  },
})
const labels = setting('受付の状態の名前の設定', () => screen.findByRole('textbox', { name: '診察中の新しい名前' }))
const facility = setting('医療機関の情報の設定', () => screen.findByRole('textbox', { name: /^名称/ }))
const billing = setting('会計連携の設定', () => screen.findByRole('textbox', { name: /^変える理由/ }))
const owners = () => screen.getAllByRole<HTMLInputElement>('radio')

const records: Record<string, Scene> = {
  'アレルギーを記録する（原因）': {
    ...nurseAt, open: addAllergy('薬'), enter: () => change(text(/^原因/, allergy()), typed), has: shows(() => text(/^原因/, allergy()), typed), undo: () => change(text(/^原因/, allergy()), ''),
  },
  'アレルギーを記録する（食物。症状だけ）': {
    ...nurseAt, open: addAllergy('食物'), enter: () => change(text(/^症状/, allergy()), typed), has: shows(() => text(/^症状/, allergy()), typed), undo: () => click('やめる', allergy()),
  },
  'アレルギーを直す（症状）': {
    ...nurseAt, open: onBasics(() => click('直す', allergy())), enter: () => change(text(/^症状/, allergy()), typed), has: shows(() => text(/^症状/, allergy()), typed), undo: () => change(text(/^症状/, allergy()), '発疹'),
  },
  '既往を記録する（病名）': {
    ...nurseAt, open: onBasics(() => click('＋既往を記録する')), enter: () => change(text(/^病名/, medical()), typed), has: shows(() => text(/^病名/, medical()), typed), undo: () => change(text(/^病名/, medical()), ''),
  },
  '既往を記録する（出どころだけ）': {
    ...nurseAt, open: onBasics(() => click('＋既往を記録する')), enter: () => change(source(), 'family_report'), has: shows(source, 'family_report'), undo: () => change(source(), ''),
  },
  '既往を直す（時期）': {
    ...nurseAt, open: onBasics(() => click('直す', medical())), enter: () => change(text(/^時期/, medical()), typed), has: shows(() => text(/^時期/, medical()), typed), undo: () => change(text(/^時期/, medical()), '2010年'),
  },
  '他院の薬を記録する（薬の名前）': {
    ...nurseAt, open: onBasics(() => click('＋他院の薬を記録する')), enter: () => change(text(/^薬の名前/, medical()), typed), has: shows(() => text(/^薬の名前/, medical()), typed), undo: () => change(text(/^薬の名前/, medical()), ''),
  },
  '他院の薬を記録する（処方元だけ）': {
    ...nurseAt, open: onBasics(() => click('＋他院の薬を記録する')), enter: () => void fireEvent.click(radio('市販薬・サプリメント', medical())), has: isOn(() => radio('市販薬・サプリメント', medical())), undo: () => click('やめる', medical()),
  },
  '診察画面で既往を記録する（病名）': {
    ...nurseAt,
    who: clinicDoctor,
    open: async () => {
      await openFromReception('e-1', '診察画面を開く')
      await openHistoryInExam()
      click('＋既往を記録する')
    },
    enter: () => change(text(/^病名/, medical()), typed),
    has: shows(() => text(/^病名/, medical()), typed),
    undo: () => change(text(/^病名/, medical()), ''),
  },
  '継続管理の連絡の記録（メモ）': { ...care, enter: () => change(text(/^メモ/, contact()), typed), has: shows(() => text(/^メモ/, contact()), typed), undo: () => change(text(/^メモ/, contact()), '') },
  '継続管理の連絡の記録（結果だけ）': { ...care, enter: () => void fireEvent.click(radio('つながった', contact())), has: isOn(() => radio('つながった', contact())), undo: () => click('やめる', contact()) },
  '継続管理の連絡の記録（試みた日だけ）': { ...care, enter: () => change(text(/^試みた日/, contact()), '2026/12/16'), has: shows(() => text(/^試みた日/, contact()), '2026/12/16'), undo: () => change(text(/^試みた日/, contact()), '2026/12/17') },
}
const settings: Record<string, Scene> = {
  '会計連携の設定（変える理由だけ）': { ...billing, enter: () => change(text(/^変える理由/), typed), has: shows(() => text(/^変える理由/), typed), undo: () => change(text(/^変える理由/), '') },
  '会計連携の設定（持ち主の選びだけ）': { ...billing, enter: () => void fireEvent.click(owners()[1]!), has: isOn(() => owners()[1]!), undo: () => void fireEvent.click(owners()[0]!) },
  '受付の状態の名前（新しい名前）': { ...labels, enter: () => change(text('診察中の新しい名前'), typed), has: shows(() => text('診察中の新しい名前'), typed), undo: () => change(text('診察中の新しい名前'), '診察中') },
  '受付の状態の名前（変える理由だけ）': { ...labels, enter: () => change(text(/^変える理由/), typed), has: shows(() => text(/^変える理由/), typed), undo: () => change(text(/^変える理由/), '') },
  '医療機関の情報（名称）': { ...facility, enter: () => change(text(/^名称/), typed), has: shows(() => text(/^名称/), typed), undo: () => change(text(/^名称/), facilityName) },
}
const scenes = Object.entries({ ...records, ...settings })
const start = async (scene: Scene): Promise<Server> => {
  const { server } = serveClinic()
  show(scene.who)
  await scene.open()
  await settle()
  return server
}
const goAway = (scene: Scene) => fireEvent.click(navButton(scene.to))

describe('#1386 受入条件1・2（UI-3-8・UI-6-3・HZ-110）：記録していない入力があれば、画面の中の移動・ログアウト・再読み込みの前に確かめる', () => {
  it.each(scenes)('%s：移る前に確かめが出て、残ると画面も入力もそのまま。もう一度移ろうとしても出る。捨てると移り、何も送らない', async (name, scene) => {
    const server = await start(scene)
    scene.enter()
    expect(scene.has(), '入力を入れられていない').toBe(true)
    await settle()
    const at = currentNav()
    for (const nth of ['1回目', '残った後の2回目']) {
      goAway(scene)
      const dialog = await expectLeaveDialog(`${name}（${nth}）`)
      if (scene.patient !== null) expect(dialog.textContent, '確かめに、入力を失う患者の氏名がない').toContain(scene.patient)
      await stay()
      expect(scene.has(), '残ったのに、入力が消えた').toBe(true)
      expect(currentNav()).toEqual(at)
    }
    click('ログアウト')
    await expectLeaveDialog(`${name}（ログアウト）`, logoutTitle)
    await stay()
    expect(scene.has()).toBe(true)
    goAway(scene)
    await expectLeaveDialog(name)
    discard()
    await waitFor(() => expect(currentNav()).toEqual([scene.to]))
    expect(scene.has()).toBe(false)
    expect(leaveDialog()).toBeNull()
    await expectNoAsk(`${name}を捨てて移った後`)
    expect(writes(server)).toEqual([])
  })

  it.each(scenes)('%s：再読み込み・閉じる・戻るでも、入力があるあいだだけブラウザの確かめが出る', async (name, scene) => {
    const server = await start(scene)
    await expectNoAsk(`${name}を開いただけ`)
    scene.enter()
    await expectAsks(name)
    expect(scene.has()).toBe(true)
    expect(leaveDialog()).toBeNull()
    scene.undo()
    await expectNoAsk(`${name}の入力をなくした後`)
    expect(writes(server)).toEqual([])
  })
})

describe('#1386 受入条件4（UI-5-8）：入力がなければ、確かめは出ない', () => {
  it.each(scenes)('%s：段や画面を開いただけ・入力をなくした後は、確かめなしに移る', async (_name, scene) => {
    await start(scene)
    goAway(scene)
    await settle()
    expect(screen.queryByRole('dialog'), '開いただけで確かめが出た').toBeNull()
    await waitFor(() => expect(currentNav()).toEqual([scene.to]))
    await scene.open()
    await settle()
    scene.enter()
    scene.undo()
    await settle()
    goAway(scene)
    await settle()
    expect(screen.queryByRole('dialog'), '入力をなくした後に確かめが出た').toBeNull()
    await waitFor(() => expect(currentNav()).toEqual([scene.to]))
  })
})

describe('#1386 受入条件1（患者の識別。UI-3-8・REQ-204 の3・HZ-006）：別の患者を開く前に、どの患者の入力を捨てるかを確かめ、入力を引き継がない', () => {
  it.each(['アレルギーを記録する（原因）', '既往を記録する（病名）', '診察画面で既往を記録する（病名）'])('%s：確かめに両方の患者の氏名が出る。残れば P1 のまま。捨てれば P2 が開き、P1 の書きかけはどこにも出ない', async (name) => {
    const scene = records[name]!
    const server = await start(scene)
    scene.enter()
    await settle()
    openLinkedPatient('e-2')
    const dialog = await expectLeaveDialog(name)
    for (const who of [haruko, '架空　栄子']) expect(dialog.textContent).toContain(who)
    expect(banner().textContent).toContain(visits['e-1'].number)
    await stay()
    expect(scene.has()).toBe(true)
    expect(banner().textContent).toContain(visits['e-1'].number)
    expect(server.calls.filter((c) => c.path.startsWith('/api/patients/p-2'))).toEqual([])
    openLinkedPatient('e-2')
    await expectLeaveDialog(name)
    discard()
    await waitFor(() => expect(banner().textContent).toContain('架空　栄子'))
    await expectNoAsk('P2 を開いた後')
    const add = name.startsWith('アレルギー') ? '＋薬のアレルギーを記録する' : '＋既往を記録する'
    fireEvent.click(await screen.findByRole('button', { name: add }))
    expect(screen.getAllByRole<HTMLInputElement>('textbox').map((b) => b.value)).not.toContain(typed)
    expect(document.body.textContent).not.toContain(typed)
    expect(writes(server)).toEqual([])
  })
})

describe('#1386 受入条件1・4：1つの画面に入力が2つあるとき（1つがなくなっても、残りを確かめる）', () => {
  const inputs = {
    アレルギー: { enter: () => { click('＋薬のアレルギーを記録する'); change(text(/^原因/, allergy()), typed) }, cancel: () => click('やめる', allergy()), left: () => text(/^原因/, allergy()).value },
    既往歴: { enter: () => { click('＋既往を記録する'); change(text(/^病名/, medical()), typed) }, cancel: () => click('やめる', medical()), left: () => text(/^病名/, medical()).value },
    住所: { enter: () => { click('住所・電話番号を変更する'); change(screen.getByLabelText('住所'), typed) }, cancel: () => click('やめる', addressForm()), left: () => screen.getByLabelText<HTMLInputElement>('住所').value },
  }
  type Key = keyof typeof inputs
  it.each([
    ['アレルギー', '既往歴'], ['既往歴', 'アレルギー'], ['アレルギー', '住所'], ['住所', 'アレルギー'], ['住所', '既往歴'], ['既往歴', '住所'],
  ] as [Key, Key][])('%s と %s を書き、先のほうをやめる：後のほうが残っているので、移る前に確かめる。後のほうもやめたら出ない', async (first, second) => {
    serveClinic()
    show(clinicNurse)
    await openBasics('e-1')
    inputs[first].enter()
    inputs[second].enter()
    await settle()
    inputs[first].cancel()
    await expectAsks(`${second}が残っている`)
    fireEvent.click(navButton('受付一覧'))
    await expectLeaveDialog(`${second}が残っている`)
    await stay()
    expect(inputs[second].left()).toBe(typed)
    inputs[second].cancel()
    await expectNoAsk('どちらもやめた後')
    fireEvent.click(navButton('受付一覧'))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  // 保険の入力の段は、同じ患者のまま別の画面へ移るだけなら残るので確かめない（insurance.md 13.6）。その近道で、一緒に書いた記録していない入力まで素通りさせない
  it('保険の入力の段とアレルギーを書く：同じ患者のまま移るだけでも、アレルギーの入力が残っていれば確かめる。残ってアレルギーをやめれば、保険だけなので確かめなしに移り、保険の入力は残る', async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'GET' && c.path === '/api/patients/p-1/insurances' ? new Response(JSON.stringify({ patientId: 'p-1', insurances: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } }) : undefined))
    show({ ...clinicNurse, permissions: [...clinicNurse.permissions, 'insurance.record', 'insurance.record.view'] })
    await openBasics('e-1')
    fireEvent.click(await screen.findByRole('button', { name: '主保険を記録する' }))
    const insurer = () => screen.getByRole<HTMLInputElement>('textbox', { name: /^保険者番号/ })
    change(insurer(), '06000003')
    inputs.アレルギー.enter()
    await settle()
    fireEvent.click(navButton('受付一覧'))
    expect((await expectLeaveDialog('保険とアレルギー')).textContent).toContain(haruko)
    await stay()
    expect([inputs.アレルギー.left(), insurer().value]).toEqual([typed, '06000003'])
    inputs.アレルギー.cancel()
    await settle()
    fireEvent.click(navButton('受付一覧'))
    await settle()
    expect(leaveDialog()).toBeNull()
    await waitFor(() => expect(currentNav()).toEqual(['受付一覧']))
    fireEvent.click(navButton('基本情報'))
    await waitFor(() => expect(insurer().value).toBe('06000003'))
    expect(writes(server)).toEqual([])
  })

  it('診察画面で、記録の下書きは離れる前に保存できても、既往の書きかけが残っていれば、移る前に確かめる（保存できたことを理由に、黙って捨てない）', async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'POST' && c.path === '/api/encounters/e-1/records' ? new Response(JSON.stringify({ recordId: 'r-1', revision: 1 }), { status: 201, headers: { 'Content-Type': 'application/json' } }) : undefined))
    before(server, (c) => (c.path === '/api/records/r-1/draft' ? new Response(JSON.stringify({ revision: 2, lastDraftedAt: '2026-12-17T01:31:00Z', clinicalAtOutsideServiceDate: false }), { status: 200, headers: { 'Content-Type': 'application/json' } }) : undefined))
    show(clinicDoctor)
    const scene = records['診察画面で既往を記録する（病名）']!
    await scene.open()
    scene.enter()
    change(text(/^S（患者の訴え）/), '架空の訴え')
    await settle()
    fireEvent.click(navButton('受付一覧'))
    const dialog = await expectLeaveDialog('記録は保存でき、既往の書きかけが残っている')
    expect(dialog.textContent).toContain(haruko)
    await stay()
    expect(scene.has()).toBe(true)
    expect(callsTo(server, 'POST', /\/records$/), '記録の下書きは、離れる前に保存する').toHaveLength(1)
  })
})

describe('#1386 受入条件1：診察画面で、書きかけが見えていなくても（［畳む］・別のタブ）、残っていれば確かめる', () => {
  it.each([
    ['［畳む］', (): void => void click('畳む', medical()), (): void => void click('開く', medical())],
    ['「前回まで」のタブ', (): void => void fireEvent.click(screen.getByRole('tab', { name: /^前回まで/ })), (): void => void fireEvent.click(screen.getByRole('tab', { name: /^病名・既往歴/ }))],
  ])('%s：確かめが出て、戻ると入力が残っている', async (name, hide, back) => {
    const scene = records['診察画面で既往を記録する（病名）']!
    await start(scene)
    scene.enter()
    hide()
    expect(scene.has()).toBe(false)
    await expectAsks(name)
    goAway(scene)
    await expectLeaveDialog(name)
    await stay()
    back()
    expect(scene.has()).toBe(true)
  })
})

describe('#1386 受入条件1・2・4：記録を送っている間・失敗した後は出て、記録し終えたら出ない', () => {
  type Sent = { scene: Scene; ready: () => void; submit: () => void; path: RegExp; done: RegExp }
  const confirmLabels = async () => {
    click('内容を確かめて保存する')
    click('保存する', await screen.findByRole('dialog'))
  }
  const sent: Record<string, Sent> = {
    アレルギー: { scene: records['アレルギーを記録する（原因）']!, ready: () => undefined, submit: () => click('記録する', allergy()), path: /\/p-1\/allergies\/entries$/, done: /薬のアレルギーを記録しました/ },
    既往歴: { scene: records['既往を記録する（病名）']!, ready: () => change(source(), 'self_report'), submit: () => click('記録する', medical()), path: /\/p-1\/medical-background\/medical-history\/entries$/, done: /既往歴を記録しました/ },
    継続管理の連絡: { scene: records['継続管理の連絡の記録（メモ）']!, ready: () => void fireEvent.click(radio('つながった', contact())), submit: () => click('記録する', contact()), path: /\/t-3\/contacts$/, done: /連絡を記録しました/ },
    会計連携の設定: { scene: settings['会計連携の設定（変える理由だけ）']!, ready: () => void fireEvent.click(owners()[1]!), submit: () => click('設定を変える'), path: /receipt_visit_owner$/, done: /レセコンの受付の持ち主を変えました/ },
    受付の状態の名前: { scene: settings['受付の状態の名前（変える理由だけ）']!, ready: () => change(text('診察中の新しい名前'), '診ています'), submit: () => void confirmLabels(), path: /status_labels$/, done: /受付の状態の名前を保存しました/ },
    医療機関の情報: { scene: settings['医療機関の情報（名称）']!, ready: () => undefined, submit: () => click('医療機関の情報を保存する'), path: /facility-profile\/versions$/, done: /医療機関の情報を保存しました/ },
  }
  const busyWindow = (): HTMLElement | null => screen.queryByRole('dialog', { name: '受付の状態の名前を保存する' })

  it.each(Object.entries(sent))('%s', async (name, { scene, ready, submit, path, done }) => {
    const server = await start(scene)
    scene.enter()
    ready()
    let release: () => void = () => undefined
    let failed = false
    before(server, (c) => {
      if (failed || c.method === 'GET' || !path.test(c.path)) return undefined
      failed = true
      return new Promise<Response>((r) => { release = () => r(problem(500, 'internal-error')) })
    })
    const count = (): number => server.calls.filter((c) => c.method !== 'GET' && path.test(c.path)).length
    submit()
    await waitFor(() => expect(count()).toBe(1))
    await expectAsks(`${name}を送っている間`)
    release()
    await settle()
    await expectAsks(`${name}の記録に失敗した後`)
    // 名前の設定は、確かめの窓が開いたまま。閉じてから移ろうとする
    if (busyWindow() !== null) click('やめる', busyWindow()!)
    expect(scene.has(), '失敗したのに入力が消えた').toBe(true)
    goAway(scene)
    await expectLeaveDialog(`${name}の記録に失敗した後`)
    await stay()
    submit()
    await waitFor(() => expect(count()).toBe(2))
    await screen.findByText(done)
    await expectNoAsk(`${name}を記録し終えた後`)
    goAway(scene)
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(currentNav()).toEqual([scene.to]))
  })
})

describe('#1386 受入条件2：継続管理の作業を離れるほかの操作でも、連絡の書きかけを確かめなしに捨てない', () => {
  const scene = records['継続管理の連絡の記録（メモ）']!
  it.each([
    ['一覧に戻る', () => click('一覧に戻る')],
    ['本体で患者を開く', () => fireEvent.click(screen.getAllByRole('button', { name: '本体で患者を開く' })[0]!)],
    ['照合できなかった結果を開く', () => click('照合できなかった結果を開く')],
    ['F2（患者を探す）', () => fireEvent.keyDown(window, { key: 'F2' })],
  ])('［%s］：確かめが出て、残ると作業も入力もそのまま。捨てると移る。書いていなければ確かめなしに移る', async (name, leave) => {
    const server = await start(scene)
    scene.enter()
    await settle()
    leave()
    const dialog = await expectLeaveDialog(name)
    expect(dialog.textContent).toContain(careTaskPatient.name)
    await stay()
    expect(scene.has()).toBe(true)
    leave()
    await expectLeaveDialog(name)
    discard()
    await waitFor(() => expect(screen.queryByRole('region', { name: 'この作業の患者' })).toBeNull())
    await expectNoAsk(`［${name}］で捨てて移った後`)
    expect(writes(server).filter((c) => /contacts/.test(c))).toEqual([])
    await scene.open()
    expect(text(/^メモ/, contact()).value, '捨てた書きかけが、開き直した書式に残っている').toBe('')
    leave()
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('region', { name: 'この作業の患者' })).toBeNull()
  })
})
