// #546（問診の取り込みと確認の画面。リスクA。REQ-102）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/questionnaire-intake.md 17節。部品の名前（画面Q の component など）は設計にないので、業務の枠（Workspace）を描き、
// 受付一覧から［問診を開く］［診察画面を開く］で入る。応答の形は実装済みのサーバー（QuestionnaireEndpoints.cs・QuestionnaireViews.cs。PR #933）から写した。
// 架空の患者だけを使う。P1 は架空 春子（受付 E1 09:55 と、同じ日の再受付 E3 14:00）、P2 は架空 栄子（受付 E2 10:20）、P3 は架空 夏男（受付 E4 10:40）。
// 名前：CI のジョブの選び方（scripts/ci-select-jobs.sh）が web/src の *.test.* でないファイルを実装と数えるので、試験だけが使うこの部品も
// *.test.tsx にし、末尾に偽のサーバー自身の試験を置く（#713 の受入テストと同じ形）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

export type Json = Record<string, unknown>
export const clerk = { staffId: 'c-1', displayName: '架空 事務子' }
export const nurse = { staffId: 'n-1', displayName: '架空 看子' }
export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
/** 日本時間の時刻（2026/12/17）を、応答の形（ISO 8601）にする。 */
export const jst = (time: string) => new Date(`2026-12-17T${time}:00+09:00`).toISOString()

// ---- 応答の形 ----

export type Kind = 'allergies' | 'current_medications' | 'chief_complaint' | 'onset'
const itemNames: Record<Kind, string> = { allergies: 'アレルギー', current_medications: '服用中の薬', chief_complaint: '主訴', onset: '症状が始まった時期' }
export const kinds = Object.keys(itemNames) as Kind[]
export const items = kinds.map((k, i) => ({
  itemId: `item-${k}`, code: k, kind: k === 'allergies' || k === 'current_medications' ? 'presence' : 'text', standardKind: k, name: itemNames[k], displayOrder: i + 1, active: true, revision: 1,
}))

export function answer(kind: Kind, presence: 'yes' | 'no' | 'unknown' | null, text: string | null = null): Json {
  return { itemId: `item-${kind}`, itemName: itemNames[kind], itemKind: presence === null ? 'text' : 'presence', standardKind: kind, presence, text }
}
export const unansweredOf = (answers: readonly Json[]): Kind[] => ['chief_complaint' as const, 'onset' as const, 'current_medications' as const, 'allergies' as const].filter((k) => !answers.some((a) => a.standardKind === k))
export const penicillin = [answer('allergies', 'yes', 'ペニシリン（発疹）'), answer('chief_complaint', null, 'のどが渇く')]

export function entry(answers: readonly Json[], over: Json = {}): Json {
  return { versionNumber: 1, enteredAt: jst('09:58'), enteredBy: clerk, freeText: null, answers, ...over }
}

const sizeOfImage = new Map<string, number>()
/** 画像のバイト列は、画像ごとに長さを変える（どの画像を出しているかを、blob: の URL の元の長さで見分ける）。 */
const sizeOf = (imageId: string): number => {
  if (!sizeOfImage.has(imageId)) sizeOfImage.set(imageId, 1001 + sizeOfImage.size)
  return sizeOfImage.get(imageId)!
}
export function image(imageId: string, over: Json = {}): Json {
  return {
    imageId, kind: 'questionnaire', mediaType: 'image/png', byteSize: sizeOf(imageId), width: 1240, height: 1754, orientation: 1,
    attachedAt: jst('09:58'), attachedBy: clerk, transferredFromAnotherQuestionnaire: false, ...over,
  }
}

export const unconfirmed: Json = {
  state: 'unconfirmed', confirmedAt: null, confirmedBy: null, confirmedProfession: null, confirmedThroughChangeNumber: null,
  confirmedEntryVersionNumber: null, confirmedEntryEnteredBy: null, confirmedByAlsoChanged: null, confirmedStandardAnswers: null,
}
/** 確かめた時点の標準の答え（7.2。いつもこの順で2つ）。 */
const standardAnswers = (answers: readonly Json[]) =>
  (['allergies', 'current_medications'] as const).map((standardKind) => {
    const a = answers.find((x) => x.standardKind === standardKind)
    return { standardKind, answered: a !== undefined, presence: a?.presence ?? null, text: a?.text ?? null }
  })
export function confirmation(state: 'confirmed' | 'changed-after-confirmation', through: number, answers: readonly Json[], over: Json = {}): Json {
  return {
    state, confirmedAt: jst('10:04'), confirmedBy: nurse, confirmedProfession: 'nurse', confirmedThroughChangeNumber: through,
    confirmedEntryVersionNumber: 1, confirmedEntryEnteredBy: clerk, confirmedByAlsoChanged: false, confirmedStandardAnswers: standardAnswers(answers), ...over,
  }
}

