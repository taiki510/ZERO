// 病名の面（面D1・段D2・段D3・画面D4。#544、docs/specs/diseases-ui.md 13.1節）を、偽のAPIで確かめる。APIの形は diseases.md 7節と diseases-ui.md 11.1。
// 試験の名前は守りの番号（DU-x）・節の番号と受入条件で分かるようにした。架空の患者・架空のマスタだけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'
import { previewDisplayName } from './format'

configure({ asyncUtilTimeout: 5000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const otherDoctor = { staffId: 'd-2', displayName: '架空 二郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 't', status, ...extra }, status)

const patientOf = (id: string, name: string) =>
  ({ patientId: id, patientNumber: id === 'p-1' ? '12340' : '56780', name, nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 }) as unknown as PatientDetail

const p1 = patientOf('p-1', '架空　太郎')
const p1b = patientOf('p-2', '架空　太朗')

const OLD = 'rel-old'
const CUR = 'rel-cur'

type RowOpts = Partial<{
  diseaseId: string
  versionId: string
  versionNumber: number
  changeKind: string
  code: string
  name: string
  coded: boolean
  releaseId: string
  modifiers: unknown[]
  startedOn: string
  suspected: boolean
  primary: boolean
  outcome: string
  outcomeOn: string | null
  finalizedBy: { staffId: string; displayName: string }
  changedInThisEncounter: boolean
  availability: string
  lastCorrectedVersionNumber: number | null
  displayName: string
}>

function row(o: RowOpts = {}) {
  const coded = o.coded ?? true
  const name = o.name ?? '2型糖尿病'
  return {
    diseaseId: o.diseaseId ?? 'dz-1',
    versionId: o.versionId ?? 'v-1',
    versionNumber: o.versionNumber ?? 1,
    changeKind: o.changeKind ?? 'added',
    correctionReason: null,
    name: coded
      ? { coded: true, code: o.code ?? 'ZD9001', claimCode: '9000001', name, releaseId: o.releaseId ?? CUR, source: 'ZERO架空マスタ', version: '2026.12.1' }
      : { coded: false, name },
    modifiers: o.modifiers ?? [],
    displayName: o.displayName ?? name,
    startedOn: o.startedOn ?? '2026-10-09',
    suspected: o.suspected ?? false,
    primary: o.primary ?? false,
    outcome: o.outcome ?? 'none',
    outcomeOn: o.outcomeOn ?? null,
    finalizedBy: o.finalizedBy ?? doctor,
    finalizedAt: '2026-10-09T01:12:00Z',
    encounterId: 'e-0',
    availability: o.availability ?? 'ok',
    changedInThisEncounter: o.changedInThisEncounter ?? false,
    lastCorrectedVersionNumber: o.lastCorrectedVersionNumber ?? null,
  }
}

const listOf = (rows: unknown[], encounterId = 'e-1', patientId = 'p-1') => json({ encounterId, patientId, current: rows })

const master = (code: string, name: string, claimCode = '9000001') => ({ releaseId: CUR, source: 'ZERO架空マスタ', version: '2026.12.1', code, name, claimCode })
const modifier = (code: string, name: string, position: 'prefix' | 'suffix') => ({ ...master(code, name, '9101'), position })

type Call = { url: string; method: string; body: Record<string, unknown> | null }
type Handler = (url: string, method: string, body: Record<string, unknown> | null, calls: Call[]) => Response | Promise<Response> | undefined

function serve(handler: Handler) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      const r = await handler(url, method, body, calls)
      if (r !== undefined) return r
      if (url.startsWith('/api/order-masters/diseases?q=')) {
        const q = decodeURIComponent(url.split('q=')[1].split('&')[0])
        return json({ items: [master('ZD9001', '2型糖尿病'), master('ZD9002', '本態性高血圧症', '9000002')].filter((m) => m.name.includes(q) || q === 'とう') })
      }
      if (url.startsWith('/api/order-masters/disease-modifiers?q=')) return json({ items: [modifier('ZM9001', '急性', 'prefix'), modifier('ZM9003', '術後', 'suffix')] })
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

function show(opts: { status?: 'in_examination' | 'accepted' | 'examination_finished'; patient?: PatientDetail; encounterId?: string } = {}) {
  const props = (patient: PatientDetail, encounterId: string) => ({
    encounterId,
    patient,
    encounterStatus: opts.status ?? 'in_examination',
    serviceDate: '2026-12-10',
    encounterLine: '本日 09:02 受付　内科　担当 架空 一郎　再診',
    accessReason: null,
    onSummary: () => undefined,
    onDirtyChange: () => undefined,
  })
  const r = render(<DiseasePanel {...props(opts.patient ?? p1, opts.encounterId ?? 'e-1')} />)
  return { ...r, switchTo: (patient: PatientDetail, encounterId: string) => r.rerender(<DiseasePanel {...props(patient, encounterId)} />) }
}

const wait = (ms: number) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

const posts = (calls: Call[]) => calls.filter((c) => c.method === 'POST')
const sentDisease = (c: Call) => (c.body as { disease: { name: unknown; primary: boolean; outcome: unknown } }).disease

// 一覧を読み込む間は［病名を付ける］が押せない（disabled）ので、押せるようになってから押す
async function openAdd() {
  const add = await screen.findByRole('button', { name: '病名を付ける' })
  await waitFor(() => expect(add.hasAttribute('disabled')).toBe(false))
  fireEvent.click(add)
}

async function pickName(text: string, option: RegExp) {
  const box = screen.getByRole('combobox', { name: '病名' })
  fireEvent.change(box, { target: { value: text } })
  fireEvent.click(await screen.findByRole('option', { name: option }))
}

async function addModifier(option: RegExp) {
  const box = screen.getByRole('combobox', { name: '修飾語を探す' })
  fireEvent.change(box, { target: { value: 'き' } })
  fireEvent.click(await screen.findByRole('option', { name: option }))
}

const dialog = () => screen.getByRole('dialog')
const confirmOpen = () => fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
const confirmSend = () => fireEvent.click(within(dialog()).getByRole('button', { name: '確定する' }))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#821・HZ-104：修飾語の［外す］を続けて押しても、上がってきた次の修飾語まで外さない', () => {
  it.each([
    ['マウスの2度押し（2回目は少し遅れて届く）', 1],
    ['キーボード（Enter を続けて押す）', 0],
  ])('%s：外れるのは1つだけ。フォーカスは次の［外す］、最後の1つなら検索の欄（body でない）', async (_, detail) => {
    serve((url, method) => (url === '/api/encounters/e-1/diseases' && method === 'GET' ? listOf([]) : undefined))
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    await addModifier(/急性/)
    await addModifier(/術後/)
    const removes = () => screen.getAllByRole<HTMLButtonElement>('button', { name: '外す' })
    const press = () => {
      const target = detail === 0 ? (document.activeElement as HTMLElement) : removes()[0]!
      if (detail === 0 && !fireEvent.keyDown(target, { key: 'Enter' })) return
      fireEvent.click(target, { detail, clientX: 10, clientY: 10 })
    }
    expect(removes()).toHaveLength(2)
    await act(async () => void (await new Promise((r) => setTimeout(r, 1100)))) // 候補を選んだ後の、続けての押しを受けない間を過ぎる
    removes()[0]!.focus()
    press()
    expect(removes()).toHaveLength(1)
    expect(document.activeElement).toBe(removes()[0])
    press() // 続けての押し。同じ場所に「術後」の［外す］が上がってきている
    expect(removes()).toHaveLength(1)
    expect(removes()[0]!.closest('li')!.textContent).toContain('術後')
    await act(async () => void (await new Promise((r) => setTimeout(r, 1100)))) // 続けての押しと数える間を過ぎる
    press()
    expect(screen.queryAllByRole('button', { name: '外す' })).toHaveLength(0)
    expect(document.activeElement).toBe(screen.getByRole('combobox', { name: '修飾語を探す' }))
  })
})

describe('受入条件1：マスタから病名を選び、修飾語・開始日・疑い・主病を付けて確定できる', () => {
  it('AC1_DU1_選んだ病名・修飾語の並び・開始日・疑い・主病が本文に入れたとおり入り、patientId・URL は開いた受付', async () => {
    let added = false
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET')
        return listOf(added ? [row({ diseaseId: 'dz-new', displayName: '急性2型糖尿病術後', suspected: true, changedInThisEncounter: true })] : [])
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') {
        added = true
        return json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    await addModifier(/急性/)
    await addModifier(/術後/)
    fireEvent.change(screen.getByLabelText('開始日'), { target: { value: '2026-12-01' } })
    fireEvent.click(screen.getByLabelText('疑い'))
    expect(screen.getByText('表示名の見込み：急性2型糖尿病術後')).toBeTruthy()
    confirmOpen()
    const d = dialog()
    expect(d.querySelector('[data-part="dialog-patient"]')!.textContent).toMatch(/^対象の患者\s*架空\s太郎（カクウ\sタロウ）\s*患者ID 0012340\s*1980\/01\/01（満46歳）\s*男$/)
    expect(within(d).getByText(/本日 09:02 受付/)).toBeTruthy()
    expect(within(d).getByRole('region', { name: '確定する病名の内容' }).tabIndex).toBe(0) // UI-7-1：スクロールする中身に Tab で入れる
    expect(within(d).getByText('急性2型糖尿病術後')).toBeTruthy()
    // 偽の値も省かない（6節）
    expect(within(d).getByRole('row', { name: /疑い あり/ })).toBeTruthy()
    expect(within(d).getByRole('row', { name: /主病 いいえ/ })).toBeTruthy()
    expect(within(d).getByRole('row', { name: /開始日 2026\/12\/01/ })).toBeTruthy()
    confirmSend()
    await screen.findByText(/確定しました（10:40）/)
    const post = posts(calls)
    expect(post).toHaveLength(1)
    expect(post[0].url).toBe('/api/encounters/e-1/diseases')
    expect(post[0].body?.patientId).toBe('p-1')
    expect(post[0].body?.disease).toEqual({
      name: { coded: true, releaseId: CUR, code: 'ZD9001' },
      modifiers: [
        { releaseId: CUR, code: 'ZM9001' },
        { releaseId: CUR, code: 'ZM9003' },
      ],
      startedOn: '2026-12-01',
      suspected: true,
      primary: false,
      outcome: { kind: 'none' },
    })
  })

  it('5.1_表示名の見込みはサーバーと同じ規則（接頭語＋病名＋接尾語、未コード化は前後の空白（全角を含む）を除く）', () => {
    expect(previewDisplayName({ coded: true, name: '2型糖尿病' }, [{ name: '急性', position: 'prefix' }, { name: '術後', position: 'suffix' }, { name: '右', position: 'prefix' }])).toBe(
      '急性右2型糖尿病術後',
    )
    expect(previewDisplayName({ coded: false, name: '　 架空の自由記述の病名 　' }, [{ name: '術後', position: 'suffix' }])).toBe('架空の自由記述の病名術後')
  })
})

describe('5.1・HZ-128：マスタにない病名は明示の操作だけで付く', () => {
  it('HZ128_候補0件で Enter を押しても付かず、「マスタにない病名として付ける」を選んだときだけ coded: false を送る', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') return json({ diseaseId: 'dz-u', versionId: 'v-u', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      return undefined
    })
    show()
    await openAdd()
    const box = screen.getByRole('combobox', { name: '病名' })
    fireEvent.change(box, { target: { value: '　架空の自由記述の病名 ' } })
    await screen.findByText('該当する病名はありません')
    fireEvent.keyDown(box, { key: 'Enter' })
    expect(screen.queryByText('マスタにない病名')).toBeNull()
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
    fireEvent.keyDown(box, { key: 'ArrowDown' })
    fireEvent.keyDown(box, { key: 'Enter' })
    expect(screen.getByText('マスタにない病名')).toBeTruthy()
    confirmOpen()
    expect(within(dialog()).getByText('マスタにない病名')).toBeTruthy()
    expect(within(dialog()).getByText('傷病名コードのない病名として送られます。')).toBeTruthy()
    confirmSend()
    await wait(50)
    expect(sentDisease(posts(calls)[0]).name).toEqual({ coded: false, text: '架空の自由記述の病名' })
  })

  it('HZ128_一覧と版の履歴に「マスタにない病名」の文字が出る', async () => {
    serve((url) => {
      if (url === '/api/encounters/e-1/diseases') return listOf([row({ coded: false, name: '架空の自由記述の病名', versionNumber: 2, changeKind: 'updated', versionId: 'v-2' })])
      if (url.startsWith('/api/diseases/dz-1/versions'))
        return json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-1', versions: [row({ coded: false, name: '架空の自由記述の病名' }), row({ coded: false, name: '架空の自由記述の病名', versionNumber: 2, changeKind: 'updated', versionId: 'v-2', primary: true })] })
      return undefined
    })
    show()
    const table = await screen.findByRole('table')
    expect(within(table).getByText('マスタにない病名')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '履歴を見る' }))
    const history = await screen.findByRole('region', { name: '病名の版の履歴' })
    expect(await within(history).findAllByText(/マスタにない病名/)).toHaveLength(2)
  })
})

