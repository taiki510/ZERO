p = 'web/src/records/ExamScreen.tsx'
s = open(p, encoding='utf-8').read()


def rep(a, b, n=1):
    global s
    assert s.count(a) == n, (s.count(a), a[:80])
    s = s.replace(a, b)


rep('''  /** O欄に引用した値（サーバーの写し）。 */
  quotations: readonly Quotation[]
}

function draftOf''', '''  /** O欄に引用した値（サーバーの写し）。 */
  quotations: readonly Quotation[]
  /** この画面で開いた回の印。保存しても、画面の文を新しい記録に保存し直しても変わらず、開き直す・別の下書きに替わると変わる（#1173）。 */
  opened: symbol
}

function draftOf''')
rep('''    quotations: mine.quotations,
  }
}''', '''    quotations: mine.quotations,
    opened: Symbol('draft'),
  }
}''')
rep("savedReason: '', rewriteOf: null, quotations: [] }\n", "savedReason: '', rewriteOf: null, quotations: [], opened: Symbol('draft') }\n")
rep('''  const [discardOpen, setDiscardOpen] = useState<{ sending: boolean; error: string | null } | null>(null)
''', '''  /** target は窓を開いたときの下書き。送る前に、今の下書きと同じかを照らす（HZ-187）。 */
  const [discardOpen, setDiscardOpen] = useState<{ target: Draft; sending: boolean; error: string | null } | null>(null)
''')
rep('''  const unknownDiscard = useRef<Draft | null>(null)
''', '''  const unknownDiscard = useRef<Draft | null>(null)
  /** 別の画面で片付いていたために、最後に別のものへ替えた下書きと、そのときの知らせ（破棄の窓を閉じるときにもう一度書く）。 */
  const replacedDraft = useRef<{ opened: symbol; text: string } | null>(null)
''')
rep('''    async (problem: Problem, what: string): Promise<void> => {
      if (problem.type === 'record-context-mismatch') {''', '''    async (problem: Problem, what: string): Promise<void> => {
      /** 開いている下書きは別の画面で片付いていた：知らせて、読み直した下書き（なければ空）に替える。 */
      const replaceDraft = async (text: string): Promise<void> => {
        setMessage(text)
        if (draftRef.current !== null) replacedDraft.current = { opened: draftRef.current.opened, text }
        const r = await loadAll()
        if (r !== null && encounter !== null) takeDraft(r.myDrafts[0], encounter.acceptedAt)
      }
      if (problem.type === 'record-context-mismatch') {''')
tail = '''        const r = await loadAll()
        if (r !== null && encounter !== null) takeDraft(r.myDrafts[0], encounter.acceptedAt)
        return
'''
for t in ['この下書きは破棄されています（別の画面で破棄した可能性があります）。', 'この記録は取消されています（別の画面で取消した可能性があります）。', 'この記録は、既に確定されています（別の画面で確定した可能性があります）。']:
    rep(f"        setMessage('{t}')\n" + tail, f"        await replaceDraft('{t}')\n        return\n")
rep('''          // 画面の文を、新しい記録の下書きとして保存し直す（破棄した記録には書かない）。
''', '''          // 画面が消えた後（ロックなど）は作らない：応答が遅れている間に、同じ端末で別の医師がログインしていることがある。
          if (!alive.current) return null
          // 画面の文を、新しい記録の下書きとして保存し直す（破棄した記録には書かない）。
''')
rep('''{ ...blankDraft(d.clinicalAt), outside: d.outside }''', '''{ ...blankDraft(d.clinicalAt), outside: d.outside, opened: d.opened }''')
rep('''    const d = draftRef.current
    if (d === null || d.recordId === null) return
    // 保存の途中なら終わるのを待ち、その revision をカードの値として使う（16.6）。
    while (saving.current !== null) await saving.current
    const card = draftRef.current ?? d
    if (card.recordId === null) return
    // 前の知らせを残すと、「破棄しました」（前の下書き）と「破棄できませんでした」（この下書き）が並ぶ（確定・訂正の操作と同じく先に消す）
    setMessage(null)
    setFinalizedNotice(null)
    setDiscardOpen({ sending: true, error: null })
''', '''    if (discardOpen === null) return
    const target = discardOpen.target
    // 保存を待つ間から、［やめる］と二度押しを受けない（待った後に破棄を送るため）
    setDiscardOpen({ target, sending: true, error: null })
    // 保存の途中なら終わるのを待ち、その revision をカードの値として使う（16.6）。
    while (saving.current !== null) await saving.current
    // 前の知らせを残すと、「破棄しました」（前の下書き）と「破棄できませんでした」（この下書き）が並ぶ（確定・訂正の操作と同じく先に消す）
    setFinalizedNotice(null)
    const card = draftRef.current
    // 破棄するのは、窓を開いたときの下書きだけ。窓を開いてから・保存を待つ間に替わっていたら、何も送らずに知らせる（HZ-187）。
    if (card === null || card.opened !== target.opened || card.recordId === null) {
      setDiscardOpen(null)
      if (card?.opened === target.opened) {
        // 前の破棄がサーバーでは終わっていて、画面の文を新しい記録に保存し直せなかった
        setMessage('この下書きは既に破棄されています。画面の文は、まだ保存できていません。残すときは［下書きを保存する］を押してください。')
        return
      }
      const why = replacedDraft.current?.opened === target.opened ? replacedDraft.current.text : '［下書きを破棄する］を押した後に、下書きが別のものに替わりました。'
      setMessage(`${why}今の操作では何も破棄していません。${card !== null && card.recordId !== null ? '今は別の下書きを開いています。内容を確かめてください。' : ''}`)
      return
    }
    setMessage(null)
''')
rep("setDiscardOpen({ sending: false, error: '破棄の理由", "setDiscardOpen({ target, sending: false, error: '破棄の理由")
rep('onClick={() => setDiscardOpen({ sending: false, error: null })}', 'onClick={() => setDiscardOpen({ target: draft, sending: false, error: null })}')
rep('''            `${encounterLine}　${isCorrection ? `訂正の下書き（第${draft.versionNumber}版）` : draft.rewriteOf !== null ? '書き直しの下書き' : '下書き'}${draft.lastDraftedAt !== null ? `　最後に保存 ${formatTime(draft.lastDraftedAt)}` : ''}`,
''', '''            `${encounterLine}　${discardShown.versionNumber > 1 ? `訂正の下書き（第${discardShown.versionNumber}版）` : discardShown.rewriteOf !== null ? '書き直しの下書き' : '下書き'}${discardShown.lastDraftedAt !== null ? `　最後に保存 ${formatTime(discardShown.lastDraftedAt)}` : ''}`,
''')
rep('''            ...(isCorrection ? [`元の確定した版（第${draft.versionNumber - 1}版）はそのまま残ります。`] : []),
          ]}
          reasonLabel="破棄の理由*"''', '''            ...(discardShown.versionNumber > 1 ? [`元の確定した版（第${discardShown.versionNumber - 1}版）はそのまま残ります。`] : []),
          ]}
          reasonLabel="破棄の理由*"''')
rep("      {discardOpen !== null && (\n", "      {discardOpen !== null && discardShown !== null && (\n")
open(p, 'w', encoding='utf-8').write(s)
