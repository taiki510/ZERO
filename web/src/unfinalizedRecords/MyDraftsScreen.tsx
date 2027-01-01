// 記録の下書き（RD1。docs/specs/unfinalized-records.md 12.3・12.5・12.6。見本 design/mocks/rd-list.html。#1599）。
// 自分が書いて、確定も破棄もしていない記録（医師の記録・追記・栄養指導の記録）を、受付の日をまたいで出す。
// 書き込みはしない。中身を見ずに確定・破棄させないため、開くボタンだけを置く。行を画面の側から選ばない（HZ-015）。
// 患者の識別情報を返す口なので、時間ごとの自動の読み直しはしない（自動で読むのは左の列の件数だけ）。
import { useCallback, useLayoutEffect, useRef, useState } from 'react'
import { formatBirth, sexLabels } from '../patients/format'
import { useList } from '../prescriptions/useList'
import { clinicToday } from '../patients/insurance/text'
import { formatServiceDate } from '../reception/format'
import { Button, formatPatientNumber, ListArea, PatientNumber, StateLabel, Table, type Column } from '../ui'
import { fetchMyDrafts, type MyDraftRow } from './api'
import { DraftState, LastSaved, PatientBirth, PatientName } from './cells'
import { clinicalAtColumn, serviceDateColumn, typeColumn } from './columns'
import styles from './drafts.module.css'
import { DraftsFrame } from './DraftsFrame'
import { cannotOpenText, emptyListText, stateText, typeText } from './text'

/** 開いた行。版が違えば、同じ記録でも別の下書き。 */
export type DraftKey = { readonly recordId: string; readonly versionNumber: number }

type Props = {
  permissions: readonly string[]
  /** 開いた画面から戻ったとき、残っていれば選んだ形で出す行（左の列から開いたときは null）。 */
  start: DraftKey | null
  onOpen: (row: MyDraftRow) => void
  /** 読めた件数（読めなければ 'error'）。左の列の件数にもそのまま当てる（一覧と食い違わせない）。 */
  onCount: (count: number | 'error') => void
}

/** 行の鍵。版も入れる（同じ記録の次の訂正に、前の行のフォーカスと選びを引き継がない）。 */
const keyOf = (r: DraftKey) => `${r.recordId}:${r.versionNumber}`