describe('DU-2・DU-3・DU-7：誰の・どの受付の病名か', () => {
  it('DU2_一覧の見出しに開いている患者の患者IDと氏名が出る', async () => {
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([row()]) : undefined))
    show()
    expect(await screen.findByText(/架空\s太郎 さんの病名（今の版）/)).toBeTruthy()
  })

  it('DU3_一覧の応答の patientId・encounterId が開いた受付と違えば「読み込めませんでした」で、その病名を出さない', async () => {
    for (const [e, p] of [
      ['e-1', 'p-2'],
      ['e-9', 'p-1'],
    ]) {
      serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([row({ name: '別人の架空病名' })], e, p) : undefined))
      show()
      expect(await screen.findByText(/病名を読み込めませんでした/)).toBeTruthy()
      expect(screen.queryByText(/別人の架空病名/)).toBeNull()
      cleanup()
    }
  })

  it('DU3_P1 の一覧の応答を遅らせ、P1′ に替えた後に返しても P1′ の面に出ない', async () => {
    let releaseP1: (() => void) | null = null
    serve((url) => {
      if (url === '/api/encounters/e-1/diseases')
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(listOf([row({ name: 'P1の架空病名' })]))
        })
      if (url === '/api/encounters/e-2/diseases') return listOf([row({ name: 'P1′の架空病名', diseaseId: 'dz-2' })], 'e-2', 'p-2')
      return undefined
    })
    const view = show()
    await wait(10)
    view.switchTo(p1b, 'e-2')
    expect(await screen.findByText('P1′の架空病名')).toBeTruthy()
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(screen.queryByText('P1の架空病名')).toBeNull()
    expect(screen.getByText(/架空\s太朗 さんの病名/)).toBeTruthy()
  })

  it('DU3_P1 の版の履歴の応答を遅らせ、P1′ に替えた後に返しても出ない。先頭の患者が違う履歴は「読み込めませんでした」', async () => {
    let releaseP1: (() => void) | null = null
    serve((url) => {
      if (url === '/api/encounters/e-1/diseases') return listOf([row({ versionNumber: 2, versionId: 'v-2' })])
      if (url.startsWith('/api/diseases/dz-1/versions'))
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-1', versions: [row({ name: 'P1の古い版の架空病名' })] }))
        })
      if (url === '/api/encounters/e-2/diseases') return listOf([row({ diseaseId: 'dz-2', versionNumber: 2, versionId: 'v-22', name: 'P1′の架空病名' })], 'e-2', 'p-2')
      if (url.startsWith('/api/diseases/dz-2/versions')) return json({ encounterId: 'e-2', patientId: 'p-1', diseaseId: 'dz-2', versions: [row({ name: '別人の版の架空病名' })] })
      return undefined
    })
    const view = show()
    fireEvent.click(await screen.findByRole('button', { name: '履歴を見る' }))
    view.switchTo(p1b, 'e-2')
    await screen.findByText('P1′の架空病名')
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(screen.queryByText(/P1の古い版の架空病名/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '履歴を見る' }))
    expect(await screen.findByText('版の履歴を読み込めませんでした。')).toBeTruthy()
    expect(screen.queryByText(/別人の版の架空病名/)).toBeNull()
  })

  it('DU3_病名の検索の古い応答が後から届いても、後から打った検索の候補を上書きしない', async () => {
    let releaseOld: (() => void) | null = null
    serve((url) => {
      if (url === '/api/encounters/e-1/diseases') return listOf([])
      if (url.startsWith('/api/order-masters/diseases?q=%E5%8F%A4'))
        return new Promise<Response>((resolve) => {
          releaseOld = () => resolve(json({ items: [master('ZD9901', '架空の古い候補')] }))
        })
      if (url.startsWith('/api/order-masters/diseases?q=')) return json({ items: [master('ZD9002', '本態性高血圧症')] })
      return undefined
    })
    show()
    await openAdd()
    const box = screen.getByRole('combobox', { name: '病名' })
    fireEvent.change(box, { target: { value: '古' } })
    await wait(300)
    fireEvent.change(box, { target: { value: '本態' } })
    expect(await screen.findByRole('option', { name: /本態性高血圧症/ })).toBeTruthy()
    await act(async () => {
      releaseOld?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(screen.queryByRole('option', { name: /架空の古い候補/ })).toBeNull()
  })

  it('DU7_版の履歴は一覧の行の diseaseId と画面X の encounterId（?encounterId= を必ず付ける）だけで読み、行から操作の入口を出さない', async () => {
    const calls = serve((url) => {
      if (url === '/api/encounters/e-1/diseases') return listOf([row({ diseaseId: 'dz-7', versionNumber: 2, versionId: 'v-72' })])
      if (url.startsWith('/api/diseases/dz-7/versions')) return json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-7', versions: [row({ diseaseId: 'dz-7' })] })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '履歴を見る' }))
    const history = await screen.findByRole('region', { name: '病名の版の履歴' })
    await within(history).findByText('第1版')
    const read = calls.filter((c) => c.url.startsWith('/api/diseases/'))
    expect(read.map((c) => c.url)).toEqual(['/api/diseases/dz-7/versions?encounterId=e-1'])
    expect(read.every((c) => !c.url.includes('patientId'))).toBe(true)
    expect(within(history).queryByRole('button', { name: /転帰|訂正|主病/ })).toBeNull()
  })
})

describe('DU-4：409 disease-context-mismatch', () => {
  it('DU4_合わないと答えられた後、操作が押せず、入力が残り、送り直しの要求が出ない', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') return problem(409, 'disease-context-mismatch')
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    expect(await screen.findByText(/この画面は、開いている患者・受付と合いません。病名は付けていません/)).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect((screen.getByRole('combobox', { name: '病名' }) as HTMLInputElement).value).toBe('2型糖尿病')
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
    expect(screen.getByRole('button', { name: '病名を付ける' }).hasAttribute('disabled')).toBe(true)
    expect(posts(calls)).toHaveLength(1)
  })
})

describe('5節：入口ごとに送る変え方が決まり、変えない項目は一覧の行の値のまま送る', () => {
  const oldRow = () =>
    row({
      releaseId: OLD,
      availability: 'release-outdated',
      modifiers: [{ code: 'ZM9001', name: '急性', position: 'prefix', claimCode: '9101', releaseId: OLD, source: 'ZERO架空マスタ', version: '2026.11.1' }],
      displayName: '急性2型糖尿病',
    })

  it('5_転帰の段では病名・開始日の欄がなく、changeKind は outcome、病名・修飾語の releaseId・code は一覧の行の値（古い版）のまま', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([oldRow()])
      if (url === '/api/diseases/dz-1/versions' && method === 'POST') return json({ diseaseId: 'dz-1', versionId: 'v-2', versionNumber: 2, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '転帰を付ける' }))
    expect(screen.queryByRole('combobox', { name: '病名' })).toBeNull()
    expect(screen.queryByLabelText('開始日')).toBeNull()
    expect(screen.queryByLabelText('疑い')).toBeNull()
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'cured' } })
    confirmOpen()
    expect(within(dialog()).getByRole('row', { name: /転帰 継続 治ゆ 2026\/12\/10【変更】/ })).toBeTruthy()
    confirmSend()
    await wait(50)
    const body = posts(calls)[0].body
    expect(posts(calls)[0].url).toBe('/api/diseases/dz-1/versions')
    expect(body?.changeKind).toBe('outcome')
    expect(body?.expectedVersionId).toBe('v-1')
    expect(body?.encounterId).toBe('e-1')
    expect(body?.patientId).toBe('p-1')
    expect(body?.disease).toEqual({
      name: { coded: true, releaseId: OLD, code: 'ZD9001' },
      modifiers: [{ releaseId: OLD, code: 'ZM9001' }],
      startedOn: '2026-10-09',
      suspected: false,
      primary: false,
      outcome: { kind: 'cured', on: '2026-12-10' },
    })
  })

  it('6_転帰を付けて確定すると、転帰済みの表が開き、その行に「確定しました」が出て、フォーカスがその行に移る', async () => {
    let done = false
    serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') {
        return listOf([done ? row({ diseaseId: 'dz-1', versionId: 'v-2', versionNumber: 2, changeKind: 'outcome', outcome: 'cured', outcomeOn: '2026-12-10' }) : oldRow()])
      }
      if (url === '/api/diseases/dz-1/versions' && method === 'POST') {
        done = true
        return json({ diseaseId: 'dz-1', versionId: 'v-2', versionNumber: 2, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '転帰を付ける' }))
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'cured' } })
    confirmOpen()
    confirmSend()
    await wait(100)
    const closedTable = screen.getByRole('table', { name: /転帰済み/ })
    expect(within(closedTable).getByText(/確定しました/)).toBeTruthy()
    expect(document.activeElement?.id).toBe('disease-row-dz-1')
  })

  it('5_主病・疑いの段は changeKind updated で、何も変えていない間は確定を押せない', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([oldRow()])
      if (method === 'POST') return json({ diseaseId: 'dz-1', versionId: 'v-2', versionNumber: 2, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '主病・疑いを変える' }))
    expect(screen.queryByLabelText('転帰')).toBeNull()
    expect(screen.getByText(/変えた項目がありません/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
    fireEvent.click(screen.getByLabelText('主病'))
    confirmOpen()
    confirmSend()
    await wait(50)
    expect(posts(calls)[0].body?.changeKind).toBe('updated')
    expect(sentDisease(posts(calls)[0]).primary).toBe(true)
  })

  it('5.3_訂正の理由が空・全角の空白だけでは確定を押せない', async () => {
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([row()]) : undefined))
    show()
    fireEvent.click(await screen.findByRole('button', { name: '訂正する' }))
    fireEvent.change(screen.getByLabelText('開始日'), { target: { value: '2026-10-01' } })
    const button = screen.getByRole('button', { name: '内容を確かめて確定する' })
    expect(button.hasAttribute('disabled')).toBe(true)
    fireEvent.change(screen.getByLabelText('訂正の理由'), { target: { value: '　　 ' } })
    expect(button.hasAttribute('disabled')).toBe(true)
    expect(screen.getByText(/訂正の理由を書いてください/)).toBeTruthy()
    fireEvent.change(screen.getByLabelText('訂正の理由'), { target: { value: '架空の理由：開始日の誤り' } })
    expect(button.hasAttribute('disabled')).toBe(false)
  })
})

