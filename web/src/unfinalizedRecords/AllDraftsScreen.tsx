// 全職員の記録の下書き（RD2。docs/specs/unfinalized-records.md 12.4。見本 design/mocks/rd-all.html・rd-all-names.html。#1599）。
// 管理者が、誰の書きかけがどれだけ残っているかを見る。見るだけで、行は選べず、開く操作もない（片付けられるのは書いた人だけ）。
// 患者の氏名を出すかは、職種から推し量らず応答の patientIdentityWithheld で決める。利用者IDはいつも出す（同じ氏名の職員を取り違えて頼まない）。
import { useRef, useState } from 'react'
import { clinicToday } from '../patients/insurance/text'
import { useList } from '../prescriptions/useList'
import { formatServiceDate } from '../reception/format'
import { formatDateTime, formatPatientNumber, ListArea, Mark, Notice, PatientNumber, SelectField, StateLabel, Table, type Column } from '../ui'
import { fetchAllDrafts, type AnyDraftRow } from './api'
import { DraftState, LastSaved, PatientBirth, PatientName } from './cells'
import { clinicalAtColumn, serviceDateColumn, typeColumn } from './columns'
import styles from './drafts.module.css'
import { DraftsFrame } from './DraftsFrame'
import { authorText, cannotFinalizeText, emptyListText, typeText } from './text'

const all = { staffId: '', label: '' }

/** canWriteOwn：自分の記録も書く職員か（自分の分は［記録の下書き］から開ける）。 */
export function AllDraftsScreen({ canWriteOwn }: { canWriteOwn: boolean }) {
  const { data, busy, failure, load } = useList(fetchAllDrafts)
  const [author, setAuthor] = useState(all)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const list = data?.value ?? null
  const items = list?.items ?? []
  const shown = author.staffId === '' ? items : items.filter((r) => r.author.staffId === author.staffId)
  const today = clinicToday()
  const withheld = list?.patientIdentityWithheld !== false

  // 選択肢は読んだ行から作る（口は呼び直さない）。同じ氏名の2人は、利用者IDで別の選択肢になる
  const authors = new Map<string, { label: string; count: number }>()
  for (const r of items) authors.set(r.author.staffId, { label: authorText(r.author), count: (authors.get(r.author.staffId)?.count ?? 0) + 1 })
  // 読み直しで選んだ人の行がなくなっても「すべて」に戻さない（ほかの人の行を、その人の分と読ませない）
  if (author.staffId !== '' && !authors.has(author.staffId)) authors.set(author.staffId, { label: author.label, count: 0 })

  const stuck = items.filter((r) => !r.authorCanFinalize)
  const stuckCorrections = stuck.filter((r) => r.versionNumber > 1).length

  const columns: Column<AnyDraftRow>[] = [
    {
      key: 'author',
      header: '書いた人（利用者ID）',
      cell: (r) => (
        <>
          <span className={styles.name}>{r.author.displayName}</span>
          <span className={`${styles.row2} ${styles.mono}`}>{r.author.userId}</span>
          {!r.authorCanFinalize && (
            <>
              <Mark kind="caution">今は確定できない</Mark> <span className={styles.inline}>{r.author.usageStatus === 'active' ? cannotFinalizeText(r) : <StateLabel kind="plain">{cannotFinalizeText(r)}</StateLabel>}</span>
            </>
          )}
        </>
      ),
    },
    clinicalAtColumn(),
    serviceDateColumn(today),
    { key: 'number', header: '患者ID', noWrap: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
    // 氏名を伏せたときは列そのものを出さない（空の列を「患者がいない」と読ませない）
    ...(withheld
      ? []
      : ([
          { key: 'name', header: '氏名（カナ）', cell: (r) => <PatientName patient={r.patient} /> },
          { key: 'birth', header: '生年月日・性別', noWrap: true, cell: (r) => <PatientBirth patient={r.patient} /> },
        ] satisfies Column<AnyDraftRow>[])),
    typeColumn(),
    ...(withheld
      ? ([
          { key: 'state', header: '状態', cell: (r) => <DraftState row={r} /> },
          { key: 'saved', header: '最後に保存', noWrap: true, cell: (r) => <LastSaved at={r.lastDraftedAt} /> },
        ] satisfies Column<AnyDraftRow>[])
      : ([
          {
            key: 'state',
            header: '状態・最後に保存',
            cell: (r) => (
              <DraftState row={r}>
                <span className={`${styles.row2} ${styles.nowrap}`}>{formatDateTime(r.lastDraftedAt)} 保存</span>
              </DraftState>
            ),
          },
        ] satisfies Column<AnyDraftRow>[])),
  ]
  const noneOfAuthor = `${author.label}の記録の下書きは${list?.truncated === true ? `（出している ${items.length}件の中では）` : ''}ありません（絞り込み中）。`
  return (
    <DraftsFrame
      title="全職員の記録の下書き"
      titleId="all-drafts-title"
      titleRef={titleRef}
      data={data}
      busy={busy}
      failure={failure}
      onReread={() => void load()}
      lead="確定も破棄もしていない記録です。片付けられるのは書いた人だけなので、患者ID・診療の日時・種類を伝えて頼んでください。"
      after={`${withheld ? '患者の氏名は、あなたの職種では見られないため、患者IDだけを出しています。' : ''}${canWriteOwn ? 'あなたの分は［記録の下書き］から開けます。' : ''}`}
      moreText={`書いた人ごとの件数も、この ${items.length}件の中の数です。`}
    >
      {(body) => (
        <ListArea className={withheld ? styles.body : `${styles.body} ${styles.manyColumns}`} focusRequest={0} tabStop="全職員の記録の下書きの一覧">
          {body}
          {stuck.length > 0 && (
            <Notice kind="warning">
              <p>
                書いた人が今は確定できない下書きが {stuck.length}件あります。これを片付けるために、利用の停止を解いたり、職種を付け直したりしないでください（ほかの人が、その人の名前で確定するおそれがあります）。そのまま残しておいてください。
              </p>
              {stuckCorrections > 0 && (
                <p>このうち {stuckCorrections}件は、確定した記録の訂正の途中です。今も訂正の前の版が読まれています。患者ID・診療の日時・種類を、診療をしている医師に伝えてください。</p>
              )}
            </Notice>
          )}
          {list !== null && (items.length > 0 || author.staffId !== '') && (
            <div className={styles.filter}>
              <SelectField
                label="書いた人"
                labelBeside
                value={author.staffId}
                onChange={(e) => {
                  const staffId = e.target.value
                  const picked = authors.get(staffId)
                  setAuthor(picked === undefined ? all : { staffId, label: picked.label })
                }}
              >
                <option value="">すべて</option>
                {[...authors].map(([staffId, a]) => (
                  <option key={staffId} value={staffId}>
                    {`${a.label}${a.count}件`}
                  </option>
                ))}
              </SelectField>
            </div>
          )}
          {list !== null && (
            <Table
              caption="全職員の記録の下書き（診療の日時の古い順）"
              captionHidden
              columns={columns}
              rows={shown}
              rowKey={(r) => r.recordId}
              rowLabel={(r) => `書いた人 ${authorText(r.author)}　患者ID ${formatPatientNumber(r.patientNumber)}　受付の日 ${formatServiceDate(r.serviceDate)}　${typeText(r.recordType)}`}
              emptyText={author.staffId === '' ? emptyListText : noneOfAuthor}
            />
          )}
        </ListArea>
      )}
    </DraftsFrame>
  )
}
