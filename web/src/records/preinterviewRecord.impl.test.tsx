// #1362（予診の記録の帯）の、実装者の試験。受入テスト（preinterviewRecord.acceptance.test.tsx）にない組だけを置く：
// 実装前の確かめ（臨床安全、PR #1378）の推奨3点と、実装で決めた細部（docs/specs/preinterview.md 15.14）。架空の患者だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { Call } from '../questionnaires/testkit.test'
import {
  callsTo, clockAt, expectSays, findCard, holder, locked, nurseA, openP, preinterview, problem, reply, resendName, screenSays, servePreinterviews, settle, show, textOf, wholeText, type Field, type Kit,
} from './preinterviewEditKit.test'

const createPath = /^\/api\/encounters\/e-1\/preinterviews$/
const recordName = '予診を記録する'
const recorded = '予診を記録しました。受付の状態：予診済み'
const unknown = '予診を記録できたか、確かめられませんでした。'
const checkList = '上の並びに、測った日時が 2026/12/17 10:20 の予診があるかを確かめてください。'
const unread = '今の並びを読み込めませんでした。'

let kit: Kit
/** 作成の要求への答え（1つずつ使う。ここでは順番に決めておく）。 */
let answers: ((c: Call) => Response | Promise<Response>)[]
/** 並びの読みを失敗させるか。 */
let listFails: boolean

const offline = () => Promise.reject(new TypeError('offline'))
const noCode = (status: number) => reply({ title: 'x', status }, status)
const stored = () => reply({ preinterviewId: 'pi-new', versionId: 'pi-new-v1', versionNumber: 1, encounterStatus: 'pre_examined' }, 201)
/** 記録される。 */
const record = () => {
  kit.pis.push(preinterview('pi-new', 'e-1', '2026-12-17T10:20:00', { 'i-pulse': '68' }))
  return stored()
}

beforeEach(() => {
  clockAt('2026-12-17T10:20:00')
  kit = servePreinterviews([])
  answers = []
  listFails = false
  const usual = kit.server.first
  kit.server.first = (c) => {
    if (!createPath.test(c.path)) return usual(c)
    if (c.method === 'POST') return answers.shift()!(c)
    return listFails ? noCode(503) : usual(c)
  }
})

const posts = () => callsTo(kit.server, 'POST', createPath)
const listReads = () => callsTo(kit.server, 'GET', createPath).length
const theButton = (name: string) => screen.getByRole<HTMLButtonElement>('button', { name })
const entry = (name: string) => within(screen.getByRole('form', { name: recordName })).getByLabelText<Field>(new RegExp(`^${name}`))
function press(name: string, detail = 0): void {
  theButton(name).focus()
  fireEvent.click(theButton(name), { detail })
}
async function open(who = nurseA): Promise<void> {
  show(who)
  await openP('e-1')
  await settle()
}
/** 脈拍 68 を送り、応答だけが届かない（recordedFirst なら、サーバーでは記録された）。 */
async function toUnknown(recordedFirst: boolean): Promise<void> {
  await open()
  fireEvent.change(entry('脈拍'), { target: { value: '68' } })
  answers.push(() => {
    if (recordedFirst) record()
    return offline()
  })
  press(recordName)
  await expectSays(unknown)
  await settle()
}

describe('#1362 15.14：送り直しの 200 の直後に届いた2回目の押し（実装前の確かめの推奨1。HZ-104・HZ-132）', () => {
  it('［もう一度送って確かめる］の場所に替わって出た［予診を記録する］に当たっても送らず、完了の知らせが残る。1秒あければ受ける', async () => {
    let clock = 5_000
    vi.spyOn(performance, 'now').mockImplementation(() => clock)
    try {
      await toUnknown(true)
      clock += 5_000
      answers.push(stored)
      press(resendName, 1)
      await expectSays(recorded)
      const before = posts().length
      for (const detail of [1, 2, 1]) { // 1つめを1にする：2 から始めると、数で断る決まりだけで通り、答えの後の1秒の守りを確かめない
        fireEvent.click(theButton(recordName), { detail })
        clock += 600
      }
      await settle()
      expect(posts()).toHaveLength(before)
      expect(screenSays(recorded)).toBe(true)
      clock += 1_000
      answers.push(() => problem(400, 'preinterview-empty'))
      fireEvent.click(theButton(recordName), { detail: 1 })
      await waitFor(() => expect(posts()).toHaveLength(before + 1))
    } finally {
      vi.restoreAllMocks()
    }
  })
})