describe('6節：重なる病名と確かめの画面', () => {
  it('6_409 disease-duplicate の後、ダイアログを閉じずに重なりの段を出し、確定した医師・日時・「この受付で確定」を見せ、チェックした ID だけを送る', async () => {
    let attempt = 0
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET')
        return listOf(attempt === 0 ? [] : [row({ diseaseId: 'dz-dup', finalizedBy: otherDoctor, changedInThisEncounter: true }), row({ diseaseId: 'dz-dup2', code: 'ZD9001', startedOn: '2026-01-01' })])
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') {
        attempt += 1
        return attempt === 1
          ? problem(409, 'disease-duplicate', { duplicates: [{ diseaseId: 'dz-dup', startedOn: '2026-10-09' }, { diseaseId: 'dz-dup2', startedOn: '2026-01-01' }] })
          : json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    const section = await screen.findByRole('region', { name: '継続中の同じ病名' })
    expect(within(section).getByText(/架空 二郎/)).toBeTruthy()
    expect(within(section).getAllByText(/この受付で確定/)).toHaveLength(1)
    const send = within(dialog()).getByRole('button', { name: '確定する' })
    expect(send.hasAttribute('disabled')).toBe(true)
    const boxes = within(section).getAllByRole('checkbox', { name: 'この病名と重なることを確かめた' })
    fireEvent.click(boxes[0])
    expect(send.hasAttribute('disabled')).toBe(true)
    fireEvent.click(boxes[1])
    fireEvent.click(boxes[1])
    expect(send.hasAttribute('disabled')).toBe(true)
    fireEvent.click(boxes[1])
    confirmSend()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls)
    expect(sent).toHaveLength(2)
    expect(sent[1].body?.acknowledgedDuplicateOf).toEqual(['dz-dup', 'dz-dup2'])
    expect(sent[1].body?.requestId).toBe(sent[0].body?.requestId)
  })

  it('6_確かめの画面で Enter を続けて押しても確定の要求が出ず、二度押しでも要求は1件', async () => {
    let resolve: (() => void) | null = null
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (method === 'POST')
        return new Promise<Response>((r) => {
          resolve = () => r(json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201))
        })
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    const title = within(dialog()).getByRole('heading', { name: '病名を付ける' })
    expect(document.activeElement).toBe(title)
    fireEvent.keyDown(title, { key: 'Enter' })
    fireEvent.keyDown(title, { key: 'Enter' })
    expect(posts(calls)).toHaveLength(0)
    const send = within(dialog()).getByRole('button', { name: '確定する' })
    fireEvent.click(send)
    fireEvent.click(send)
    await wait(20)
    expect(posts(calls)).toHaveLength(1)
    await act(async () => {
      resolve?.()
      await new Promise((r) => setTimeout(r, 30))
    })
  })

  it('HZ125_画面D4 を開き直すと新しい requestId になる', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (method === 'POST') return problem(400, 'date-after-service-date')
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    await screen.findByText(/開始日・転帰日は受付の診療日/)
    confirmOpen()
    confirmSend()
    await wait(30)
    const [a, b] = posts(calls)
    expect(a.body?.requestId).not.toBe(b.body?.requestId)
  })
})