/** 今の結び付けの問診（7.2 の questionnaire）。未入力の標準の項目は、サーバーと同じく答えから決めておく（over で差し替えられる）。 */
export function questionnaire(questionnaireId: string, answers: readonly Json[] | null = penicillin, over: Json = {}): Json {
  return {
    questionnaireId, provenance: 'patient-reported', changeNumber: 3, linkNumber: 1, linkedAt: jst('09:57'), linkedBy: clerk,
    entry: answers === null ? null : entry(answers), images: [], removedImageCount: 0, misfiledImageCount: 0,
    unansweredStandardKinds: unansweredOf(answers ?? []), changeTiming: 'none', lastChangedAt: jst('09:58'), lastChangeKind: 'entry_saved', confirmation: unconfirmed, ...over,
  }
}

/** 履歴（7.2）。指定のないところは、今の問診から「結び付けた・書き写した」だけの履歴を作る。 */
export function history(q: Json, over: Json = {}): Json {
  const now = q.entry as Json | null
  return {
    questionnaireId: q.questionnaireId, changeNumber: q.changeNumber,
    changes: [
      { changeNumber: 1, kind: 'linked', at: q.linkedAt, by: q.linkedBy },
      { changeNumber: q.changeNumber, kind: q.lastChangeKind, at: q.lastChangedAt, by: now?.enteredBy ?? clerk },
    ],
    confirmations: [], links: [{ linkNumber: q.linkNumber, linkedAt: q.linkedAt, linkedBy: q.linkedBy, samePatient: true, unlinkedAt: null, unlinkedBy: null, reason: null }],
    entries: now === null ? [] : [{ ...now, changeNumber: q.changeNumber, unansweredStandardKinds: q.unansweredStandardKinds, correctionReason: null }],
    images: (q.images as Json[]).map((i) => ({ ...i, removal: null, transferred: false })), ...over,
  }
}

// ---- 偽のサーバー ----

export const people = {
  'p-1': { patientId: 'p-1', patientNumber: '101', name: '架空　春子', nameKana: 'カクウ　ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female' },
  'p-2': { patientId: 'p-2', patientNumber: '104', name: '架空　栄子', nameKana: 'カクウ　エイコ', birthDate: '1971-08-02', age: 55, sex: 'female' },
  'p-3': { patientId: 'p-3', patientNumber: '215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1970-05-08', age: 56, sex: 'male' },
} as const
type PersonId = keyof typeof people
export type EncounterKey = 'e-1' | 'e-2' | 'e-3' | 'e-4'
export const visits: Record<EncounterKey, { patientId: PersonId; time: string; number: string }> = {
  'e-1': { patientId: 'p-1', time: '09:55', number: '0000101' },
  'e-2': { patientId: 'p-2', time: '10:20', number: '0000104' },
  'e-3': { patientId: 'p-1', time: '14:00', number: '0000101' },
  'e-4': { patientId: 'p-3', time: '10:40', number: '0000215' },
}
const department = { id: 'dep-1', code: '01', name: '糖尿病内科' }

export const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

export type Call = { readonly method: string; readonly path: string; readonly query: URLSearchParams; readonly headers: Headers; readonly body: Json; readonly raw: unknown }
type Answer = Response | Promise<Response> | undefined
export type Server = {
  /** 受付ごとの問診（null は問診なし）と、この受付から取り消した問診。試験が書き換えると「別の職員が変えた」になる。 */
  readonly at: Record<EncounterKey, { questionnaire: Json | null; unlinked: Json[] }>
  /** 履歴の差し替え（問診のIDごと）。 */
  readonly histories: Record<string, Json>
  /** 結び付いていない問診（7.5。一覧の項目と中身）と、移す先を待つ画像（7.6）。 */
  unlinkedList: Json[]
  unlinkedDetail: Record<string, Json>
  misfiled: Json[]
  items: readonly Json[]
  status: string
  /** 医療機関が開く理由を求める設定（accessReason のない読みは 403）。 */
  reasonRequired: boolean
  /** P1 と P2 に「同一人物の疑い」の印を付ける（帯2に相手の患者IDのボタンが出て、画面Q から直に別の患者を開ける）。 */
  suspectedSame: boolean
  /** 先に答える口。undefined ならふつうの応答。 */
  first: (call: Call) => Answer
  /** ふつうの応答（first で、処理だけを済ませて応答を失わせるときに使う）。 */
  readonly answer: (call: Call) => Answer
  readonly calls: Call[]
}

