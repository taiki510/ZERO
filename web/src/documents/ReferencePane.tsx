// 文書を書く画面の左の面：前回の計画（写す）・差し込む値・病名と処方・見比べる内容（docs/specs/documents.md 20.4・20.5・26.7）。
import { useEffect, useRef, useState } from 'react'
import { Button, formatDate, formatTime, Notice, SelectField, Tabs, type TabItem } from '../ui'
import type { Candidate, CopySource, DocumentField } from './api'
import { hasContent, inputOrigin } from './draftInput'
import { isLocked, type DraftSession, type FieldCandidateList, type SessionState } from './draftSession'
import { ContentTable, FieldContent } from './DocumentContentView'
import styles from './documents.module.css'
import { amount, candidateOrigin, copyRefusal, currentValueText, isCopyable, isValueKind, refusedReason, resultName, sourceAmount, sourceDate, unitLabel } from './text'
import { focusField, insertable, refTabOf, type RefTab } from './writeView'

type Props = { session: DraftSession; s: SessionState; tab: RefTab; onTab: (tab: RefTab) => void; onOpenResult: (reportId: string | null) => void }

export function ReferencePane({ session, s, tab, onTab, onOpenResult }: Props) {
  const fields = s.draft?.fields ?? []
  const previous = s.copySources.kind === 'ready' ? s.copySources.value[0] : undefined
  const tabs: TabItem[] = []
  if (s.blocked?.kind === 'finalized')
    tabs.push({
      id: 'finalized',
      label: '確定した内容',
      panel: (
        <div className={styles.pane}>
          {s.blocked.version === null ? null : (
            <>
              <p>
                <b>確定されている内容</b>　第{s.blocked.version.versionNumber}版　確定 {s.blocked.version.finalizedByName ?? '（氏名を読めません）'}（{formatTime(s.blocked.version.finalizedAt)}）
              </p>
              <ContentTable content={s.blocked.version} />
            </>
          )}
        </div>
      ),
    })
  if (s.conflict !== null && s.conflict.theirs.kind !== 'idle') tabs.push({ id: 'stored', label: '保存されている内容', panel: <Stored session={session} s={s} /> })
  if (fields.some(isCopyable)) tabs.push({ id: 'previous', label: previous === undefined ? '前回の計画' : `前回の計画（${formatDate(previous.entryDate ?? '').slice(5)}）`, panel: <Previous session={session} s={s} /> })
  const candidateTab = (id: RefTab, label: string) => {
    const own = fields.filter((f) => insertable(f) && refTabOf(f) === id)
    if (own.length > 0) tabs.push({ id, label, panel: <Values session={session} s={s} fields={own} onOpenResult={onOpenResult} /> })
  }
  candidateTab('values', '差し込む値')
  candidateTab('lists', '病名・処方')
  if (tabs.length === 0) return <p className={styles.pane}>この文書に、写す元や差し込む値はありません。</p>
  const selected = tabs.find((t) => t.id === tab) ?? tabs[0]!
  return <Tabs label="参照の面" tabs={tabs} selectedId={selected.id} onSelect={(id) => onTab(id as RefTab)} idBase="document-ref" fill />
}

/** 重なり：別の画面で保存されている内容。自分の入力を捨てる操作は、押したばかりの［下書きを保存する］から離れたここに置く（20.5）。 */
function Stored({ session, s }: { session: DraftSession; s: SessionState }) {
  const theirs = s.conflict?.theirs
  if (theirs === undefined || theirs.kind === 'idle' || theirs.kind === 'loading') return <p role="status">保存されている内容を読み込んでいます…</p>
  if (theirs.kind === 'failed')
    return (
      <Notice kind="error">
        保存されている内容を読み込めませんでした。 <Button onClick={() => void session.compare()}>もう一度読み込む</Button>
      </Notice>
    )
  const { mine } = theirs.value
  return (
    <div className={styles.pane}>
      <p>
        <b>保存されている内容</b>
        {mine === null ? '' : `　最後の保存 ${formatTime(mine.lastSavedAt)}`}
      </p>
      <p>右の欄は、この画面で打った入力です。残したい文は、替える前に控えてください。</p>
      {mine !== null && mine.kind === 'correction' && <p className={styles.contentText}>訂正の理由：{mine.correctionReason ?? '（空）'}</p>}
      {mine !== null && <ContentTable content={mine} />}
      <div className={styles.bottom}>
        <Button onClick={session.takeTheirs}>保存されている内容に替える</Button>
        <span className={styles.sub}>右の欄の、保存していない入力は消えます。</span>
      </div>
    </div>
  )
}