describe('5.1：重なりの知らせを見るとき', () => {
  const closed = row({ diseaseId: 'dz-closed', versionId: 'v-c2', versionNumber: 2, changeKind: 'outcome', outcome: 'discontinued', outcomeOn: '2026-11-01' })
  const open = row({ diseaseId: 'dz-open', versionId: 'v-o1', startedOn: '2026-11-06' })

  it('REQ401_4_転帰の段で転帰済みの病名を継続に戻すと知らせが出て、画面D4 で重なりのチェックを求める（直している病名自身は挙がらない）', async () => {
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([open, closed]) : undefined))
    show()
    fireEvent.click(await screen.findByRole('button', { name: '表示する' }))
    const closedTable = screen.getByRole('table', { name: /転帰済み/ })
    fireEvent.click(within(closedTable).getByRole('button', { name: '転帰を付ける' }))
    expect(screen.queryByText(/継続中の同じ病名があります/)).toBeNull()
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'none' } })
    expect(screen.getByText(/継続中の同じ病名があります：2型糖尿病（開始日 2026\/11\/06）/)).toBeTruthy()
    confirmOpen()
    const section = within(dialog()).getByRole('region', { name: '継続中の同じ病名' })
    expect(within(section).getAllByRole('checkbox')).toHaveLength(1)
    expect(within(section).getByText(/2026\/11\/06/)).toBeTruthy()
    expect(within(dialog()).getByRole('button', { name: '確定する' }).hasAttribute('disabled')).toBe(true)
  })

  it('REQ401_4_継続中の病名に転帰を付けるとき・訂正の段を開いただけ・開始日だけ直したときは知らせが出ない。病名を同じものに変えたときだけ出る', async () => {
    const other = row({ diseaseId: 'dz-htn', versionId: 'v-h1', code: 'ZD9002', name: '本態性高血圧症' })
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([open, other]) : undefined))
    show()
    const table = await screen.findByRole('table', { name: /継続中/ })
    fireEvent.click(within(table).getAllByRole('button', { name: '転帰を付ける' })[0])
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'cured' } })
    expect(screen.queryByText(/継続中の同じ病名があります/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '閉じる' }))
    fireEvent.click(within(dialog()).getByRole('button', { name: '閉じる' })) // 入れかけを閉じる確かめ
    const htnRow = within(table).getByText('本態性高血圧症').closest('tr') as HTMLElement
    fireEvent.click(within(htnRow).getByRole('button', { name: '訂正する' }))
    expect(screen.queryByText(/継続中の同じ病名があります/)).toBeNull()
    fireEvent.change(screen.getByLabelText('開始日'), { target: { value: '2026-10-01' } })
    expect(screen.queryByText(/継続中の同じ病名があります/)).toBeNull()
    await pickName('2型', /2型糖尿病/)
    expect(screen.getByText(/継続中の同じ病名があります：2型糖尿病/)).toBeTruthy()
    await pickName('本態', /本態性高血圧症/)
    expect(screen.queryByText(/継続中の同じ病名があります/)).toBeNull()
  })
})

