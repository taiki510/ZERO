// 受付に残っている文書の言葉（#550 の E2a。ux-designer の設計のコメント5節）。種類の符号 document は Zero.Modules.Documents の RecordKind。
import { describe, expect, it } from 'vitest'
import { remainingRecordsText } from './remainingRecords'
import { openWorkCleanup, openWorkSummary } from './revertText'

describe('#550 E2a 受付に残っている文書を「文書」と書く', () => {
  it('受付の取消の窓：「ほかの記録」でなく「文書」と書き、診察した医師に確かめてもらう', () => {
    const text = remainingRecordsText(['document'])
    expect(text).toContain('この受付には、文書が残っているため、取り消せません。')
    expect(text).toContain('文書は、診察した医師に確かめてもらってください')
  })

  it('状態を戻す窓：「その他（document）」と出さず、片付ける所を文書の面と書く', () => {
    const item = { kind: 'document', state: 'draft', count: 1 } as const
    expect(openWorkSummary([item])).toBe('文書（下書き）1件')
    expect(openWorkCleanup(item)).toBe('診察画面の文書の面（破棄）')
  })

  it('状態を戻す窓：確定した文書は、取消を置いた「文書」（左の列）を片付ける所に書く', () => {
    expect(openWorkCleanup({ kind: 'document', state: 'finalized', count: 1 })).toBe('左の列の「文書」（取消）')
  })
})