function allergies(patientId: string): Json {
  const present = { entryId: 'al-1', versionId: 'alv-1', version: 1, cause: '架空抗菌薬K', symptom: null, createdAt: jst('09:00'), createdBy: doctor, recordedAt: jst('09:00'), recordedBy: doctor }
  return {
    patientId, readAt: jst('10:00'), visibleCategories: ['drug', 'food', 'other'], hiddenCategories: [],
    summary: { overall: 'present', presentCategories: ['drug'], unconfirmedCategories: ['food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null },
    categories: ['drug', 'food', 'other'].map((category) =>
      category === 'drug'
        ? { category, status: 'present', stateEventId: 's-1', stateVersion: 1, noneConfirmation: null, entries: [present] }
        : { category, status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] }),
    linkedPatients: [], history: null, openToken: `allergy-${patientId}`,
  }
}

export function serve(start: Partial<Record<EncounterKey, Json | null>> = {}): Server {
  const at = Object.fromEntries((Object.keys(visits) as EncounterKey[]).map((e) => [e, { questionnaire: start[e] ?? null, unlinked: [] as Json[] }])) as Server['at']
  const server: Server = {
    at, histories: {}, unlinkedList: [], unlinkedDetail: {}, misfiled: [], items, status: 'in_examination', reasonRequired: false, suspectedSame: false, first: () => undefined, answer: (call) => respond(call), calls: [],
  }
  let sequence = 0
  /** 6.2a の口で通った送信（requestId ごと）。同じ送信には同じ組を返す。 */
  const firstImages = new Map<string, { sent: string; raw: unknown; made: Json }>()
  const linked = (questionnaireId: string) => (Object.keys(visits) as EncounterKey[]).find((e) => at[e].questionnaire?.questionnaireId === questionnaireId)
  const identityLinks = (id: PersonId): Json[] => (server.suspectedSame && id !== 'p-3' ? [{ linkId: 'l-1', otherPatient: people[id === 'p-1' ? 'p-2' : 'p-1'], reason: '試験', createdAt: jst('09:00'), createdBy: clerk, removal: null }] : [])
  const detail = (id: PersonId): Json => ({
    ...people[id], hasSameKana: false, hasActiveIdentityLink: server.suspectedSame && id !== 'p-3',
    demographicsVersion: { versionId: `v-${id}`, version: 1, changeKind: 'registration', recordedAt: jst('09:00'), recordedBy: clerk },
    postalCode: null, address: null, phone: null, registeredAt: jst('09:00'), registeredBy: clerk, identityLinks: identityLinks(id), pendingCorrectionReview: false,
    visitInfoAvailable: false, lastVisitDate: null, versions: [], identityLinkHistory: [],
  })
  const encounter = (e: EncounterKey): Json => ({
    encounterId: e, patientId: visits[e].patientId, serviceDate: '2026-12-17', acceptedAt: jst(visits[e].time), department, attendingPhysician: doctor, visitKind: 'return', status: server.status,
  })
  const row = (e: EncounterKey): Json => ({
    ...encounter(e), ...people[visits[e].patientId], hasSameKana: false, hasActiveIdentityLink: false,
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  })
  const imageBody = (imageId: string) => new Response(new Uint8Array(sizeOf(imageId)), { status: 200, headers: { 'Content-Type': 'image/png' } })
  /** 書き込みの照合（6.0・6.1）。通れば今の問診。 */
  const locked = (questionnaireId: string, patientId: unknown, encounterId: unknown, expected: unknown): Json | Response => {
    const e = linked(questionnaireId)
    if (e === undefined) return problem(409, 'questionnaire-unlinked')
    if (e !== encounterId || visits[e].patientId !== patientId) return problem(409, 'questionnaire-context-mismatch')
    const q = at[e].questionnaire!
    return Number(expected) === q.changeNumber ? q : problem(409, 'questionnaire-changed', { changeNumber: q.changeNumber })
  }
  const next = (q: Json, over: Json): number => {
    const changeNumber = Number(q.changeNumber) + 1
    const c = q.confirmation as Json
    Object.assign(q, { changeNumber, confirmation: c.state === 'unconfirmed' ? c : { ...c, state: 'changed-after-confirmation' }, ...over })
    return changeNumber
  }

  const respond = (c: Call): Answer => {
    const { method, path, query, body } = c
    const get = method === 'GET'
    if (path === '/api/patients/correction-reviews/count') return reply({ count: 0 })
    if (path === '/api/system/status') return reply({ status: 'ok', instanceId: 'x', instanceCreatedAt: jst('08:00'), applicationVersion: '0' })
    if (path === '/api/encounters' && get) return reply({ serviceDate: '2026-12-17', serverNow: jst('15:00'), items: (Object.keys(visits) as EncounterKey[]).map(row) })
    if (path === '/api/questionnaire-items' && get) return reply({ items: server.items })
    if (path === '/api/unlinked-questionnaires' && get) return reply({ items: server.unlinkedList })
    if (path === '/api/misfiled-questionnaire-images' && get) return reply({ items: server.misfiled })
    let m = /^\/api\/misfiled-questionnaire-images\/([^/]+)\/content$/.exec(path)
    if (m && get) return imageBody(m[1]!)
    m = /^\/api\/unlinked-questionnaires\/([^/]+)$/.exec(path)
    if (m && get) return server.unlinkedDetail[m[1]!] === undefined ? problem(404, 'not-found') : reply(server.unlinkedDetail[m[1]!])
    m = /^\/api\/unlinked-questionnaires\/[^/]+\/images\/([^/]+)\/content$/.exec(path)
    if (m && get) return imageBody(m[1]!)
    m = /^\/api\/encounters\/(e-[1234])$/.exec(path)
    if (m && get) return reply(encounter(m[1] as EncounterKey))
    m = /^\/api\/encounters\/(e-[1234])\/(records|prescriptions|prescription-sources|preinterviews)$/.exec(path)
    if (m && get) {
      const base = { encounterId: m[1], patientId: visits[m[1] as EncounterKey].patientId }
      if (m[2] === 'records') return reply({ ...base, finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      if (m[2] === 'prescriptions') return reply({ ...base, finalized: [], myDrafts: [], otherDrafts: [] })
      if (m[2] === 'preinterviews') return reply({ ...base, preinterviews: [] })
      return reply({ ...base, items: [] })
    }
    // 患者の情報を読む口：開く理由を求める設定（REQ-702 の2）
    const readsPatient = get && (/^\/api\/patients\/p-[123]$/.test(path) || /^\/api\/encounters\/[^/]+\/questionnaire(\/refresh)?$/.test(path) || path.startsWith('/api/questionnaires/'))
    if (server.reasonRequired && readsPatient && !query.has('accessReason')) return problem(403, 'access-reason-required')
    m = /^\/api\/patients\/(p-[123])$/.exec(path)
    if (m && get) return reply(detail(m[1] as PersonId))
    m = /^\/api\/patients\/(p-[123])\/allergies(\/refresh)?$/.exec(path)
    if (m && get) return reply(allergies(m[1]!))
    m = /^\/api\/encounters\/(e-[1234])\/questionnaire(\/refresh)?$/.exec(path)
    if (m && get) {
      const e = m[1] as EncounterKey
      if (query.get('patientId') !== visits[e].patientId) return problem(409, 'questionnaire-context-mismatch')
      const refresh = m[2] !== undefined
      if (refresh && c.headers.get('X-Zero-Open-Token') !== `open-${e}`) return problem(403, 'refresh-not-opened')
      return reply({ patientId: visits[e].patientId, encounterId: e, questionnaire: at[e].questionnaire, unlinkedFromThisEncounter: at[e].unlinked, openToken: refresh ? null : `open-${e}` })
    }
    m = /^\/api\/encounters\/(e-[1234])\/questionnaires$/.exec(path)
    if (m && method === 'POST') {
      const e = m[1] as EncounterKey
      const live = at[e].questionnaire
      if (body.patientId !== visits[e].patientId) return problem(409, 'questionnaire-context-mismatch')
      if (live !== null) return problem(409, 'encounter-has-questionnaire', { questionnaireId: live.questionnaireId })
      const questionnaireId = `q-new-${++sequence}`
      at[e].questionnaire = questionnaire(questionnaireId, null, { changeNumber: 1, lastChangeKind: 'linked' })
      return reply({ questionnaireId, changeNumber: 1 }, 201)
    }
    // 問診のない受付への最初の添付：作成と添付が1つの要求（6.2a。照合 → 冪等キー → 取消 → 既にある問診の順）
    m = /^\/api\/encounters\/(e-[1234])\/questionnaires\/images$/.exec(path)
    if (m && method === 'POST') {
      const e = m[1] as EncounterKey
      const live = at[e].questionnaire
      const requestId = query.get('requestId')
      if (requestId === null || !['questionnaire', 'brought_document'].includes(query.get('kind') ?? '') || !(c.raw instanceof File)) return problem(400, 'questionnaire-image-query-invalid')
      if (query.get('patientId') !== visits[e].patientId) return problem(409, 'questionnaire-context-mismatch')
      const sent = `${path}?${String(query)}`
      const prior = firstImages.get(requestId)
      if (prior !== undefined) return prior.sent === sent && prior.raw === c.raw ? reply(prior.made) : problem(409, 'request-id-reused')
      if (server.status === 'cancelled') return problem(409, 'encounter-cancelled')
      if (live !== null) return problem(409, 'encounter-has-questionnaire', { questionnaireId: live.questionnaireId })
      const questionnaireId = `q-new-${++sequence}`
      const imageId = `img-new-${++sequence}`
      at[e].questionnaire = questionnaire(questionnaireId, null, { changeNumber: 2, images: [image(imageId, { kind: query.get('kind'), attachedAt: jst('10:06') })], lastChangeKind: 'image_attached', lastChangedAt: jst('10:06') })
      const made = { questionnaireId, imageId, changeNumber: 2, width: 1240, height: 1754, mediaType: 'image/png' }
      firstImages.set(requestId, { sent, raw: c.raw, made })
      return reply(made, 201)
    }
    m = /^\/api\/encounters\/(e-[1234])\/questionnaire-links$/.exec(path)
    if (m && method === 'POST') {
      const e = m[1] as EncounterKey
      const source = server.unlinkedDetail[String(body.questionnaireId)]
      if (body.patientId !== visits[e].patientId) return problem(409, 'questionnaire-context-mismatch')
      if (source === undefined) return problem(404, 'not-found')
      if (body.expectedChangeNumber !== source.changeNumber) return problem(409, 'questionnaire-changed', { changeNumber: source.changeNumber })
      const changeNumber = Number(source.changeNumber) + 1
      at[e].questionnaire = questionnaire(String(body.questionnaireId), null, { changeNumber, linkNumber: 2, entry: source.entry, images: source.images, unansweredStandardKinds: source.unansweredStandardKinds, lastChangeKind: 'linked' })
      return reply({ linkNumber: 2, changeNumber }, 201)
    }
    m = /^\/api\/questionnaires\/([^/]+)\/history$/.exec(path)
    if (m && get) {
      const e = linked(m[1]!)
      if (e === undefined) return problem(409, 'questionnaire-unlinked')
      if (e !== query.get('encounterId') || visits[e].patientId !== query.get('patientId')) return problem(409, 'questionnaire-context-mismatch')
      return reply(server.histories[m[1]!] ?? history(at[e].questionnaire!))
    }
    m = /^\/api\/questionnaires\/([^/]+)\/images\/([^/]+)\/content$/.exec(path)
    if (m && get) {
      const e = linked(m[1]!)
      if (e === undefined) return problem(409, 'questionnaire-unlinked')
      if (e !== query.get('encounterId') || visits[e].patientId !== query.get('patientId')) return problem(409, 'questionnaire-context-mismatch')
      return imageBody(m[2]!)
    }
    m = /^\/api\/questionnaires\/([^/]+)\/images$/.exec(path)
    if (m && method === 'POST') {
      const q = locked(m[1]!, query.get('patientId'), query.get('encounterId'), query.get('expectedChangeNumber'))
      if (q instanceof Response) return q
      const imageId = `img-new-${++sequence}`
      const changeNumber = next(q, { images: [...(q.images as Json[]), image(imageId, { kind: query.get('kind'), attachedAt: jst('10:06') })], lastChangeKind: 'image_attached', lastChangedAt: jst('10:06') })
      return reply({ imageId, changeNumber, width: 1240, height: 1754, mediaType: 'image/png' }, 201)
    }
    m = /^\/api\/questionnaires\/([^/]+)\/(entries|confirmations|unlink|image-transfers|images\/([^/]+)\/removal)$/.exec(path)
    if (m && method === 'POST') {
      const q = locked(m[1]!, body.patientId, body.encounterId, body.expectedChangeNumber)
      if (q instanceof Response) return q
      const e = linked(m[1]!)!
      if (m[2] === 'entries') {
        if ((q.confirmation as Json).state !== 'unconfirmed' && typeof body.correctionReason !== 'string') return problem(400, 'correction-reason-required')
        const answers = (body.answers as Json[]).map((a) => answer(String(a.itemId).slice('item-'.length) as Kind, (a.presence as 'yes' | undefined) ?? null, (a.text as string | undefined) ?? null))
        const versionNumber = Number((q.entry as Json | null)?.versionNumber ?? 0) + 1
        const changeNumber = next(q, { entry: entry(answers, { versionNumber, enteredAt: jst('10:05'), freeText: body.freeText ?? null }), unansweredStandardKinds: unansweredOf(answers), lastChangeKind: 'entry_saved', lastChangedAt: jst('10:05') })
        return reply({ versionNumber, changeNumber }, 201)
      }
      if (m[2] === 'confirmations') {
        q.confirmation = confirmation('confirmed', Number(q.changeNumber), ((q.entry as Json | null)?.answers as Json[] | undefined) ?? [])
        return reply({ confirmedThroughChangeNumber: q.changeNumber, changeNumber: q.changeNumber }, 201)
      }
      if (m[2] === 'unlink') {
        at[e].questionnaire = null
        at[e].unlinked = [...at[e].unlinked, { questionnaireId: q.questionnaireId, unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: body.reason }]
        return reply({ changeNumber: Number(q.changeNumber) + 1 }, 201)
      }
      if (m[2] === 'image-transfers') {
        const imageId = `img-new-${++sequence}`
        const changeNumber = next(q, { images: [...(q.images as Json[]), image(imageId, { transferredFromAnotherQuestionnaire: true })], lastChangeKind: 'image_transferred', lastChangedAt: jst('10:10') })
        return reply({ imageId, changeNumber, width: 1240, height: 1754, mediaType: 'image/png' }, 201)
      }
      const removed = m[3]
      const wrong = body.reasonKind === 'wrong_patient' ? 1 : 0
      return reply({
        changeNumber: next(q, {
          images: (q.images as Json[]).filter((i) => i.imageId !== removed), removedImageCount: Number(q.removedImageCount) + 1, misfiledImageCount: Number(q.misfiledImageCount) + wrong,
          lastChangeKind: 'image_removed', lastChangedAt: jst('10:08'),
        }),
      }, 201)
    }
    return problem(404, 'not-found')
  }

  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const call: Call = {
      method: (init?.method ?? 'GET').toUpperCase(), path: url.pathname, query: url.searchParams, headers: new Headers(init?.headers),
      body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}, raw: init?.body,
    }
    server.calls.push(call)
    return (await server.first(call)) ?? (await respond(call))!
  }))
  return server
}

