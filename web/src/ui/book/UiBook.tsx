// 部品の見本帳（#664）：web/src/ui/ の部品を、すべての状態で並べる。開発の環境でだけ開ける（web/ui-book.html）。
// 見た目の決まりは docs/specs/visual-design.md、見本は design/mocks/visual/parts.html。値・氏名はすべて架空。
// 「フォーカス」の行は、撮影で見られるように、フォーカスの見た目だけを付けたもの（実際のフォーカスは Tab で移すと同じ形で出る）。
import { useState } from 'react'
import { Button } from '../Button'
import { Candidates, type CandidatesStatus } from '../Candidates'
import { Dialog, DialogActions, DialogBody, DialogCannot, DialogCompare, DialogContext, DialogPatient } from '../Dialog'
import { formatDate, formatDateOf, formatDateTime, formatDateWithWeekday, formatNumber, formatQuantity, formatTime } from '../format'
import { Notice } from '../Notice'
import { Panel } from '../Panel'
import { PatientNumber } from '../PatientNumber'
import { ScreenHead, ScreenSub } from '../ScreenHead'
import { Mark, StateLabel } from '../StateLabel'
import { Table, type Column } from '../Table'
import { Tabs } from '../Tabs'
import { SelectField, TextArea, TextField } from '../TextField'
import { UnpickedNotice } from '../UnpickedNotice'
import { ZeroLook } from '../ZeroLook'
import styles from './UiBook.module.css'

type Visit = { id: string; time: string; name: string; status: string; age: number; voided?: boolean }

const visits: readonly Visit[] = [
  { id: 'v1', time: '10:34', name: '架空 五月', status: '予診済み', age: 52 },
  { id: 'v2', time: '09:55', name: '架空 春子', status: '診察終了', age: 68 },
  { id: 'v3', time: '09:31', name: '架空 三郎', status: '取消', age: 7, voided: true },
]

const visitColumns: readonly Column<Visit>[] = [
  { key: 'time', header: '受付', cell: (v) => v.time, numeric: true },
  { key: 'name', header: '氏名', cell: (v) => v.name },
  { key: 'age', header: '年齢', cell: (v) => `満${v.age}歳`, numeric: true },
  { key: 'status', header: '状態', cell: (v) => (v.voided === true ? <StateLabel kind="voided" /> : <StateLabel kind="plain">{v.status}</StateLabel>) },
]

type Drug = { code: string; name: string; strength: string; unit: string }

const drugs: readonly Drug[] = [
  { code: 'ZX0001', name: '架空薬A錠', strength: '250 mg', unit: '錠' },
  { code: 'ZX0002', name: '架空薬A錠', strength: '500 mg', unit: '錠' },
  { code: 'ZX0031', name: '架空降圧薬Y錠', strength: '5 mg', unit: '錠' },
]

const drugItem = (d: Drug) => `${d.name}　${d.strength}／${d.unit}　内服　${d.code}`

/** 書式の例（日本時間。端末の時間帯に関わらず同じ文字になる）。 */
const sampleInstant = '2026-12-12T00:55:00Z'