describe('7.1：確定の結果が分からないとき', () => {
  it('HZ125_503 の後に［やめる］・Esc を押しても段D2 は読むだけで、面D1 の上に［確定されたか確かめる］が残り、同じ requestId・同じ本文で送る', async () => {
    let attempt = 0
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (method === 'POST') {
        attempt += 1
        return attempt === 1 ? problem(503, 'commit-outcome-unknown') : json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    expect(await within(dialog()).findByRole('button', { name: '確定されたか確かめる' })).toBeTruthy()
    fireEvent.keyDown(dialog(), { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText(/病名を確定できたかどうか分かっていません/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
    expect(screen.getByRole('button', { name: '病名を付ける' }).hasAttribute('disabled')).toBe(true)
    expect((screen.getByRole('combobox', { name: '病名' }) as HTMLInputElement).readOnly).toBe(true)
    confirmOpen()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(posts(calls)).toHaveLength(1)
    fireEvent.click(screen.getByRole('button', { name: '確定されたか確かめる' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    await waitFor(() => expect(screen.queryByRole('combobox', { name: '病名' })).toBeNull())
    const [a, b] = posts(calls)
    expect(b.body?.requestId).toBe(a.body?.requestId)
    expect(b.body).toEqual(a.body)
    expect(screen.queryByText(/病名を確定できたかどうか分かっていません/)).toBeNull()
  })

  it('HZ125_応答がない（通信の失敗）ときも結果が分からない扱いにし、［確定されたか確かめる］は同じ requestId で送る', async () => {
    let attempt = 0
    const calls: Call[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        const method = init?.method ?? 'GET'
        calls.push({ url, method, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null })
        if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
        if (url.startsWith('/api/order-masters/diseases')) return json({ items: [master('ZD9001', '2型糖尿病')] })
        attempt += 1
        if (attempt === 1) throw new TypeError('network')
        return json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }),
    )
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    fireEvent.click(await within(dialog()).findByRole('button', { name: '確定されたか確かめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = calls.filter((c) => c.method === 'POST')
    expect(sent[1].body?.requestId).toBe(sent[0].body?.requestId)
  })
})

describe('4.1：版と印の見せ方', () => {
  it('4.1_訂正の後に転帰を付けた病名に「訂正あり（第M版）」が出て、廃止は「マスタで廃止」、版が変わっただけでは出ない', async () => {
    serve((url) =>
      url === '/api/encounters/e-1/diseases'
        ? listOf([
            row({ diseaseId: 'a', versionNumber: 3, changeKind: 'outcome', outcome: 'cured', outcomeOn: '2026-12-01', lastCorrectedVersionNumber: 2, name: '架空の訂正済み病名' }),
            row({ diseaseId: 'b', availability: 'disease-unavailable', name: '架空の廃止病名' }),
            row({ diseaseId: 'c', availability: 'release-outdated', name: '架空の旧版病名', primary: true, suspected: true }),
          ])
        : undefined,
    )
    show()
    const openTable = await screen.findByRole('table', { name: /継続中/ })
    const gone = within(openTable).getByText('架空の廃止病名').closest('tr') as HTMLElement
    expect(within(gone).getByText('マスタで廃止')).toBeTruthy()
    const outdated = within(openTable).getByText('架空の旧版病名').closest('tr') as HTMLElement
    expect(within(outdated).queryByText(/マスタで廃止/)).toBeNull()
    expect(within(outdated).getByText('主病・疑い')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '表示する' }))
    const closedTable = screen.getByRole('table', { name: /転帰済み/ })
    expect(within(closedTable).getByText(/第3版 訂正あり（第2版）/)).toBeTruthy()
    expect(within(closedTable).getByText(/治ゆ 2026\/12\/01/)).toBeTruthy()
  })

  it('4.2_版の履歴の状態は、後の版が訂正なら「訂正済み（第N版に置き換え）」、それ以外は「置き換え済み（第N版）」', async () => {
    serve((url) => {
      if (url === '/api/encounters/e-1/diseases') return listOf([row({ versionNumber: 3, versionId: 'v-3' })])
      if (url.startsWith('/api/diseases/dz-1/versions'))
        return json({
          encounterId: 'e-1',
          patientId: 'p-1',
          diseaseId: 'dz-1',
          versions: [
            row({ versionId: 'v-1' }),
            { ...row({ versionId: 'v-2', versionNumber: 2, changeKind: 'corrected', startedOn: '2026-10-01' }), correctionReason: '架空の理由：開始日の誤り' },
            row({ versionId: 'v-3', versionNumber: 3, changeKind: 'outcome', startedOn: '2026-10-01', outcome: 'cured', outcomeOn: '2026-12-10' }),
          ],
        })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '履歴を見る' }))
    const history = await screen.findByRole('region', { name: '病名の版の履歴' })
    await within(history).findByText('今の版')
    expect(within(history).getByText('置き換え済み（第3版）')).toBeTruthy()
    expect(within(history).getByText('訂正済み（第2版に置き換え）')).toBeTruthy()
    expect(within(history).getByText(/訂正 理由：「架空の理由：開始日の誤り」/)).toBeTruthy()
  })
})

describe('7節：409 の後', () => {
  it('7_disease-version-conflict の後に［今の版をもとにやり直す］で開いた画面D4 の「今の版」と expectedVersionId は読み直した版', async () => {
    let reread = false
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET')
        return listOf([reread ? row({ versionId: 'v-3', versionNumber: 3, changeKind: 'updated', primary: true }) : row({ versionId: 'v-2', versionNumber: 2 })])
      if (method === 'POST') {
        if (!reread) {
          reread = true
          return problem(409, 'disease-version-conflict', { currentVersionId: 'v-3', currentVersionNumber: 3 })
        }
        return json({ diseaseId: 'dz-1', versionId: 'v-4', versionNumber: 4, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '転帰を付ける' }))
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'cured' } })
    confirmOpen()
    confirmSend()
    expect(await screen.findByText(/別の画面で変えられています（今は第3版）。入力は残っています/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '今の版をもとにやり直す' }))
    const d = dialog()
    expect(within(d).getByRole('columnheader', { name: '今の版（第3版）' })).toBeTruthy()
    expect(within(d).getByRole('row', { name: /主病 はい はい/ })).toBeTruthy()
    confirmSend()
    await screen.findByText(/確定しました/)
    const sent = posts(calls)
    expect(sent[1].body?.expectedVersionId).toBe('v-3')
    expect(sentDisease(sent[1]).primary).toBe(true)
    expect(sentDisease(sent[1]).outcome).toEqual({ kind: 'cured', on: '2026-12-10' })
  })

  it('7_master-entry-unavailable の文は、その欄を選び直すと消える', async () => {
    serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([])
      if (method === 'POST') return problem(409, 'master-entry-unavailable', { items: [{ field: 'name', reason: 'unavailable' }] })
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    confirmOpen()
    confirmSend()
    expect(await screen.findByText(/この病名（修飾語）は今のマスタで使えません/)).toBeTruthy()
    await pickName('本態', /本態性高血圧症/)
    expect(screen.queryByText(/この病名（修飾語）は今のマスタで使えません/)).toBeNull()
  })
})

describe('7節：受付の状態', () => {
  it('7_受付済みでは操作を押せず、診察終了以降は入口を出さずに文を出す', async () => {
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([row()]) : undefined))
    show({ status: 'accepted' })
    // 一覧を読み終えてから（読み込み中の disabled と取り違えない）確かめる
    expect((await screen.findByRole('button', { name: '転帰を付ける' })).hasAttribute('disabled')).toBe(true)
    expect(screen.getByRole('button', { name: '病名を付ける' }).hasAttribute('disabled')).toBe(true)
    cleanup()
    serve((url) => (url === '/api/encounters/e-1/diseases' ? listOf([row()]) : undefined))
    show({ status: 'examination_finished' })
    expect(await screen.findByText('記録を確定した後の受付では、病名を付けたり変えたりできません。')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '病名を付ける' })).toBeNull()
    expect(screen.queryByRole('button', { name: '訂正する' })).toBeNull()
  })
})