export const callsTo = (server: Server, method: string, path: RegExp) => server.calls.filter((c) => c.method === method && path.test(c.path))
/** 読みの後の最初の1回だけ、決めた答えを返す。 */
export function once(server: Server, method: string, path: RegExp, make: (call: Call) => Response | Promise<Response>): void {
  const before = server.first
  let used = false
  server.first = (call) => {
    if (used || call.method !== method || !path.test(call.path)) return before(call)
    used = true
    return make(call)
  }
}

/** 応答を止めて、後から届ける。要求を取り消しても（AbortController）応答は届く：画面が印で捨てることを確かめるため。 */
export function holder() {
  const pending: { call: Call; resolve: (r: Response) => void; reject: (e: unknown) => void }[] = []
  const settle = async (run: () => void) => {
    await act(async () => {
      run()
      await new Promise((r) => setTimeout(r, 0))
    })
    await act(async () => new Promise((r) => setTimeout(r, 0)))
  }
  return {
    pending,
    hold: (call: Call) => new Promise<Response>((resolve, reject) => pending.push({ call, resolve, reject })),
    deliver: (index: number, make: (call: Call) => Response) => settle(() => {
      const [held] = pending.splice(index, 1)
      if (held !== undefined) held.resolve(make(held.call))
    }),
    fail: () => settle(() => pending.splice(0).forEach((held) => held.reject(new TypeError('offline')))),
  }
}