export function UiBook() {
  const [rowKey, setRowKey] = useState<string | null>('v2')
  const [opened, setOpened] = useState<string | null>(null)
  const [tab, setTab] = useState('rx')
  const [query, setQuery] = useState('')
  const [picked, setPicked] = useState<Drug | null>(null)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [ack, setAck] = useState(false)
  const matched = drugs.filter((d) => query.trim().length >= 2 && (d.name.includes(query.trim()) || d.code.includes(query.trim().toUpperCase())))
  const candidateStatus: CandidatesStatus = query.trim().length >= 2 ? 'ready' : 'idle'

  return (
    <ZeroLook>
      <div className={styles.book}>
        <header className={styles.head}>
          <h1 className={styles.title}>部品の見本帳（開発用）</h1>
          <p className={styles.note}>web/src/ui/ の部品を、状態ごとに並べたもの（#664）。値・氏名はすべて架空。見た目の決まり：docs/specs/visual-design.md</p>
        </header>

        <div className={styles.grid}>
          <section aria-labelledby="book-screen-head" className={styles.section}>
            <h2 id="book-screen-head" className={styles.sectionTitle}>
              画面の見出しの行（6節の VD-6-3）
            </h2>
            <ScreenHead id="book-head-sample" title="受付の状態の名前の設定" actions={<Button>読み直す</Button>}>
              <ScreenSub>今の値：第2版</ScreenSub>
            </ScreenHead>
          </section>

          <section aria-labelledby="book-button" className={styles.section}>
            <h2 id="book-button" className={styles.sectionTitle}>
              ボタン（5.1節）
            </h2>
            <div className={styles.row}>
              <Button variant="primary">下書きを保存する</Button>
              <span className={styles.caption}>主な操作（1画面に1つ）</span>
            </div>
            <div className={styles.row}>
              <Button>薬を足す</Button>
              <Button variant="quiet">O欄に引用</Button>
              <span className={styles.caption}>通常・控えめ</span>
            </div>
            <div className={styles.row}>
              <Button variant="heavy">内容を確かめて確定する</Button>
              <span className={styles.caption}>重い操作（塗らない・太い枠）</span>
            </div>
            <div className={styles.row}>
              <Button className={styles.demoFocus}>薬を足す</Button>
              <Button variant="primary" className={styles.demoFocus}>
                下書きを保存する
              </Button>
              <span className={styles.caption}>フォーカス</span>
            </div>
            <div className={styles.row}>
              <Button variant="heavy" disabled disabledReason="理由を入れると押せます">
                取消にする
              </Button>
            </div>
            <div className={styles.row}>
              <Button variant="heavy" busy busyText="確定しています…">
                確定する
              </Button>
              <span className={styles.caption}>送信中（UI-5-6）</span>
            </div>
          </section>

          <section aria-labelledby="book-field" className={styles.section}>
            <h2 id="book-field" className={styles.sectionTitle}>
              入力欄（5.2節）
            </h2>
            <div className={styles.stack}>
              <TextField label="患者ID" numeric defaultValue="0000101" hint="7桁の数字" />
              <TextField label="体重" numeric unit="kg" defaultValue="58.4" className={styles.demoFocus} />
              <TextField label="日数" numeric unit="日分" defaultValue="２８日" error="日数は半角の数字で入れてください（例：28）。" />
              <TextField label="登録した職員" defaultValue="架空 事務子" readOnly hint="書き換えられない欄" />
              <TextField label="理由（押せない欄）" defaultValue="" disabled hint="取消を選ぶと入れられます" />
              <SelectField label="診療科" defaultValue="dm">
                <option value="im">内科</option>
                <option value="dm">糖尿病内科</option>
              </SelectField>
              <TextArea label="S（主観）" rows={3} defaultValue={'口渇なし。\n夜間の低血糖の症状なし。'} />
            </div>
          </section>

          <section aria-labelledby="book-state" className={styles.section}>
            <h2 id="book-state" className={styles.sectionTitle}>
              状態のラベルと印（5.3節・5.4節）
            </h2>
            <div className={styles.row}>
              <StateLabel kind="draft" />
              <StateLabel kind="confirmed" />
              <StateLabel kind="corrected">訂正あり（第2版）</StateLabel>
              <StateLabel kind="superseded">訂正済み（第2版に置き換え）</StateLabel>
              <StateLabel kind="voided" />
              <StateLabel kind="unconfirmed" />
              <StateLabel kind="acknowledged" />
            </div>
            <div className={styles.row}>
              <StateLabel kind="proxy">代行入力・未確定（入力：架空 看子、指示：架空 一郎 医師）</StateLabel>
            </div>
            <div className={styles.row}>
              <StateLabel kind="verbal">口頭指示・未追認（指示：架空 一郎 医師、実施：架空 看子）</StateLabel>
            </div>
            <div className={styles.row}>
              <StateLabel kind="plain">受付済み</StateLabel>
              <StateLabel kind="plain">予診済み</StateLabel>
              <StateLabel kind="plain">診察中</StateLabel>
              <StateLabel kind="plain">会計待ち</StateLabel>
            </div>
            <p className={styles.caption}>帯2の印の並び（同姓同名 → アレルギー → 同一人物の疑い。VD-5-5）：</p>
            <div className={styles.row}>
              <Mark kind="identity">同じ読みの患者あり</Mark>
              <Mark kind="allergy">アレルギー：あり（薬 1件）</Mark>
              <Mark kind="identity">同一人物の疑いあり</Mark>
            </div>
            <div className={styles.row}>
              <Mark kind="caution">アレルギー：未確認</Mark>
              <Mark kind="neutral">アレルギー：なし（確認済み）</Mark>
            </div>
            <div className={styles.row}>
              <Mark kind="caution">選び直しが要る：販売中止</Mark>
              <Mark kind="neutral">本日の検査あり</Mark>
            </div>
            <p className={styles.caption}>受付一覧の行の資格確認（5.4節。「確認済み」だけ枠なしの控えめな文字。#819）：</p>
            <div className={styles.row}>
              <Mark kind="caution">資格確認：確認できなかった</Mark>
              <Mark kind="neutral">資格確認：一部未確認</Mark>
              <Mark kind="neutral">資格確認：未記録</Mark>
              <Mark kind="muted">資格確認：確認済み</Mark>
            </div>
          </section>

          <section aria-labelledby="book-notice" className={styles.section}>
            <h2 id="book-notice" className={styles.sectionTitle}>
              知らせ（5.8節）
            </h2>
            <Notice kind="error">保存できませんでした。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください。</Notice>
            <Notice kind="warning">保存していない入力があります。</Notice>
            <Notice kind="done">保存しました（10:12）。</Notice>
            <Notice kind="info">まだ診察を始めていません（予診済み）。［診察を始める］で記録を書けます。</Notice>
          </section>

          <section aria-labelledby="book-table" className={styles.section}>
            <h2 id="book-table" className={styles.sectionTitle}>
              表（5.5節）
            </h2>
            <Table
              caption="本日の受付"
              columns={visitColumns}
              rows={visits}
              rowKey={(v) => v.id}
              rowLabel={(v) => `${v.time} ${v.name}`}
              emptyText="本日の受付はありません（絞り込み：すべて）"
              selectedKey={rowKey}
              isVoided={(v) => v.voided === true}
              onSelect={(v) => setRowKey(v.id)}
              onOpen={(v) => setOpened(v.name)}
            />
            <p className={styles.caption}>↑↓ で行を移り、Space で選び、Enter で開く。{opened !== null && `開いた行：${opened}`}</p>
            <Table
              caption="まとまりの見出しの行があるとき"
              columns={visitColumns}
              rows={visits}
              rowKey={(v) => v.id}
              rowLabel={(v) => `${v.time} ${v.name}`}
              emptyText=""
              groupOf={(v) => (v === visits[0] ? '先のまとまり（1件）' : `そのほか（${visits.length - 1}件）`)}
            />
            <Table caption="空のとき" columns={visitColumns} rows={[]} rowKey={(v) => v.id} rowLabel={(v) => v.name} emptyText="本日の受付はありません（絞り込み：診察待ち）" />
          </section>

          <section aria-labelledby="book-tabs" className={styles.section}>
            <h2 id="book-tabs" className={styles.sectionTitle}>
              タブ（5.6節）
            </h2>
            <Tabs
              label="指示の面"
              selectedId={tab}
              onSelect={setTab}
              tabs={[
                { id: 'rx', label: '処方（下書き 2）', panel: <p>選んでいるタブは、下の太い線・太字・白い地で示す。←→ で移る。</p> },
                { id: 'lab', label: '検査の指示（0）', panel: <p>検査の指示はありません。</p> },
                { id: 'doc', label: '文書', panel: <p>文書はまだ作れません。</p> },
              ]}
            />
          </section>

          <section aria-labelledby="book-candidates" className={styles.section}>
            <h2 id="book-candidates" className={styles.sectionTitle}>
              候補の一覧（5.2節・5.5節）
            </h2>
            <div className={styles.stack}>
              <Candidates
                label="薬"
                hint="名前かコードで、2文字以上で探します（例：架空、ZX00）"
                value={query}
                onChange={setQuery}
                status={candidateStatus}
                items={matched}
                itemKey={(d) => d.code}
                renderItem={drugItem}
                onPick={(d) => {
                  setPicked(d)
                  setQuery('')
                }}
                emptyText={`該当する薬はありません（「${query.trim()}」で探しました。今の一覧：ZERO架空マスタ 2026.12.1）`}
                loadingText="薬の候補を読み込んでいます…"
                failedText="薬の候補を読み込めませんでした。もう一度入れてください。"
              />
              <p className={styles.caption}>選んだ薬：{picked === null ? 'まだ選んでいません' : drugItem(picked)}</p>
              <Candidates label="薬（読み込み中）" value="架空" onChange={() => undefined} status="loading" items={[]} itemKey={(d: Drug) => d.code} renderItem={drugItem} onPick={() => undefined} emptyText="" loadingText="薬の候補を読み込んでいます…" failedText="" />
              <Candidates label="薬（読み込めなかった）" value="架空" onChange={() => undefined} status="failed" items={[]} itemKey={(d: Drug) => d.code} renderItem={drugItem} onPick={() => undefined} emptyText="" loadingText="" failedText="薬の候補を読み込めませんでした。もう一度入れてください。" />
              <Candidates label="薬（候補がない）" value="該当なし" onChange={() => undefined} status="ready" items={[]} itemKey={(d: Drug) => d.code} renderItem={drugItem} onPick={() => undefined} emptyText="該当する薬はありません（「該当なし」で探しました）" loadingText="" failedText="" />
              <Candidates label="薬（候補あり）" value="架空薬" onChange={() => undefined} status="ready" items={drugs} itemKey={(d: Drug) => d.code} renderItem={drugItem} onPick={() => undefined} emptyText="" loadingText="" failedText="" />
              <p className={styles.caption}>候補から選んでいない文字の印（打って探して選ぶ欄の下に置く。候補が出ている間は、候補の一覧の下。#1475）：選んでいる値があるとき・まだないとき・読むだけのとき</p>
              <UnpickedNotice id="book-unpicked-1" text="候補から選んでいません。今の薬は「架空経口血糖降下薬X錠 50」のままです。" action="元の薬に戻す" disabled={false} onAction={() => undefined} />
              <UnpickedNotice id="book-unpicked-2" text="候補から選んでいません。この行の薬はまだ空です。" action="打った文字を消す" disabled={false} onAction={() => undefined} />
              <UnpickedNotice id="book-unpicked-3" text="薬の欄が空です。今の薬は「架空経口血糖降下薬X錠 50」のままです。" action="元の薬に戻す" disabled onAction={() => undefined} />
            </div>
          </section>

          <section aria-labelledby="book-panel" className={styles.section}>
            <h2 id="book-panel" className={styles.sectionTitle}>
              区切りの枠（5.6節・6節）
            </h2>
            <div className={styles.stack}>
              <Panel title="予診（本日 10:03）" level={3} actions={<Button variant="quiet">O欄に引用</Button>}>
                <p>面：白い地・細い枠。入力欄・ボタン・表はこの上に置く。</p>
              </Panel>
              <Panel title="記録（医師）" level={3} draft actions={<Button variant="quiet">下書きを捨てる</Button>}>
                <p>下書きの面：破線の枠と下書きの地。「下書き」の文字を見出しの横に出す。</p>
              </Panel>
              <Panel title="アレルギー" level={3} variant="today">
                <p>今日に関わるカード：2px の濃い枠。</p>
              </Panel>
              <Panel title="基本情報" level={3} variant="card">
                <p>カード：見出しは 18px。</p>
              </Panel>
            </div>
          </section>

          <section aria-labelledby="book-format" className={styles.section}>
            <h2 id="book-format" className={styles.sectionTitle}>
              日時と数の書式（UI-8-5・UI-8-7）
            </h2>
            <table className={styles.formatTable}>
              <tbody>
                <tr>
                  <th scope="row">日時（日本時間）</th>
                  <td className={styles.mono}>{formatDateTime(sampleInstant)}</td>
                </tr>
                <tr>
                  <th scope="row">時刻</th>
                  <td className={styles.mono}>{formatTime(sampleInstant)}</td>
                </tr>
                <tr>
                  <th scope="row">時点の日付</th>
                  <td className={styles.mono}>{formatDateOf(sampleInstant)}</td>
                </tr>
                <tr>
                  <th scope="row">曜日つき（予約）</th>
                  <td className={styles.mono}>{formatDateWithWeekday(sampleInstant)}</td>
                </tr>
                <tr>
                  <th scope="row">日付だけの値</th>
                  <td className={styles.mono}>{formatDate('1958-03-14')}</td>
                </tr>
                <tr>
                  <th scope="row">数（.5・5.0）</th>
                  <td className={styles.mono}>
                    {formatNumber('.5')}　{formatNumber('5.0')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">数と単位</th>
                  <td className={styles.mono}>
                    {formatQuantity(58.4, 'kg')}　{formatQuantity('0.5', '錠')}　{formatQuantity(28, '日分')}　{formatQuantity(7.4, '%')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">患者ID</th>
                  <td>
                    <PatientNumber value="101" />
                  </td>
                </tr>
              </tbody>
            </table>
          </section>

          <section aria-labelledby="book-dialog" className={styles.section}>
            <h2 id="book-dialog" className={styles.sectionTitle}>
              確かめのダイアログ（5.9節）
            </h2>
            <p>並び：見出し → 対象の患者 → 確かめに要る行 → 1文 → 内容（ここだけスクロール）→ 見比べるための内容 → 確かめの欄 → 確定できない理由 → 操作の列。</p>
            <Button onClick={() => setDialogOpen(true)}>
              確かめのダイアログを開く
            </Button>
          </section>
        </div>

        {dialogOpen && (
          <Dialog title="処方を確定する" focusTitle onCancel={() => setDialogOpen(false)}>
            <DialogPatient name="架空 春子" nameKana="カクウ ハルコ" patientNumber={<PatientNumber value="101" />} birth="1958/03/14（満68歳）" sex="女" />
            <DialogContext>
              <span>本日 09:55 受付　糖尿病内科　担当 架空 一郎　院外処方</span>
            </DialogContext>
            <DialogContext>
              <Mark kind="allergy">アレルギー：あり（薬）／未確認（食物・その他）</Mark>
              <span className={styles.caption}>（10:42 時点）</span>
            </DialogContext>
            <p>次の処方を確定します。確定すると、この処方は書き換えられません。受付の状態は変わりません。</p>
            <DialogBody label="確定する処方">
              <Table
                caption="確定する処方"
                columns={rxColumns}
                rows={rxRows}
                rowKey={(r) => r.no}
                rowLabel={(r) => `行 ${r.no} ${r.drug}`}
                emptyText="処方の行がありません"
              />
              <DialogCompare title="この受付の他の処方（見比べるため。確定するものではありません）">
                <p>処方1　院外処方　確定（確定：架空 一郎 2026/12/12 09:58）　架空薬B錠 1錠（製剤量）1日1回 朝食後 28日分</p>
              </DialogCompare>
            </DialogBody>
            <label className={styles.ack}>
              <input type="checkbox" checked={ack} onChange={(e) => setAck(e.target.checked)} /> 行 2 の補足の量を確かめた（構造化した量と食い違っていない）
            </label>
            {!ack && <DialogCannot>確定できない理由：行 2 の補足の量を確かめていません</DialogCannot>}
            <DialogActions
              cancel={<Button onClick={() => setDialogOpen(false)}>やめる</Button>}
              action={
                <Button variant="heavy" disabled={!ack} onClick={() => setDialogOpen(false)}>
                  確定する
                </Button>
              }
            />
          </Dialog>
        )}
      </div>
    </ZeroLook>
  )
}

type RxRow = { no: string; drug: string; once: string; daily: string; usage: string; days: string }

const rxRows: readonly RxRow[] = [
  { no: '1', drug: '架空薬A錠 250（ZX0001）', once: '1錠（製剤量）', daily: '2錠（製剤量）', usage: '1日2回 朝夕食後', days: '28日分' },
  { no: '2', drug: '架空降圧薬Y錠（ZX0031）　補足：「血圧 100 未満の日は 1錠 休む」', once: '1錠（製剤量）', daily: '1錠（製剤量）', usage: '1日1回 朝食後', days: '28日分' },
]

const rxColumns: readonly Column<RxRow>[] = [
  { key: 'no', header: '行', cell: (r) => r.no, numeric: true },
  { key: 'drug', header: '薬', cell: (r) => r.drug },
  {
    key: 'once',
    header: '1回量',
    noWrap: true,
    cell: (r) => (
      <>
        <strong>{r.once}</strong>
        <span className={styles.entered}>入れた量</span>
      </>
    ),
  },
  { key: 'daily', header: '1日量', cell: (r) => r.daily, noWrap: true },
  { key: 'usage', header: '用法', cell: (r) => r.usage },
  { key: 'days', header: '日数', cell: (r) => r.days, noWrap: true },
]