function Previous({ session, s }: { session: DraftSession; s: SessionState }) {
  const [versionId, setVersionId] = useState<string | null>(null)
  const [picked, setPicked] = useState<readonly string[]>([])
  const [asking, setAsking] = useState(false)
  // 確かめを出す・やめると、押したボタンが入れ替わって消える。次に押すものへ移す（UI-7-6）
  const next = useRef<'cancel' | 'copy' | null>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const copyRef = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    const at = next.current
    next.current = null
    if (at !== null) (at === 'cancel' ? cancelRef : copyRef).current?.focus()
  }, [asking])
  const all = s.copySources
  if (all.kind === 'idle' || all.kind === 'loading') return <p role="status">前回の計画を読み込んでいます…</p>
  if (all.kind === 'failed')
    return (
      <Notice kind="error">
        前回の計画を読み込めませんでした。ないとは限りません。 <Reread session={session} load={session.loadCopySources} />
      </Notice>
    )
  const source: CopySource | undefined = all.value.find((v) => v.versionId === versionId) ?? all.value[0]
  if (source === undefined) return <p>写せる療養計画書はありません。</p>
  const own = s.draft?.fields ?? []
  const target = (f: DocumentField) => own.find((x) => x.fieldKey === f.fieldKey && isCopyable(x))
  /** 前回は写せる欄だったが、様式が直されて写せない理由（HZ-584）。前回と同じ場所に、理由を付けて読むだけで出す。 */
  const refusal = (f: DocumentField) => {
    const now = isCopyable(f) ? own.find((x) => x.fieldKey === f.fieldKey) : undefined
    return now === undefined ? null : copyRefusal(f, now)
  }
  const copyable = source.fields.filter((f) => target(f) !== undefined && isCopyable(f) && refusal(f) === null)
  const listed = source.fields.filter((f) => copyable.includes(f) || refusal(f) !== null)
  const filled = (key: string) => {
    const f = own.find((x) => x.fieldKey === key)
    return f !== undefined && s.input.fields[key] !== undefined && hasContent(f, s.input.fields[key])
  }
  const keys = copyable.filter((f) => picked.includes(f.fieldKey)).map((f) => f.fieldKey)
  const lost = copyable.filter((f) => keys.includes(f.fieldKey) && filled(f.fieldKey))
  const off = isLocked(s) || s.copying || s.conflict !== null
  const run = () => {
    setAsking(false)
    setPicked([])
    // 押したボタンは写した後に押せなくなる。フォーカスは、写した最初の欄へ移す（20.14）
    void session.copy(source, keys)
  }
  return (
    <div className={styles.pane}>
      {all.value.length > 1 && (
        <SelectField
          label="写す元の計画"
          value={source.versionId}
          onChange={(e) => {
            setVersionId(e.target.value)
            setPicked([])
            setAsking(false)
          }}
        >
          {all.value.map((v) => (
            <option key={v.versionId} value={v.versionId}>
              {v.entryDate === null ? '記入日なし' : formatDate(v.entryDate)}　第{v.versionNumber}版　確定 {formatTime(v.finalizedAt)}
            </option>
          ))}
        </SelectField>
      )}
      <p>
        <b>前回の療養計画書</b>　記入日 {source.entryDate === null ? '（空）' : formatDate(source.entryDate)}　第{source.versionNumber}版{source.finalizedByName === null ? '' : `　確定 ${source.finalizedByName}`}
      </p>
      {listed.map((f) => (
        <div key={f.fieldKey} className={styles.prev}>
          {refusal(f) !== null ? (
            <span />
          ) : (
            <input
              type="checkbox"
              aria-label={`${f.label}を写す`}
              checked={picked.includes(f.fieldKey)}
              disabled={off}
              onChange={(e) => {
                setAsking(false)
                setPicked(e.target.checked ? [...picked, f.fieldKey] : picked.filter((k) => k !== f.fieldKey))
              }}
            />
          )}
          <div>
            <h3>{f.label}</h3>
            <FieldContent content={source} f={f} />
            {refusal(f) !== null && (
              <p>
                <b>写せません。</b>
                {refusal(f)}
              </p>
            )}
            {refusal(f) === null && filled(f.fieldKey) && <p className={styles.sub}>今回の欄に文があります。写すと置き換わります。</p>}
          </div>
        </div>
      ))}
      <h3 className={styles.group}>写せない欄（今回確かめて入れる）</h3>
      {source.fields
        .filter((f) => !listed.includes(f))
        .map((f) => (
          <div key={f.fieldKey} className={styles.prev}>
            <span />
            <div>
              <h3>{f.label}</h3>
              <FieldContent content={source} f={f} />
            </div>
          </div>
        ))}
      <div className={styles.bottom}>
        {s.copyNote !== null && (
          <div className={styles.copyNote} tabIndex={-1} data-focus="copy-note">
            <Notice kind="warning">{s.copyNote}</Notice>
          </div>
        )}
        {asking && lost.length > 0 ? (
          <>
            <span>次の欄の今の文は消えます：{lost.map((f) => f.label).join('、')}</span>
            <Button
              ref={cancelRef}
              onClick={() => {
                next.current = 'copy'
                setAsking(false)
              }}
            >
              やめる
            </Button>
            <Button disabled={off} onClick={run}>
              置き換えて写す
            </Button>
          </>
        ) : (
          <>
            <Button
              ref={copyRef}
              disabled={off || keys.length === 0}
              busy={s.copying}
              busyText="写しています…"
              onClick={() => {
                if (lost.length === 0) return run()
                next.current = 'cancel'
                setAsking(true)
              }}
            >
              {`選んだ欄を写す（${keys.length}）`}
            </Button>
            <span className={styles.sub}>写した後に、今回の計画として直してください。</span>
          </>
        )}
      </div>
    </div>
  )
}