// ---- blob: の URL（jsdom にない） ----

const blobs = new Map<string, number>()
export const revoked = new Set<string>()
const imageIdOf = (src: string): string => {
  const size = blobs.get(src)
  for (const [id, s] of sizeOfImage) if (s === size) return id
  return `不明（${src}）`
}
/** いま画面にある <img> が指す画像のID。API の URL を直に書いたもの・解放した URL は、そのまま「不明」や「解放済み」で返す。 */
export const shownImages = (): string[] =>
  [...document.querySelectorAll('img')].map((i) => {
    const src = i.getAttribute('src') ?? ''
    return revoked.has(src) ? `解放済み（${imageIdOf(src)}）` : imageIdOf(src)
  })
export const urlsOfImage = (imageId: string): string[] => [...blobs].filter(([, size]) => size === sizeOf(imageId)).map(([url]) => url)

beforeEach(() => {
  blobs.clear()
  revoked.clear()
  Object.assign(URL, {
    createObjectURL: (blob: Blob) => {
      const url = `blob:http://localhost/${blobs.size + 1}`
      blobs.set(url, blob.size)
      return url
    },
    revokeObjectURL: (url: string) => void revoked.add(url),
  })
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ---- 画面の操作 ----

const base = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'allergy.record.view', 'questionnaire.import.view']
const session = (userId: string, me: typeof clerk, role: string, permissions: readonly string[]): Session =>
  // staffId は、いまの Session（auth/session.ts）にない。17.6 の「あなたが入力しました」は staffId の一致で決めるので、応答に足す必要がある（PR の本文に書いた）。
  ({ userId, displayName: me.displayName, staffId: me.staffId, roles: [role], permissions, idleTimeoutSeconds: 3600, environment: null }) as Session
export const asClerk = session('dev-clerk', clerk, 'clerk', [...base, 'questionnaire.import'])
export const asNurse = session('dev-nurse', nurse, 'nurse', [...base, 'questionnaire.import'])
export const asDoctor = session('dev-doctor', doctor, 'physician', [...base, 'questionnaire.import', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'])
/**
 * 管理栄養士：問診を読むだけの職員。権限は PermissionTable の管理栄養士の列から写した（書き込みの questionnaire.import も、受付一覧と受付の読みの
 * appointment.manage.view もない）。画面Q へは栄養指導の一覧（NW1）から入る（questionnaireDietitian）。
 */
export const asDietitian = session('dev-dietitian', { staffId: 't-1', displayName: '架空 栄養士' }, 'dietitian', [
  'patient.basic.read', 'record.history.read', 'record.history.read.view', 'record.nutrition.write', 'record.nutrition.write.view', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view',
  'allergy.record.food', 'allergy.record.food.view', 'disease.read.view', 'questionnaire.import.view',
])

export const show = (who: Session) => render(<Workspace session={who} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
export const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))

/** 保存していない入力があるときの確かめ（UI-3-8）が出ていれば、捨てて移る。 */
function passLeaveDialog(): void {
  const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
  if (discard !== null) fireEvent.click(discard)
}
/** 受付一覧で行を選び、選んだ行の操作を押す。理由を選ぶ窓が出たら「その他」で開く。 */
export async function openFromReception(e: EncounterKey, action: '問診を開く' | '診察画面を開く' | '患者を開く'): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
  passLeaveDialog()
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(visits[e].time) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: action }))
  passLeaveDialog()
}
export async function chooseReason(): Promise<void> {
  const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
  fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
}
/** 画面Q（問診）を開く。見出しの行で対象の患者を確かめる（17.13）。 */
export async function openQuestionnaire(e: EncounterKey): Promise<void> {
  await openFromReception(e, '問診を開く')
  await screen.findByRole('heading', { name: new RegExp(`^問診\\s*対象：患者ID ${visits[e].number}`) })
}
/** 診察画面（X）を開き、参照の面の問診のまとまりを返す。 */
export async function openExam(e: EncounterKey): Promise<HTMLElement> {
  await openFromReception(e, '診察画面を開く')
  await screen.findByRole('heading', { name: new RegExp(`^診察\\s*対象：患者ID ${visits[e].number}`) })
  return screen.findByRole('region', { name: '問診（患者の申告）' })
}

