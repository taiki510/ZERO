// #658（リスクA）の受入テスト（実装前）：追記の書きかけが、知らせなしに消えない（チケット #658 の【画面の設計】6節。UI-3-8・UI-6-3）。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。偽のサーバーと探し方は addendumTestkit.test.tsx（合わせ込みはそこだけ）。
// 画面H：絞り込み、別の行の操作の後の読み直し、読み直しの失敗、別の画面で終わった下書き。画面X：離れる前の窓に、残っているものを全部出す。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  addendum, button, correcting, dialog, draftCard, expectAllWritesNameTheirOwnRecord, field, finalizedCard, focusNotOnBody, json, me, must, newDraft, noDialog, noticeWithFocus, openHistory, original, originalCard, patient, press, reasonOf,
  Server, settle, type, type Addendum, type World,
} from './addendumTestkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const typed = '保存していない電話の内容'
const reread = 'もう一度読み直す'
const abandon = '入力を捨てて読み直す'
const correct = 'この追記を訂正する'
const isRead = (url: string) => url.startsWith('/api/record-history/')

/** 上の行（r-2）に別の追記、下の行（r-1）に自分の書きかけの下書き a-9。 */
const scene = (upper: Addendum[] = [], lower: Addendum[] = [newDraft('a-9', { subjective: '保存した内容' })]): World => ({
  originals: [original('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え', { addenda: upper }), original('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: lower })],
})
const draft = (id: string) => must(draftCard(id), `追記 ${id} の下書き`)
const upper = () => originalCard('r-2')
const filterForm = () => screen.getByRole('form', { name: '記録の絞り込み' })
const profession = () => within(filterForm()).getByRole<HTMLSelectElement>('combobox', { name: '職種' })
const alertText = '過去の記録を読み直せませんでした。下の一覧は'

async function discard(id: string, open: string) {
  await press(button(draft(id), open))
  const d = await dialog(/破棄/)
  type(within(d).getByLabelText(/破棄の理由/), '架空の理由')
  await press(button(d, '破棄する'))
}

describe('#658 画面H：別の行の操作で読み直しても、書きかけが残る（画面の設計 6節）', () => {
  const operations: [string, () => Addendum[], () => Promise<void>][] = [
    ['追記する', () => [], () => press(button(upper(), '追記する'))],
    ['訂正を始める', () => [addendum('a-2', { objective: '別の所見' })], () => press(button(upper(), correct))],
    ['確定', () => [newDraft('a-2', { subjective: '別の追記' })], async () => {
      await press(button(draft('a-2'), '確定へ進む'))
      await press(button(await dialog('追記を確定する'), '確定する'))
    }],
    ['訂正の確定', () => [correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })], async () => {
      await press(button(draft('a-2'), '内容を確かめて訂正を確定する'))
      await press(button(await dialog('追記の訂正を確定する'), '訂正を確定する'))
    }],
    ['破棄', () => [newDraft('a-2', { subjective: '別の追記' })], () => discard('a-2', '追記の下書きを破棄する')],
    ['取消', () => [addendum('a-2', { objective: '別の所見' })], async () => {
      await press(button(upper(), 'この追記を取消にする'))
      const d = await dialog('追記を取消にする')
      type(within(d).getByLabelText(/取消の理由/), '架空の理由')
      await press(button(d, '取消にする'))
    }],
  ]
  it.each(operations)('別の行の「%s」：確かめを出さずに読み直し、書きかけの入力が残り、書きかけありの知らせも続く。書きかけは保存しない', async (_, addenda, operate) => {
    const { server, dirty } = await openHistory(scene(addenda()))
    type(field('a-9', 'S'), typed)
    await settle()
    expect(dirty.at(-1)).toBe(true)
    const reads = server.reads()
    await operate()
    noDialog()
    expect(server.reads()).toBeGreaterThan(reads)
    expect(field('a-9', 'S').value).toBe(typed)
    expect(dirty.at(-1)).toBe(true)
    expect(server.posts(/\/a-9\//)).toHaveLength(0)
    expectAllWritesNameTheirOwnRecord(server)
  })

  it('1つの元に下書きが2つあっても、片方を元に戻した・保存したことが、もう片方の書きかけを打ち消さない', async () => {
    const { dirty } = await openHistory(scene([], [correcting(addendum('a-1', { objective: '一件目の所見' })), newDraft('a-9', { subjective: '保存した内容' })]))
    type(reasonOf('a-1'), '書きかけの理由') // 理由の欄だけの変更も数える
    type(field('a-9', 'S'), typed)
    await settle()
    type(field('a-9', 'S'), '保存した内容') // 元に戻す
    await settle()
    expect(dirty.at(-1)).toBe(true)
    type(field('a-9', 'S'), typed)
    await press(button(draft('a-9'), '下書きを保存する'))
    expect(dirty.at(-1)).toBe(true)
    expect(reasonOf('a-1').value).toBe('書きかけの理由')
    await press(button(draft('a-1'), '下書きを保存する'))
    expect(dirty.at(-1)).toBe(false)
  })
})

describe('#658 画面H：絞り込みを変える前の確かめ（画面の設計 6節）', () => {
  const title = '絞り込みを変える前に確かめてください'
  const message = '架空　太郎さんの追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。絞り込みを変えると、入れた内容は失われます。'

  it('［絞り込む］：残ると一覧・入力・絞り込みの欄がそのままで読み直さない。捨てると新しい条件で読み、書きかけなしになる', async () => {
    const { server, dirty } = await openHistory(scene())
    type(field('a-9', 'S'), typed)
    type(profession(), 'physician')
    const reads = server.reads()
    await press(button(filterForm(), '絞り込む'))
    const d = await dialog(title)
    expect(d.textContent).toContain(message)
    await waitFor(() => expect(document.activeElement).toBe(button(d, 'この画面に残る')))
    await press(button(d, 'この画面に残る'))
    noDialog()
    expect(server.reads()).toBe(reads)
    expect(field('a-9', 'S').value).toBe(typed)
    expect(profession().value).toBe('physician')
    expect(document.body.textContent).toContain('一覧の絞り込み：なし（すべての記録）')
    await focusNotOnBody()

    await press(button(filterForm(), '絞り込む'))
    await press(button(await dialog(title), '入力を捨てて絞り込む'))
    expect(server.calls.at(-1)?.url).toContain('profession=physician')
    await waitFor(() => expect(field('a-9', 'S').value).toBe('保存した内容'))
    expect(dirty.at(-1)).toBe(false)
  })

  it('［絞り込みをやめる］：同じ確かめを出し、残ると条件も入力もそのまま。捨てるボタンの名前は［入力を捨てて絞り込みをやめる］', async () => {
    const { server } = await openHistory(scene())
    type(profession(), 'physician')
    await press(button(filterForm(), '絞り込む'))
    noDialog() // 書きかけがなければ、そのまま絞り込む
    type(field('a-9', 'S'), typed)
    const reads = server.reads()
    await press(button(filterForm(), '絞り込みをやめる'))
    const d = await dialog(title)
    expect(d.textContent).toContain(message)
    await press(button(d, 'この画面に残る'))
    expect(server.reads()).toBe(reads)
    expect(field('a-9', 'S').value).toBe(typed)
    expect(profession().value).toBe('physician')
    await press(button(filterForm(), '絞り込みをやめる'))
    await press(button(await dialog(title), '入力を捨てて絞り込みをやめる'))
    expect(server.calls.at(-1)?.url).not.toContain('profession')
    expect(profession().value).toBe('')
  })

  it('条件が今と同じまま［絞り込む］を押しても、確かめを出さず、書きかけが残る', async () => {
    await openHistory(scene())
    type(field('a-9', 'S'), typed)
    await press(button(filterForm(), '絞り込む'))
    noDialog()
    expect(field('a-9', 'S').value).toBe(typed)
  })
})

describe('#658 画面H：読み直しが失敗したとき・別の画面で下書きが終わっていたとき（画面の設計 6節）', () => {
  it.each([
    ['500', () => json({}, 500)],
    ['通信の切断', () => 'lost-before' as const],
  ])('途中で止まった（%s）：前の一覧と書きかけを残し、いつの一覧かを出す。［もう一度読み直す］で新しい一覧になり、書きかけは残る', async (_, how) => {
    const { server, dirty } = await openHistory(scene([addendum('a-2', { objective: '別の所見' })]))
    type(field('a-9', 'S'), typed)
    server.intercept = (c) => (isRead(c.url) ? how() : undefined)
    await press(button(upper(), correct))
    await waitFor(() => expect(document.body.textContent).toContain(alertText))
    expect(document.body.textContent).toMatch(/過去の記録を読み直せませんでした。下の一覧は \d{2}:\d{2} 時点のものです。書きかけの追記は残っています。/)
    expect(screen.getByRole('list', { name: /診療の日時の新しい順/ }).textContent).toContain('古い受付の訴え')
    expect(field('a-9', 'S').value).toBe(typed)
    expect(dirty.at(-1)).toBe(true)
    server.intercept = null
    await press(button(document.body, reread))
    expect(document.body.textContent).not.toContain(alertText)
    expect(draft('a-2')).toBeTruthy() // サーバーでできていた訂正の下書きが出る
    expect(field('a-9', 'S').value).toBe(typed)
  })

  it('確定はできたが読み直しが失敗した：済んだ下書きを残さず（二度押さない）、完了を操作した記録の中に出してフォーカスを置く', async () => {
    const { server } = await openHistory(scene([newDraft('a-2', { subjective: '別の追記' })]))
    type(field('a-9', 'S'), typed)
    server.intercept = (c) => (isRead(c.url) ? json({}, 500) : undefined)
    await press(button(draft('a-2'), '確定へ進む'))
    await press(button(await dialog('追記を確定する'), '確定する'))
    await waitFor(() => expect(document.body.textContent).toContain(alertText))
    expect(draftCard('a-2')).toBeNull()
    await noticeWithFocus(upper, 'への追記を確定しました。')
    expect(field('a-9', 'S').value).toBe(typed)
    expect(server.posts(/\/finalize$/)).toHaveLength(1)
  })

  it('破棄はできたが読み直しが失敗した：済んだ訂正の下書きを残さず、今の追記はそのまま出す', async () => {
    const { server } = await openHistory(scene([correcting(addendum('a-2', { objective: '別の所見' }))]))
    server.intercept = (c) => (isRead(c.url) ? json({}, 500) : undefined)
    await discard('a-2', '訂正の下書きを破棄する')
    expect(draftCard('a-2')).toBeNull()
    expect(must(finalizedCard('a-2'), '今の追記').textContent).toContain('別の所見')
    await noticeWithFocus(upper, '訂正の下書きを破棄しました。今の追記は第1版のままです。')
  })

  it.each([['discarded'], ['finalized']] as const)('書きかけの下書きが別の画面で終わっていた（%s）：黙って差し替えず、写せるように残して知らせる。［入力を捨てて読み直す］で新しい一覧になる', async (ended) => {
    const { server, dirty } = await openHistory(scene([addendum('a-2', { objective: '別の所見' })]))
    type(field('a-9', 'S'), typed)
    const { a } = must(server.find('a-9'), 'a-9')
    Object.assign(a, ended === 'finalized' ? addendum('a-9', { subjective: '別の画面で確定した内容' }) : { draft: null, ended })
    await press(button(upper(), correct))
    await waitFor(() =>
      expect(document.body.textContent).toContain('書きかけの追記の下書き（診療の日時 2026/11/20 10:00 の記録）が、別の画面で確定または破棄されています。この入力はもう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。'),
    )
    expect(field('a-9', 'S').value).toBe(typed)
    expect(dirty.at(-1)).toBe(true)
    await press(button(document.body, abandon))
    expect(draftCard('a-9')).toBeNull()
    expect(document.body.textContent).not.toContain('別の画面で確定または破棄されています')
    if (ended === 'finalized') expect(originalCard('r-1').textContent).toContain('別の画面で確定した内容')
    expect(dirty.at(-1)).toBe(false)
  })

  it('HZ-147：読み直しの答えに別の患者の記録が混ざったら、書きかけがあっても何も出さない（取り違えの防止を先にする）', async () => {
    const { server } = await openHistory(scene([addendum('a-2', { objective: '別の所見' })]))
    type(field('a-9', 'S'), typed)
    server.foreignRow = true
    await press(button(upper(), correct))
    await waitFor(() => expect(document.body.textContent).toContain('開いている患者と違う記録が返ったため、表示しません。'))
    expect(document.body.textContent).not.toContain('別の患者の訴え')
    expect(screen.queryByRole('list', { name: /診療の日時の新しい順/ })).toBeNull()
  })
})

describe('#658 操作の順番を入れ替えても成り立つ（HZ-147。design-and-verification.md 3.5）', () => {
  // 種 658・6580・65800。毎回：書き込みは全部その記録の本当の受付・患者を名指しし、断られず、書きかけは入れたとおり残り、別の追記の中身は変わらない。
  it.each([658, 6580, 65800])('種 %d：2行の追記を入り混ぜて書く・保存する・訂正する・確定する・破棄する・取消す', async (seed) => {
    let s = seed
    const pick = (n: number) => {
      s = (s * 1103515245 + 12345) % 2147483648
      return Math.floor((s / 2147483648) * n)
    }
    const world = scene([addendum('a-2', { objective: '二の所見' })], [addendum('a-1', { objective: '一の所見' }), newDraft('a-9', { subjective: '三の内容' })])
    const { server } = await openHistory(world)
    const refused: string[] = []
    const answer = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const r = await answer(input, init)
      if (init?.method !== undefined && init.method !== 'GET' && !r.ok) refused.push(`${String(input)} ${r.status}`)
      return r
    })
    const unsaved = new Map<string, string>()
    const trail: string[] = []
    for (let step = 0; step < 14; step++) {
      const cards = [...document.querySelectorAll<HTMLElement>('article.addendum')].filter((x) => x.closest('details') === null)
      if (cards.length === 0) {
        // 全部破棄・取消した後は、新しく追記して続ける
        const to = ['r-1', 'r-2'][pick(2)]
        trail.push(`追記する ${to}`)
        await press(button(originalCard(to), '追記する'))
        expectAllWritesNameTheirOwnRecord(server)
        continue
      }
      const card = cards[pick(cards.length)]
      const id = card.dataset.addendumRecordId ?? ''
      const isDraft = card.classList.contains('addendum-draft')
      const names = within(card).queryAllByRole<HTMLButtonElement>('button').filter((b) => !b.disabled && b.closest('article.addendum') === card).map((b) => b.textContent ?? '')
      const others = new Map(world.originals.flatMap((o) => o.addenda.filter((a) => a.recordId !== id).map((a) => [a.recordId, JSON.stringify([a.versions, a.draft, a.voiding])] as const)))
      if (isDraft && pick(2) === 0) {
        const text = `書きかけ${step}`
        type(field(id, 'S'), text)
        unsaved.set(id, text)
        trail.push(`書く ${id}`)
      } else {
        const known = names.filter((n) => [correct, '下書きを保存する', '確定へ進む', '内容を確かめて訂正を確定する', '追記の下書きを破棄する', '訂正の下書きを破棄する', 'この追記を取消にする'].includes(n))
        if (known.length === 0) continue
        const name = known[pick(known.length)]
        trail.push(`${name} ${id}`)
        if (name === '下書きを保存する' && reasonOfOrNull(id) !== null) type(reasonOf(id), '架空の理由')
        await press(button(card, name))
        const d = screen.queryByRole('dialog')
        if (d !== null) {
          const why = within(d).queryByLabelText(/(破棄|取消)の理由/)
          if (why !== null) type(why, '架空の理由')
          await press(button(d, /^(確定する|訂正を確定する|破棄する|取消にする)$/))
        }
        if (name !== correct) unsaved.delete(id)
      }
      await settle()
      const where = `種 ${seed}：${trail.join(' → ')}`
      expect(screen.queryByRole('dialog'), where).toBeNull()
      expect(refused, where).toEqual([])
      expectAllWritesNameTheirOwnRecord(server)
      for (const [draftId, text] of unsaved) expect(field(draftId, 'S').value, where).toBe(text)
      for (const o of world.originals) for (const a of o.addenda) if (others.has(a.recordId)) expect(JSON.stringify([a.versions, a.draft, a.voiding]), where).toBe(others.get(a.recordId))
    }
    expect(trail.length).toBeGreaterThan(8)
    expect(trail.some((t) => t.startsWith(correct)), `この種では訂正が1度も始まらない：${trail.join(' → ')}`).toBe(true)
  })
})

