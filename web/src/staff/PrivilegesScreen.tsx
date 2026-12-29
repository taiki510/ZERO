// 管理者権限の一覧（SM5。docs/specs/staff-administration.md 20.10。見本 design/mocks/sm-privileges.html）。読み物の型。
// できることの名前は、応答の operationName をそのまま出す（画面に対応表を持つと、サーバーが作る CSV と食い違う）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatTime, Notice, Panel } from '../ui'
import { getPrivileges, saveCsv, type Privilege } from './api'
import { Notices, UsageLabel } from './parts'
import styles from './staff.module.css'
import { forbiddenText, operatorName } from './text'
import { useAttempt, useFlash } from './use'

export function PrivilegesScreen() {
  const attempt = useAttempt()
  const flash = useFlash()
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const [read, setRead] = useState<{ asOf: string; privileges: readonly Privilege[] } | null>(null)
  const [failed, setFailed] = useState(false)
  const [saving, setSaving] = useState(false)
  const generation = useRef(0)
  const load = useCallback(() => {
    const mine = ++generation.current
    return attempt(getPrivileges).then((got) => {
      if (got.kind === 'gone' || mine !== generation.current) return
      setFailed(got.kind !== 'ok')
      if (got.kind === 'ok') setRead(got.value)
    })
  }, [attempt])
  useEffect(() => {
    void load()
  }, [load])

  async function save(from: Element) {
    if (saving) return
    setSaving(true)
    flash.clear()
    const got = await attempt(async () => ({ ok: true, status: 200, value: await saveCsv('/api/admin/privileges/export') }))
    if (got.kind === 'gone') return
    setSaving(false)
    if (got.kind === 'ok' && got.value) flash.show({ kind: 'done', body: `管理者権限の一覧を保存しました（${formatTime(new Date())}）。`, from })
    else flash.show({ kind: 'error', body: got.kind === 'forbidden' ? forbiddenText : 'CSVを保存できませんでした。もう一度［CSVで保存する］を押してください。', from })
  }

  return (
    <div className={styles.screen}>
      <div className={styles.head}>
        <h1 className={styles.title} ref={heading} tabIndex={-1}>
          管理者権限の一覧
        </h1>
        <span className={styles.spacer} />
        {read !== null && <span className={styles.sub}>{formatTime(read.asOf)} 時点の内容</span>}
        <Button
          onClick={() => {
            flash.clear()
            void load()
          }}
        >
          一覧を読み直す
        </Button>
        <Button onClick={(e) => void save(e.currentTarget)} busy={saving} busyText="保存しています…">
          CSVで保存する
        </Button>
      </div>
      <Notices flash={flash} selfApproval={false}>
        {failed && <Notice kind="error">管理者権限の一覧を読み込めませんでした。［一覧を読み直す］を押してください。{read !== null && `下は ${formatTime(read.asOf)} に読んだ内容です。`}</Notice>}
      </Notices>
      <div className={styles.scroll}>
        <div className={styles.panels}>
          <Panel title="できることと、できる人" variant="card">
            <div className={styles.gap}>
              <p>管理者だけができることと、できる人です。{operatorName}（サーバーを扱う人）は、この一覧の外です。</p>
              {read === null && !failed && <p>管理者権限の一覧を読み込んでいます…</p>}
              {read !== null && (
                <table className={`${styles.table} ${styles.privileges}`}>
                  <thead>
                    <tr>
                      <th scope="col">できること</th>
                      <th scope="col">できる人（氏名・利用者ID）</th>
                      <th scope="col">利用</th>
                    </tr>
                  </thead>
                  <tbody>
                    {read.privileges.map((p) =>
                      p.holders.length === 0 ? (
                        <tr key={p.operation}>
                          <th scope="row">{p.operationName}</th>
                          <td colSpan={2}>いません</td>
                        </tr>
                      ) : (
                        p.holders.map((h, i) => (
                          <tr key={`${p.operation}-${h.staffId}`}>
                            {i === 0 && (
                              <th scope="rowgroup" rowSpan={p.holders.length}>
                                {p.operationName}
                              </th>
                            )}
                            <td>
                              {h.displayName} <span className={`${styles.mono} ${styles.breakAll}`}>{h.userId}</span>
                            </td>
                            <td>
                              <UsageLabel status={h.usageStatus} />
                            </td>
                          </tr>
                        ))
                      ),
                    )}
                  </tbody>
                </table>
              )}
            </div>
          </Panel>
        </div>
      </div>
    </div>
  )
}