export const strip = () => screen.getByRole('region', { name: '見比べる患者' })
export const state = () => screen.getByRole('region', { name: '確認の状態' })
export const group = (name: string) => within(screen.getByRole('group', { name }))
export const checked = (name: string): string[] =>
  group(name).getAllByRole('radio').filter((r) => (r as HTMLInputElement).checked).map((r) => (r as HTMLInputElement).labels?.[0]?.textContent?.trim() ?? r.getAttribute('aria-label') ?? '?')
export const disabled = (e: HTMLElement) => (e as HTMLButtonElement | HTMLInputElement).disabled
/** 窓の外の（操作の帯の）ボタン。窓の実行のボタンと同じ名前のため。 */
export const footButton = (name: string): HTMLButtonElement => {
  const found = screen.getAllByRole('button', { name, hidden: true }).filter((b) => b.closest('[role="dialog"]') === null)
  if (found.length !== 1) throw new Error(`窓の外の［${name}］が ${found.length} 個`)
  return found[0] as HTMLButtonElement
}
export const save = () => fireEvent.click(footButton('書き写しを保存する'))

/**
 * 画像の選びで n 枚目を画像の枠に出し、読み込み終えるまで（jsdom は画像を読み込まないので load を起こす）。
 * 見出しは問診の読みより先に出てよいので、n 枚目の選びのボタンか、n 枚目の画像そのものが出るまで待ってから選ぶ（待たないと、選ばないまま画像を待って落ちる）。
 */