describe('#777：開始日・転帰日は文字の欄（UW-4-7）', () => {
  it('読めない日付と受付の診療日より後の日付は確定できず理由が出る。全角は受け、YYYY-MM-DD で送る', async () => {
    let added = false
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf(added ? [row({ diseaseId: 'dz-new', changedInThisEncounter: true })] : [])
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') {
        added = true
        return json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      return undefined
    })
    show()
    await openAdd()
    await pickName('2型', /2型糖尿病/)
    const day = screen.getByLabelText<HTMLInputElement>('開始日')
    expect([day.type, day.value]).toEqual(['text', '2026/12/10'])
    const confirm = () => screen.getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    const cases = [
      ['12/01', '開始日は 2026/12/15 の形で入れてください'],
      ['', '開始日を入れてください'],
      ['2026/12/11', '開始日は受付の診療日（2026/12/10）以前にしてください'],
    ] as const
    for (const [typed, reason] of cases) {
      fireEvent.change(day, { target: { value: typed } })
      expect(screen.getByText(`確定できない理由：${reason}`)).toBeTruthy()
      expect(confirm().disabled).toBe(true)
    }
    fireEvent.change(day, { target: { value: '２０２６／１２／０１' } })
    confirmOpen()
    expect(within(dialog()).getByRole('row', { name: /開始日 2026\/12\/01/ })).toBeTruthy()
    confirmSend()
    await screen.findByText(/確定しました（10:40）/)
    const sent = posts(calls)[0]!.body!.disease as { startedOn: string }
    expect(sent.startedOn).toBe('2026-12-01')
  })

  it.each([
    ['全角', '２０２６／１２／０５'],
    ['区切りなし', '20261205'],
  ])('転帰日は、読めない字・空・受付の診療日より後・開始日より前が確定できない理由に出る。%s は受け、outcome.on に YYYY-MM-DD で送る', async (_name, good) => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return listOf([row({ startedOn: '2026-10-09' })])
      if (url === '/api/diseases/dz-1/versions' && method === 'POST') return json({ diseaseId: 'dz-1', versionId: 'v-2', versionNumber: 2, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '転帰を付ける' }))
    fireEvent.change(screen.getByLabelText('転帰'), { target: { value: 'cured' } })
    const day = screen.getByLabelText<HTMLInputElement>('転帰日')
    expect([day.type, day.value]).toEqual(['text', '2026/12/10'])
    const confirm = () => screen.getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    const cases = [
      ['12/15', '転帰日は 2026/12/15 の形で入れてください'],
      ['', '転帰日を入れてください'],
      ['2026/12/11', '転帰日は受付の診療日（2026/12/10）以前にしてください'],
      ['2026/10/08', '転帰日は開始日以降にしてください'],
    ] as const
    for (const [typed, reason] of cases) {
      fireEvent.change(day, { target: { value: typed } })
      expect(screen.getByText(`確定できない理由：${reason}`)).toBeTruthy()
      expect(confirm().disabled).toBe(true)
    }
    fireEvent.change(day, { target: { value: good } })
    confirmOpen()
    expect(within(dialog()).getByRole('row', { name: /治ゆ 2026\/12\/05【変更】/ })).toBeTruthy()
    confirmSend()
    await screen.findByText(/確定しました/)
    expect((posts(calls)[0]!.body!.disease as { outcome: unknown }).outcome).toEqual({ kind: 'cured', on: '2026-12-05' })
  })
})