export function MyDraftsScreen({ permissions, start, onOpen, onCount }: Props) {
  const read = useCallback(async () => {
    try {
      const r = await fetchMyDrafts()
      onCount(r.ok ? r.value.total : 'error')
      return r
    } catch (e) {
      onCount('error')
      throw e
    }
  }, [onCount])
  const { data, busy, failure, load } = useList(read)
  const rows = data?.value.items ?? []
  const [chosen, setChosen] = useState<DraftKey | null>(start)
  const selected = chosen === null ? null : (rows.find((r) => keyOf(r) === keyOf(chosen)) ?? null)
  const today = clinicToday()

  // 開いて（戻って）最初に読めたとき：開いた行が残っていれば、選んだ形でフォーカスを置く。消えていれば何も選ばず、一覧の区画に置く。次の行は選ばない。
  const titleRef = useRef<HTMLHeadingElement>(null)
  const areaRef = useRef<HTMLDivElement>(null)
  const [firstRead, setFirstRead] = useState(false)
  const [rowFocus, setRowFocus] = useState<{ key: string; n: number } | null>(null)
  if (data !== null && !firstRead) {
    setFirstRead(true)
    if (start !== null && selected !== null) setRowFocus({ key: keyOf(selected), n: 1 })
    else if (start !== null) setChosen(null)
  }
  // 読み直して、フォーカスのあった行が消えた・戻った行が残っていない：フォーカスを一覧の区画へ。職員がほかへ移っていれば動かさない
  useLayoutEffect(() => {
    if (data === null) return
    const now = document.activeElement
    if (now === null || now === document.body || (start !== null && now === titleRef.current)) areaRef.current?.focus()
  }, [data, start])

  const reasonOf = (r: MyDraftRow) => cannotOpenText(r.recordType, permissions)
  const open = (r: MyDraftRow) => {
    if (reasonOf(r) === null) onOpen(r)
  }
  const choose = (r: MyDraftRow) => setChosen({ recordId: r.recordId, versionNumber: r.versionNumber })
  const columns: Column<MyDraftRow>[] = [
    clinicalAtColumn(),
    serviceDateColumn(today),
    { key: 'number', header: '患者ID', noWrap: true, showsSelected: true, cell: (r) => <PatientNumber value={r.patient.patientNumber} /> },
    { key: 'name', header: '氏名（カナ）', cell: (r) => <PatientName patient={r.patient} /> },
    { key: 'birth', header: '生年月日・性別', noWrap: true, cell: (r) => <PatientBirth patient={r.patient} /> },
    typeColumn(),
    {
      key: 'state',
      header: '状態',
      cell: (r) => <DraftState row={r}>{reasonOf(r) !== null && <span className={`${styles.row2} ${styles.strong}`}>今の職種では開けない</span>}</DraftState>,
    },
    { key: 'saved', header: '最後に保存', noWrap: true, cell: (r) => <LastSaved at={r.lastDraftedAt} /> },
  ]
  const reason = selected === null ? null : reasonOf(selected)
  return (
    <DraftsFrame
      title="記録の下書き"
      titleId="my-drafts-title"
      titleRef={titleRef}
      data={data}
      busy={busy}
      failure={failure}
      onReread={() => void load()}
      cannotOpen={rows.filter((r) => reasonOf(r) !== null).length}
      lead="あなたが書いて、確定も破棄もしていない記録です（前の日の受付を含む）。"
      moreText="片付けると、続きが出ます。"
    >
      {(body) => (
        <>
          <ListArea className={styles.body} focusRequest={0} areaRef={areaRef}>
            {body}
            {data !== null && (
              <Table
                caption="記録の下書き（診療の日時の古い順）。↑↓ で行を選び、Enter で患者を開きます"
                captionHidden
                columns={columns}
                rows={rows}
                rowKey={keyOf}
                rowLabel={(r) => `患者ID ${formatPatientNumber(r.patient.patientNumber)}　${r.patient.name}　受付の日 ${formatServiceDate(r.serviceDate)}　${typeText(r.recordType)}　${stateText(r.versionNumber)}`}
                emptyText={emptyListText}
                selectedKey={selected === null ? null : keyOf(selected)}
                onSelect={choose}
                onRowFocus={choose}
                onOpen={open}
                focusRequest={rowFocus}
                onFocusRequestHandled={() => setRowFocus(null)}
              />
            )}
          </ListArea>
          {data !== null && rows.length > 0 && (
            <section aria-label="選んだ行の操作" className={styles.foot}>
              <div className={styles.footText}>
                {selected === null ? (
                  <span>{chosen === null ? '行を選んでいません。一覧の行を選んでください。' : '選んだ記録は一覧にありません。一覧の行を選んでください。'}</span>
                ) : (
                  <>
                    <span>
                      選んだ行：患者ID <PatientNumber value={selected.patient.patientNumber} />　<span className={styles.strong}>{selected.patient.name}</span>（{selected.patient.nameKana}）　
                      <span className={styles.nowrap}>{formatBirth(selected.patient.birthDate, selected.patient.age)}</span>　{sexLabels[selected.patient.sex]}
                    </span>
                    <span>
                      受付の日 {formatServiceDate(selected.serviceDate)}
                      {selected.serviceDate !== today && '（本日ではありません）'}　{typeText(selected.recordType)}　<StateLabel kind="draft">{stateText(selected.versionNumber)}</StateLabel>
                    </span>
                    {reason !== null && <span className={styles.strong}>{reason}</span>}
                  </>
                )}
              </div>
              <Button variant="primary" disabled={selected === null || reason !== null} onClick={() => selected !== null && open(selected)}>
                患者を開いて続きを書く
              </Button>
            </section>
          )}
        </>
      )}
    </DraftsFrame>
  )
}