export async function look(n: number, within_: HTMLElement = document.body): Promise<void> {
  const name = new RegExp(`${n}枚目`)
  const pick = () => {
    const pickers = within(within_).queryByRole('group', { name: '画像の選び' })
    return pickers === null ? null : within(pickers).queryByRole('button', { name })
  }
  await waitFor(() => expect(pick() ?? within(within_).queryByRole('img', { name }), `${n}枚目の選びも画像も出ない`).not.toBeNull())
  const button = pick()
  if (button !== null && button.getAttribute('aria-pressed') !== 'true') fireEvent.click(button)
  fireEvent.load(await within(within_).findByRole('img', { name }))
  await act(async () => {})
}
/** 確認済みにする窓を開く（見出しは問診の読みより先に出るので、読み終えて押せるようになるまで待つ）。 */
export async function openConfirm(): Promise<HTMLElement> {
  await waitFor(() => expect(footButton('確認済みにする').disabled).toBe(false))
  fireEvent.click(footButton('確認済みにする'))
  return screen.findByRole('dialog', { name: '問診を確認済みにする' })
}
export const ack = (dialog: HTMLElement) => within(dialog).getByRole('checkbox', { name: '画像の氏名・生年月日が、上の患者と合っていることを確かめた' }) as HTMLInputElement
export const run = (dialog: HTMLElement, name: string) => within(dialog).getByRole('button', { name }) as HTMLButtonElement

/** 面の文字のうち、label から次の項目の見出しまで（行の作り（div・dl・表）によらずに、その項目の値だけを読む）。 */
export function segment(area: HTMLElement, label: string): string {
  const text = area.textContent ?? ''
  const from = text.indexOf(label)
  if (from < 0) throw new Error(`「${label}」がない：${text}`)
  const rest = text.slice(from + label.length)
  const ends = ['アレルギー（申告）', '服用中の薬（申告）', '主訴（申告）', '症状が始まった時期（申告）', '前の確認', '画像'].map((l) => rest.indexOf(l)).filter((i) => i >= 0)
  return rest.slice(0, ends.length === 0 ? undefined : Math.min(...ends))
}

/** 60秒ごとの読み直しを1回起こす（前もって useFakeTimers({ shouldAdvanceTime: true }) にしておく）。 */
export async function passMinute(): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(61_000)
  })
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ。ほかの試験が読み込んだときは足さない） ----

