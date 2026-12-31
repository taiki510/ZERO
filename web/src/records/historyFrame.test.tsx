// #1415 の PR B（過去の記録 H を器に載せ替える）の、実装者の試験。受入テスト（historyFrame.acceptance.test.tsx）にない組だけを置く：
// 読み直しの失敗の知らせの置き場、予診の訂正・取消の知らせの出し入れ、版の一覧を閉じた後のフォーカス。架空の患者・職員だけを使う。
// 送った所でも知らせが見えるか・打っている欄が動かないかは、通し試験 web/e2e/history-notice.e2e.ts で測る。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { parsePatientId } from '../patients/patientId'
import { Workspace } from '../shell/Workspace'
import * as addenda from './addendumTestkit.test'
import * as pre from './preinterviewEditKit.test'
import * as app from './recordPrintKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const isHistory = (path: string) => path.startsWith('/api/record-history/')
const pane = () => screen.getByRole('region', { name: '絞り込みの欄と記録の一覧' })
const list = () => screen.getByRole('list', { name: /診療の日時の新しい順/ })

describe('#1415：一覧の時点・当てている条件に関わる知らせは、送る区画の外（固定の側）に出る（UI-4-7・UI-6-10）', () => {
  it('読み直しに失敗した知らせ（下の一覧がいつ時点か）と［もう一度読み直す］。一覧は区画の中に残る', async () => {
    const { server } = await addenda.openHistory({ originals: [addenda.original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え')] })
    server.intercept = (c) => (isHistory(c.url) ? addenda.json({}, 500) : undefined)
    await addenda.press(addenda.button(addenda.originalCard('r-1'), '追記する'))
    const notice = await screen.findByText(/過去の記録を読み直せませんでした。下の一覧は .+ 時点のものです。/)
    expect(pane().contains(notice)).toBe(false)
    expect(pane().contains(screen.getByRole('button', { name: 'もう一度読み直す' }))).toBe(false)
    expect(notice.compareDocumentPosition(pane()) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0)
    expect(pane().contains(list())).toBe(true)
  })
})

describe('#1415 受入条件14（予診の訂正・取消の知らせ。受入テストにない組）', () => {
  it('知らせが出る・次の操作で消える・別の知らせに替わる間も、書きかけの追記の欄が作り直されず、入力とカーソルの位置が残る', async () => {
    pre.clockAt('2026-12-17T10:12:00')
    const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
    const kit = pre.servePreinterviews([pre.preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' }, { by: doctor, profession: 'physician' })], { me: doctor })
    const text = { objective: '', assessment: '', plan: '', quotationCount: 0, quotationSourceChanged: false }
    const at = { author: doctor, clinicalAt: '2026-12-10T01:00:00Z' }
    const record = {
      ...text, ...at, patientId: 'p-1', recordId: 'r-1', versionId: 'r-1-v1', versionNumber: 1, encounterId: 'e-9', recordType: 'physician_soap', profession: 'physician', status: 'finalized', subjective: '架空の訴え',
      finalizedAt: '2026-12-10T01:10:00Z', finalizedBy: doctor, voiding: null, rewriteOf: null, voidedAddendumCount: 0,
      addenda: [{ ...text, ...at, recordId: 'a-9', status: 'draft', writtenByMe: true, versionId: null, versionNumber: 1, attemptNumber: 1, revision: 1, finalizedAt: null, finalizedBy: null, addendumOfVersionNumber: 1, subjective: '保存した内容', correctionReason: null, voiding: null }],
    }
    // 予診の台帳の応答に、書きかけの追記がある記録を足す。読み直しは、gate が開くまで届かない
    let gate: Promise<void> = Promise.resolve()
    const withRecord = async (answer: Response) => {
      await gate
      return pre.reply({ ...((await answer.json()) as Record<string, unknown>), records: [record] })
    }
    kit.server.first = (c) => {
      const answer = kit.respond(c)
      return answer !== undefined && isHistory(c.path) ? withRecord(answer) : answer
    }
    const hold = () => {
      let open: () => void = () => undefined
      gate = new Promise<void>((resolve) => (open = resolve))
      return () => open()
    }
    render(<Workspace session={pre.physicianA} patient={{ patientId: parsePatientId('p-1')!, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await pre.openH()

    const field = addenda.field('a-9', 'S')
    addenda.type(field, '保存していない電話の内容')
    field.setSelectionRange(3, 5)
    const same = (when: string) => {
      expect(addenda.field('a-9', 'S'), `${when}：書きかけの欄が作り直された`).toBe(field)
      expect(field.isConnected, when).toBe(true)
      expect([field.value, field.selectionStart, field.selectionEnd], when).toEqual(['保存していない電話の内容', 3, 5])
    }
    const noticeOutside = (pattern: RegExp) => expect(pane().contains(screen.getByText(pattern)), '知らせが、送る区画の中にある').toBe(false)

    let open = hold()
    const correction = await pre.openCorrection('pi-a')
    pre.type(pre.field(correction, '体重'), '58.4')
    pre.type(pre.reasonBox(correction), '打ち間違い')
    pre.press(correction, pre.submitName.correction)
    await screen.findByText('予診を読み直しています…')
    same('訂正の後の読み直しを待つ間')
    open()
    await pre.expectSays('予診を訂正しました（')
    same('訂正の知らせが出た後')
    noticeOutside(/予診を訂正しました（/)

    open = hold()
    const voiding = await pre.openVoid('pi-a')
    pre.type(pre.reasonBox(voiding), '別の患者の予診だった')
    pre.press(voiding, pre.submitName.void)
    await screen.findByText('予診を読み直しています…')
    expect(pre.screenSays('予診を訂正しました（')).toBe(false)
    same('訂正の知らせが消えた後')
    open()
    await pre.expectSays('予診を取消しました（')
    same('取消の知らせが出た後')
    expect(pre.findCard('pi-a')).toBeNull()
  })
})

describe('#1415・UI-7-6：版の一覧を［閉じる］で閉じると、フォーカスが開いたボタンに戻る（body に落ちない）', () => {
  it.each([
    ['医師の記録', {}],
    ['栄養指導の記録', { recordType: 'nutrition_guidance' }],
  ] as const)('%s', async (_, over) => {
    app.start([app.record('r-1', { ...over, versions: [app.version('前の版'), app.version('今の版', { reason: '架空の理由' })] })])
    await app.openHistory(app.p1)
    const opener = app.versionsButton('r-1')!
    opener.focus()
    fireEvent.click(opener)
    const panel = await screen.findByRole('region', { name: /^版の一覧/ })
    expect(opener.getAttribute('aria-expanded')).toBe('true')
    const close = await within(panel).findByRole('button', { name: /閉じる/ })
    close.focus()
    fireEvent.click(close)
    await waitFor(() => expect(screen.queryByRole('region', { name: /^版の一覧/ })).toBeNull())
    expect(document.activeElement).toBe(app.versionsButton('r-1'))
  })
})