function reasonOfOrNull(id: string): HTMLElement | null {
  return within(draft(id)).queryByRole('textbox', { name: /^訂正の理由/ })
}

describe('#658 画面X：離れる前の窓に、残っているものを全部並べる（PR #656 の臨床安全の推奨2）', () => {
  const session: Session = {
    userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
    permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'],
  }

  it('病名の入れかけと追記の書きかけが同時にあると、両方を出し、「失われます」は1回だけ。残ると両方の入力が残る', async () => {
    const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [newDraft('a-9', { subjective: '保存した内容' })] })] })
    const p = patient as unknown as Record<string, unknown>
    server.intercept = ({ method, url }) => {
      if (method !== 'GET') return undefined
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters')
        return json({
          serviceDate: '2026-11-20', serverNow: '2026-11-20T01:42:00Z',
          items: [{
            encounterId: 'e-1', status: 'in_examination', patientId: 'p-1', patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, sex: p.sex, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
            acceptedAt: '2026-11-20T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: me, visitKind: 'return',
            billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
          }],
        })
      // 追記の元の記録は確定済み。診察中に戻した受付（病名を付けられる）で確かめる。
      if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-11-20', acceptedAt: '2026-11-20T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: me, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-1/prescriptions') return json({ encounterId: 'e-1', patientId: 'p-1', finalized: [], myDrafts: [], otherDrafts: [] })
      if (url === '/api/order-masters/usages') return json({ items: [] })
      if (url === '/api/encounters/e-1/diseases') return json({ encounterId: 'e-1', patientId: 'p-1', current: [] })
      if (url.startsWith('/api/order-masters/diseases')) return json({ items: [{ releaseId: 'rel', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZD0001', name: '2型糖尿病', claimCode: '9000101' }] })
      if (/^\/api\/patients\/p-1(\?|$)/.test(url)) return json(p)
      return undefined
    }
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    const goList = () => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    goList()
    fireEvent.click(await screen.findByRole('row', { name: /架空　太郎/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
    fireEvent.click(within(await screen.findByRole('tablist', { name: '指示の面' })).getByRole('tab', { name: /^病名/ }))
    const add = await screen.findByRole<HTMLButtonElement>('button', { name: '病名を付ける' })
    await waitFor(() => expect(add.disabled).toBe(false))
    fireEvent.click(add)
    fireEvent.change(screen.getByRole('combobox', { name: '病名' }), { target: { value: '2型' } })
    fireEvent.click(await screen.findByRole('option', { name: /^2型糖尿病/ }))
    type(field('a-9', 'S'), typed)
    await settle()
    goList()
    const d = await dialog('画面を移る前に確かめてください')
    expect(d.textContent).toContain('入れかけの病名があります（病名は確定するまで保存されません）。')
    expect(d.textContent).toContain('追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。')
    expect(d.textContent?.match(/離れると、入れた内容は失われます。/g)).toHaveLength(1)
    await press(button(d, 'この画面に残る'))
    expect(field('a-9', 'S').value).toBe(typed)
    expect(screen.getByRole<HTMLInputElement>('combobox', { name: '病名' }).value).toBe('2型糖尿病')
    await expectAsks('病名の入れかけと追記の書きかけ') // #1363：移る前に止まる入力があるので、再読み込みでも確かめが出る
  })
})

describe('#658 画面H：追記の訂正を書きかけたまま、患者・画面を移る・ログアウトする前の確かめ（受入条件3の前半。画面の設計 6節。Workspace ごと開く）', () => {
  // 画面H が知らせた書きかけ（onDirtyChange）で、Workspace が実際に止めることを確かめる。黙って移ると、誤った追記が今の追記として読まれ続ける。
  const session: Session = {
    userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
    permissions: ['patient.basic.read', 'appointment.manage.view', 'record.history.read', 'record.history.read.view', 'record.physician.write', 'record.physician.write.view'],
  }
  const objective = '架空の所見を電話の内容で直しかけ'
  const reason = '架空の理由を書きかけ'
  const unsaved = '架空　太郎さんの追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。'
  const moveTitle = '画面を移る前に確かめてください'
  const logoutTitle = 'ログアウトする前に確かめてください'
  const banner = () => screen.getByRole('region', { name: '開いている患者' })
  const nav = (name: string) => button(screen.getByRole('navigation', { name: '業務の行き先' }), name)
  const linked = () => button(banner(), '患者ID 0012357')
  /** 開いている患者を変えずに読んだだけでも、もう1人の患者（p-2）を開き始めたと数える。 */
  const opensOfOther = (server: Server) => server.calls.filter((c) => c.url.startsWith('/api/patients/p-2'))
  const correction = () => correcting(addendum('a-1', { objective: '架空の所見' }))

  /** 患者 p-1（「同一人物の疑い」で p-2 と結び付く）を開いた Workspace で、画面H を開く。 */
  async function openWorkspaceHistory(a: Addendum) {
    const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [a] })] })
    const p1 = patient as unknown as Record<string, unknown>
    const p2 = { ...p1, patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', age: 51, sex: 'female' }
    const link = {
      linkId: 'link-1', reason: '架空の理由', createdAt: '2026-12-01T00:00:00Z', createdBy: me, removal: null,
      otherPatient: { patientId: 'p-2', patientNumber: p2.patientNumber, name: p2.name, nameKana: p2.nameKana, birthDate: p2.birthDate, sex: p2.sex },
    }
    server.intercept = ({ method, url }) => {
      if (method !== 'GET') return undefined
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (/^\/api\/patients\/p-1(\?|$)/.test(url)) return json({ ...p1, hasActiveIdentityLink: true, identityLinks: [link] })
      if (/^\/api\/patients\/p-2(\?|$)/.test(url)) return json(p2)
      return undefined
    }
    const onLogout = vi.fn(async () => undefined)
    render(<Workspace session={session} patient={{ patientId: patient.patientId, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    await press(nav('過去の記録'))
    await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    await settle()
    return { server, onLogout }
  }

  /** 開いている患者・画面H・書きかけの入力がそのままで、何も送っていない。 */
  function expectStayed(server: Server, expected: { objective: string; reason: string }) {
    noDialog()
    expect(banner().textContent).toContain('0012340')
    expect(banner().textContent).toContain('架空　太郎')
    expect(banner().textContent).not.toContain('架空　花子')
    expect(screen.getByRole('heading', { name: /過去の記録：架空　太郎/ })).toBeTruthy()
    expect(field('a-1', 'O').value).toBe(expected.objective)
    expect(reasonOf('a-1').value).toBe(expected.reason)
    expect(opensOfOther(server)).toHaveLength(0)
    expect(server.posts(/\/(draft|finalize|discard|void)$/)).toHaveLength(0)
  }

  it.each([
    ['前から残っている訂正の下書き', correction, async () => undefined],
    ['［この追記を訂正する］で始めた下書き', () => addendum('a-1', { objective: '架空の所見' }), () => press(button(originalCard('r-1'), correct))],
  ])('別の患者を開く（%s。O の欄と理由が書きかけ）：両方の患者の氏名で確かめ、残ると患者も入力もそのまま。捨てて移るまで、もう1人の患者を読まない', async (_, make, start) => {
    const { server } = await openWorkspaceHistory(make())
    await start()
    type(field('a-1', 'O'), objective)
    type(reasonOf('a-1'), reason)
    await settle()
    await press(linked())
    const d = await dialog(moveTitle)
    expect(d.textContent).toContain(`${unsaved}架空　太郎さんの画面を閉じて架空　花子さんを開くと、入れた内容は失われます。`)
    await waitFor(() => expect(document.activeElement).toBe(button(d, 'この画面に残る')))
    expect(opensOfOther(server)).toHaveLength(0)
    await press(button(d, 'この画面に残る'))
    expectStayed(server, { objective, reason })

    // 残った後も書きかけのまま。もう一度移ろうとすると、もう一度確かめる
    await press(linked())
    await press(button(await dialog(moveTitle), '入力を捨てて移る'))
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    expect(banner().textContent).toContain('0012357')
    expect(draftCard('a-1')).toBeNull()
    expect(server.posts(/\/(draft|finalize|discard|void)$/)).toHaveLength(0)
    expectAllWritesNameTheirOwnRecord(server)
  })

  it.each([
    ['受付一覧', () => press(nav('受付一覧'))],
    ['基本情報（同じ患者の別の画面）', () => press(nav('基本情報'))],
    ['検査結果（同じ患者の別の画面）', () => press(nav('検査結果'))],
    ['F2（患者を探す）', async () => {
      fireEvent.keyDown(window, { key: 'F2' })
      await settle()
    }],
  ])('別の画面へ移る：%s（理由だけが書きかけ）：移る前に確かめ、残ると患者も画面も入力もそのまま。捨てると移る', async (_, move) => {
    const { server } = await openWorkspaceHistory(correction())
    type(reasonOf('a-1'), reason)
    await settle()
    await move()
    const d = await dialog(moveTitle)
    expect(d.textContent).toContain(`${unsaved}離れると、入れた内容は失われます。`)
    await press(button(d, 'この画面に残る'))
    expectStayed(server, { objective: '架空の所見', reason })
    await move()
    await press(button(await dialog(moveTitle), '入力を捨てて移る'))
    noDialog()
    expect(screen.queryByRole('heading', { name: /過去の記録：架空　太郎/ })).toBeNull()
    expect(draftCard('a-1')).toBeNull()
  })

  it('ログアウト（O の欄だけが書きかけ）：ログアウトする前に確かめ、残るとログアウトせず、患者も入力もそのまま。捨てると1回だけログアウトする', async () => {
    const { server, onLogout } = await openWorkspaceHistory(correction())
    type(field('a-1', 'O'), objective)
    await settle()
    await press(button(screen.getByRole('banner'), 'ログアウト'))
    const d = await dialog(logoutTitle)
    expect(d.textContent).toContain(`${unsaved}ログアウトすると、入れた内容は失われます。`)
    await press(button(d, 'この画面に残る'))
    expect(onLogout).not.toHaveBeenCalled()
    expectStayed(server, { objective, reason: '' })
    await press(button(screen.getByRole('banner'), 'ログアウト'))
    await press(button(await dialog(logoutTitle), '入力を捨ててログアウトする'))
    expect(onLogout).toHaveBeenCalledTimes(1)
  })

  it('#1363 受入条件1・2・HZ-110：追記の訂正の書きかけがあるあいだだけ、再読み込み・閉じる・戻るでブラウザの確かめが出る。捨てて移った後は出ない', async () => {
    await openWorkspaceHistory(correction())
    await expectNoAsk('過去の記録を開いただけ')
    type(reasonOf('a-1'), reason)
    await expectAsks('追記の訂正の書きかけ（理由だけ）')
    type(reasonOf('a-1'), '')
    await expectNoAsk('理由を元に戻した後')
    type(field('a-1', 'O'), objective)
    await expectAsks('追記の訂正の書きかけ（O の欄）')
    await press(nav('受付一覧'))
    await press(button(await dialog(moveTitle), '入力を捨てて移る'))
    await expectNoAsk('捨てて移った後')
  })
})