if (expect.getState().testPath?.endsWith('testkit.test.tsx') === true)
  describe('試験の部品：偽のサーバーが、患者・受付・変更の番号のずれを断る', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      const json = (await r.json()) as Json
      return { status: r.status, type: json.type, json }
    }
    const mismatch = { status: 409, type: 'urn:zero:problem:questionnaire-context-mismatch' }

    it('問診の読みは、受付と患者の組が違えば 409。合っていれば、その受付の患者の問診だけを返す', async () => {
      serve({ 'e-1': questionnaire('q-1', penicillin) })
      expect(await call('GET', '/api/encounters/e-1/questionnaire?patientId=p-2')).toMatchObject(mismatch)
      expect((await call('GET', '/api/encounters/e-1/questionnaire?patientId=p-1')).json).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', questionnaire: { questionnaireId: 'q-1' } })
      expect((await call('GET', '/api/encounters/e-2/questionnaire?patientId=p-2')).json).toMatchObject({ patientId: 'p-2', questionnaire: null })
    })

    it('書き込みは、別の患者・別の受付・古い変更の番号を断り、何も変えない。正しい組だけが確認済みにする', async () => {
      const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
      const right = { requestId: 'r-1', patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: 3 }
      const path = '/api/questionnaires/q-1/confirmations'
      expect(await call('POST', path, { ...right, patientId: 'p-2' })).toMatchObject(mismatch)
      expect(await call('POST', path, { ...right, encounterId: 'e-3' })).toMatchObject(mismatch)
      expect(await call('POST', path, { ...right, expectedChangeNumber: 2 })).toMatchObject({ status: 409, type: 'urn:zero:problem:questionnaire-changed' })
      expect(server.at['e-1'].questionnaire).toMatchObject({ confirmation: { state: 'unconfirmed' } })
      expect((await call('POST', path, right)).status).toBe(201)
      expect(server.at['e-1'].questionnaire).toMatchObject({ confirmation: { state: 'confirmed' } })
    })

    it('最初の添付の口は、別の患者・違う中身の同じ requestId・既に問診のある受付を断り、何も変えない。同じ送信には同じ組を返す', async () => {
      const server = serve({ 'e-2': questionnaire('q-2', penicillin) })
      const file = new File([new Uint8Array(10)], 'scan.png', { type: 'image/png' })
      const send = async (e: EncounterKey, patientId: string, requestId: string, raw = file, kind = 'questionnaire') => {
        const r = await fetch(`/api/encounters/${e}/questionnaires/images?${String(new URLSearchParams({ patientId, kind, requestId }))}`, { method: 'POST', body: raw })
        return { status: r.status, json: (await r.json()) as Json }
      }
      const reused = { status: 409, json: { type: 'urn:zero:problem:request-id-reused' } }
      expect(await send('e-1', 'p-2', 'r-1')).toMatchObject({ status: 409, json: { type: mismatch.type } })
      expect(server.at['e-1'].questionnaire).toBeNull()
      const made = await send('e-1', 'p-1', 'r-1')
      expect(made).toMatchObject({ status: 201, json: { changeNumber: 2 } })
      expect(await send('e-1', 'p-1', 'r-1')).toEqual({ status: 200, json: made.json })
      expect(await send('e-1', 'p-1', 'r-1', new File([new Uint8Array(11)], 'scan.png', { type: 'image/png' }))).toMatchObject(reused)
      expect(await send('e-1', 'p-1', 'r-1', file, 'brought_document')).toMatchObject(reused)
      expect(await send('e-2', 'p-2', 'r-2')).toMatchObject({ status: 409, json: { type: 'urn:zero:problem:encounter-has-questionnaire', questionnaireId: 'q-2' } })
      expect(server.at['e-1'].questionnaire).toMatchObject({ questionnaireId: made.json.questionnaireId, changeNumber: 2, images: [{ imageId: made.json.imageId }] })
      expect(server.at['e-2'].questionnaire).toEqual(questionnaire('q-2', penicillin))
    })
  })

if (expect.getState().testPath?.endsWith('testkit.test.tsx') === true)
  describe('試験の部品：look は、見出しが先に出て読みが遅れても、選びのボタンが出るのを待ってから選ぶ', () => {
    it('問診の読みが、見出しの後に遅れて届いても、2枚目を出して見た扱いにする', async () => {
      const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a'), image('img-b')] }) })
      const held = holder()
      server.first = (c) => (c.path === '/api/encounters/e-1/questionnaire' ? held.hold(c) : undefined)
      show(asClerk)
      await openQuestionnaire('e-1')
      await waitFor(() => expect(held.pending).toHaveLength(1))
      const looking = look(2)
      await new Promise((r) => setTimeout(r, 300))
      expect(shownImages()).toEqual([])
      await held.deliver(0, (c) => server.answer(c) as Response)
      await looking
      expect(shownImages()).toEqual(['img-b'])
    })
  })