describe('#1362 15.14：送り直しの断りで「上の並びに…」と頼む前に、並びを読み直す（実装前の確かめの推奨2。HZ-104）', () => {
  const cases = [
    ['403', () => noCode(403)],
    ['404', () => problem(404, 'not-found')],
    ['409 preinterview-context-mismatch', () => problem(409, 'preinterview-context-mismatch')],
    ['知らない符号', () => problem(409, 'fictional-unknown-code')],
    ['符号のない 400', () => noCode(400)],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
  ] as const

  it.each(cases)('%s：1回目が後から記録されていても、頼む文が出た時点で並びに出ている', async (_, answer) => {
    await toUnknown(false)
    expect(findCard('pi-new')).toBeNull()
    // 1回目の処理が、画面が並びを読んだ後に終わった
    record()
    const reads = listReads()
    answers.push(answer)
    press(resendName)
    await expectSays(checkList)
    expect(listReads()).toBeGreaterThan(reads)
    expect(findCard('pi-new')).not.toBeNull()
    expect(screenSays(unread)).toBe(false)
  })

  it.each(cases)('%s で、並びも読み直せない：読み込めなかったことと［もう一度読み込む］を足す。読み込めれば並びに出て、欄は書けないまま', async (_, answer) => {
    await toUnknown(true)
    listFails = true
    answers.push(answer)
    press(resendName)
    await expectSays(checkList)
    await expectSays(unread)
    expect(wholeText()).not.toMatch(/予診を記録できませんでした|記録していません/)
    listFails = false
    press('もう一度読み込む')
    await waitFor(() => expect(screenSays(unread)).toBe(false))
    expect(findCard('pi-new')).not.toBeNull()
    expect(screenSays(checkList)).toBe(true)
    expect(locked(entry('脈拍'))).toBe(true)
    expect(theButton(resendName)).toBeTruthy()
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('#1362 15.6：送り直しが欄の形の誤り（400 errors）で断られた（実装前の確かめの推奨3）', () => {
  it.each([
    ['interview', '使えない文字が含まれています', () => entry('聞き取り')],
    ['measuredAt', '測った日時が読めません', () => screen.getByLabelText('測った日時')],
  ] as const)('%s：1回目も同じ本文で断られているので、入力を残して欄を書ける形に戻し、その欄へ移る', async (key, text, field) => {
    await toUnknown(false)
    answers.push(() => reply({ title: 'x', status: 400, errors: { [key]: [text] } }, 400))
    press(resendName)
    await expectSays(text)
    await waitFor(() => expect(document.activeElement).toBe(field()))
    expect(field().getAttribute('aria-invalid')).toBe('true')
    expect(entry('脈拍').value).toBe('68')
    expect(locked(entry('脈拍'))).toBe(false)
    expect(theButton(recordName)).toBeTruthy()
  })
})

describe('#1362 15.14：実装で決めた細部', () => {
  it('記録できた後に並びを読み直せない：完了の文を残し、読み込めなかったことと［もう一度読み込む］を足す。フォーカスは知らせのまま', async () => {
    await open()
    fireEvent.change(entry('脈拍'), { target: { value: '68' } })
    answers.push(() => {
      listFails = true
      return record()
    })
    press(recordName)
    await expectSays(recorded)
    await expectSays(unread)
    expect(textOf(document.activeElement)).toContain(recorded.replace(/\s/g, ''))
    listFails = false
    press('もう一度読み込む')
    await waitFor(() => expect(findCard('pi-new')).not.toBeNull())
    await waitFor(() => expect(screenSays(unread)).toBe(false))
    expect(screenSays(recorded)).toBe(true)
  })

  it('「本日の検査」が最後に届くとき：届くまで見出しにあり、届いて段の高さが決まってから最初の測定の欄へ移る（読めなかったときも同じ）', async () => {
    const held = holder()
    const usual = kit.server.first
    kit.server.first = (c) => (c.path === '/api/encounters/e-1/lab-orders/due' ? held.hold(c) : usual(c))
    await open({ ...nurseA, permissions: [...nurseA.permissions, 'specimen.collect.view'] })
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: /^予診\s*対象：/ }))
    await held.deliver(0, () => noCode(503))
    await waitFor(() => expect(document.activeElement).toBe(entry('血圧（上）')))
  })
})