/** 左の面の［読み直す］。押すと消えるので、選んでいるタブへ移してから読む。 */
const Reread = ({ session, load }: { session: DraftSession; load: () => Promise<void> }) => (
  <Button
    onClick={() => {
      session.focusTo('tab')
      void load()
    }}
  >
    読み直す
  </Button>
)

function Values({ session, s, fields, onOpenResult }: { session: DraftSession; s: SessionState; fields: readonly DocumentField[]; onOpenResult: (reportId: string | null) => void }) {
  const c = s.candidates
  if (c.kind === 'idle' || c.kind === 'loading') return <p role="status">差し込む値を読み込んでいます…</p>
  if (c.kind === 'failed')
    return (
      <Notice kind="error">
        予診・検査結果を読み込めませんでした。ないとは限りません。 <Reread session={session} load={session.loadCandidates} />
      </Notice>
    )
  return (
    <div className={styles.pane}>
      <p className={styles.sub}>この患者の値だけを、新しい順に並べています（{s.candidatesAt === null ? '' : formatTime(s.candidatesAt)} 時点）。 <Reread session={session} load={session.loadCandidates} /></p>
      {fields.map((f) => (
        <FieldCandidateView key={f.fieldKey} f={f} list={c.value[f.fieldKey]} session={session} s={s} onOpenResult={onOpenResult} />
      ))}
    </div>
  )
}

function FieldCandidateView({ f, list, session, s, onOpenResult }: { f: DocumentField; list: FieldCandidateList | undefined; session: DraftSession; s: SessionState; onOpenResult: (reportId: string | null) => void }) {
  const wait = s.waits[f.fieldKey]
  const off = isLocked(s) || s.conflict !== null || wait !== undefined
  const input = s.input.fields[f.fieldKey]
  const now = !isValueKind(f.kind) || input === undefined || input.value.trim() === '' || wait?.blank === true ? null : amount(input.value, f.kind === 'blood_pressure' ? input.value2 : null, f.unitText)
  const origin = now === null || input === undefined ? 'empty' : inputOrigin(f, input)
  // 手で直した値は、もう差し込んだ値でない。その候補には、元の値へ戻すための［差し込む］を出す（20.5。見本 do-values.html）
  const kept = isValueKind(f.kind) && origin !== 'inserted' ? [] : [f.source, ...f.sources]
  const inserted = (c: Candidate) => wait?.blank !== true && kept.some((x) => x?.sourceId === c.sourceId && x.source2Id === c.source2Id)
  return (
    <section className={styles.cand}>
      <h3 tabIndex={-1} data-focus={`candidates:${f.fieldKey}`}>
        {f.label}
        {f.unitText === null ? '' : `（${unitLabel(f.unitText)}）`}
        {now !== null && origin !== 'empty' && <span className={styles.sub}>{currentValueText(now, origin)}</span>}
      </h3>
      {list === undefined || list.items.length === 0 ? <p>この患者の{f.label}の記録はありません。</p> : null}
      {list?.items.map((c) => (
        <div key={`${c.sourceId}:${c.source2Id ?? ''}`} className={styles.candRow}>
          <div>
            <b>{sourceAmount(c)}</b>　{sourceDate(c)}
          </div>
          {inserted(c) ? (
            <span className={styles.tag}>差し込み済み</span>
          ) : c.insertable ? (
            <Button
              disabled={off}
              aria-label={`差し込む：${f.label} ${sourceAmount(c)} ${sourceDate(c)}`}
              onClick={() => {
                focusField(f.fieldKey)
                void session.change({ fieldKey: f.fieldKey, add: { sourceKind: c.sourceKind, sourceId: c.sourceId, source2Id: c.source2Id }, remove: null })
              }}
            >
              差し込む
            </Button>
          ) : c.reason === 'unreviewed' ? (
            <Button aria-label={`結果を開いて確かめる：${resultName(f.label, c)}`} onClick={() => onOpenResult(c.reportId)}>
              結果を開いて確かめる
            </Button>
          ) : null}
          <div className={styles.origin}>
            {candidateOrigin(c)}
            {!c.insertable && !inserted(c) && <div>{refusedReason(c)}</div>}
          </div>
        </div>
      ))}
      {list !== undefined && list.nextBefore !== null && (
        <div className={styles.line}>
          <span>ほかに前の値があります</span>
          <Button variant="quiet" busy={list.more === 'loading'} busyText="読み込んでいます…" onClick={() => void session.loadOlder(f.fieldKey)}>
            この欄の前の値も見る
          </Button>
        </div>
      )}
      {list?.more === 'failed' && <Notice kind="error">前の値を読み込めませんでした。ないとは限りません。</Notice>}
    </section>
  )
}
