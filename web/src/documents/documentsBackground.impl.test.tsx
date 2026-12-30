// #1386・HZ-110：診察画面の［療養計画書を作る］は、文書を作ってから文書を書く画面へ移る。作ってしまった後に離れる前の確かめが出ないよう、既往歴・他院の処方薬の書きかけがある間は、作る前に止める。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { expect, it, vi } from 'vitest'
import { createPost, docPane, doctorSession, json, openDocTab, openExam, pause, press, recordSave, start, type, waitPage, writing, type Desk } from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

const none = { status: 'unconfirmed', stateEventId: null, noneConfirmation: null }
const open = async (): Promise<Desk> => {
  const desk = start(
    [],
    (d) => d.answer((c) => c.method === 'GET' && /^\/api\/patients\/p-1\/medical-background/.test(c.path), () => json({ patientId: 'p-1', medicalHistory: { ...none, entries: [] }, outsideMedications: { ...none, activeEntries: [], discontinuedEntries: [] }, history: null, openToken: 'm-1' }), true),
    { ...doctorSession, permissions: [...new Set([...doctorSession.permissions, 'allergy.record', 'allergy.record.view'])] },
  )
  await openExam()
  await openDocTab()
  fireEvent.click(screen.getByRole('tab', { name: /^病名・既往歴/ }))
  fireEvent.click(await screen.findByRole('button', { name: '＋既往を記録する' }))
  return desk
}
const name = () => within(screen.getByRole('region', { name: /^既往歴・他院の処方薬/ })).getByRole<HTMLInputElement>('textbox', { name: /^病名/ })
const stopped = '参照の［病名・既往歴］のタブの既往歴・他院の処方薬に、入力が残っています（自動では記録されません）。文書を書く画面へは移っていません。'

it('書きかけがあれば、作らず、移らず、理由を出して入力を残す。入力を消せば移る', async () => {
  const desk = await open()
  fireEvent.change(name(), { target: { value: '架空の書きかけ' } })
  press('療養計画書を作る', docPane())
  await waitPage(stopped)
  await pause()
  expect(writing()).toBe(false)
  expect(desk.of(createPost)).toEqual([])
  expect(name().value).toBe('架空の書きかけ')
  fireEvent.change(name(), { target: { value: '' } })
  press('療養計画書を作る', docPane())
  await waitFor(() => expect(writing()).toBe(true))
})

it('記録の下書きの保存を待つ間に書き始めても、移らない', async () => {
  let held: ReturnType<Desk['hold']> | null = null
  const desk = await open()
  held = desk.hold(recordSave)
  type(screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S/ }), '文書の前に書いた訴え')
  press('療養計画書を作る', docPane())
  await waitFor(() => expect(held.arrived()).toBe(true))
  fireEvent.change(name(), { target: { value: '架空の書きかけ' } })
  await held.release()
  await waitPage(stopped)
  expect(writing()).toBe(false)
  expect(desk.of(createPost)).toEqual([])
  expect(name().value).toBe('架空の書きかけ')
})
