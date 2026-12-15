// #666（T6a 枠と診察画面の骨組みを器に載せ替える。リスクA）の受入テストのうち、CSS とソースの決まりを調べるもの。
// 【実装前の受入テスト】テスト担当が実装より先に、実装者とは独立に書いた。実装がないので、今は一部が失敗する。
// 画面の配置と振る舞いの受入テストは web/e2e/exam-frame.e2e.ts。
//
// 受入条件5：枠と骨組みは T4（#664）の共通部品と見た目の値で組み、色や大きさの直接の値がない。枠と骨組みの CSS は web/src/index.css から
//   部品・画面ごとのファイルへ移している（docs/specs/experience-design.md 9.2 の段1、visual-design.md 7節）。
// 申し送り（#724 の code 再確認の推奨1）：cssValues.ts の検査が、--layout- でない独自の性質に入れた var(--layout-…) を調べない抜けを塞ぐ。
// 申し送り（#724 の code の推奨4・画面の推奨2）：日時の書式を ui/format.ts に寄せる（このチケットでは、枠と診察画面とその面の分）。
//
// 【推測した点】移した後の CSS のファイルの名前は設計にないので、場所（web/src/shell/ と web/src/records/ の下に CSS があること）と、
//   index.css に枠と診察画面の骨組みの選び方（今の .workspace-*・.patient-banner*・.exam-*）が残っていないことで確かめる。
//   載せ替えで選び方の名前が変わっても、index.css に同じ役割の規則を残す形（名前だけ変える）は、画面の確認とコードのレビューで見る。
import { describe, expect, it } from 'vitest'
import { findCssValueViolations } from './cssValues'

type Fs = {
  readFileSync: (path: string, encoding: 'utf8') => string
  readdirSync: (path: string, options: { recursive: true }) => string[]
}
const fsModule = 'node:fs'
const fs = (await import(/* @vite-ignore */ fsModule)) as Fs

const cwd = (globalThis as unknown as { process: { cwd: () => string } }).process.cwd()
const srcDir = `${cwd}/src/`
const read = (path: string) => fs.readFileSync(`${srcDir}${path}`, 'utf8')
const files = fs.readdirSync(srcDir, { recursive: true }).map((p) => p.replaceAll('\\', '/'))

describe('#666 申し送り（#724 の推奨1）：独自の性質に入れた器の寸法を、見た目の値の抜け道にしない', () => {
  it('--layout- でない独自の性質に var(--layout-…) を入れ、見た目の値の性質から読む形を違反にする', () => {
    const found = findCssValueViolations('.a { --x: var(--layout-pad); padding: var(--x); }')
    expect(found.length).toBeGreaterThanOrEqual(1)
  })

  it.each([
    ['独自の性質だけ（読む側がまだない）', '.a { --x: var(--layout-pad); }'],
    ['代わりの値の中の器の寸法', '.a { --x: var(--zero-space-2, var(--layout-pad)); }'],
    ['大文字・空白を混ぜた書き方', '.a { --x: VAR( --layout-pad ); }'],
  ])('%s も違反にする', (_name, css) => {
    expect(findCssValueViolations(css).length).toBeGreaterThanOrEqual(1)
  })

  it('器の寸法の名前どうし（--layout-… に var(--layout-…)）と、配置の性質から器の寸法を読む形は、今までどおり許す', () => {
    expect(findCssValueViolations('.a { --layout-pane: var(--layout-nav); width: var(--layout-pane); grid-template-columns: var(--layout-nav) 1fr; }')).toEqual([])
  })

  it('見た目の値の名前を独自の性質に入れる形は、今までどおり許す', () => {
    expect(findCssValueViolations('.a { --x: var(--zero-space-2); padding: var(--x); }')).toEqual([])
  })
})

describe('#666 受入条件5：枠と診察画面の骨組みの CSS を index.css から移す', () => {
  const index = read('index.css')

  it.each([
    ['枠（帯1・本体・左の行き先の列）', /\.workspace-[a-z-]+/g],
    ['帯2（開いている患者）', /\.patient-banner[a-z-]*/g],
    ['診察画面の骨組み', /\.exam-(screen|header|tabs|actions|grid|pane)[a-z-]*/g],
  ])('index.css に %s の規則が残っていない', (_name, selector) => {
    expect(index.match(selector) ?? []).toEqual([])
  })

  it('枠（web/src/shell/）と診察画面（web/src/records/）の CSS が、それぞれの場所のファイルにあり、直接の値の検査を通る', () => {
    const shellCss = files.filter((p) => p.startsWith('shell/') && p.endsWith('.css'))
    const recordsCss = files.filter((p) => p.startsWith('records/') && p.endsWith('.css'))
    expect(shellCss.length, 'web/src/shell/ に枠の CSS がない').toBeGreaterThanOrEqual(1)
    expect(recordsCss.length, 'web/src/records/ に診察画面の骨組みの CSS がない').toBeGreaterThanOrEqual(1)
    const found = [...shellCss, ...recordsCss].flatMap((p) => findCssValueViolations(read(p)).map((v) => `${p}:${v.line} ${v.property}: ${v.value} … ${v.reason}`))
    expect(found).toEqual([])
  })

  it('枠と診察画面のコンポーネントは、色・大きさを style 属性に直接書かない', () => {
    const targets = ['shell/Workspace.tsx', 'shell/PatientBanner.tsx', 'records/ExamScreen.tsx', ...files.filter((p) => /^(shell|records)\/.*\.tsx$/.test(p) && !p.includes('.test.'))]
    const direct = /style=\{\{[^}]*(#[0-9a-f]{3,8}\b|\b\d+(px|rem|em)\b|rgba?\()/i
    const found = [...new Set(targets)].filter((p) => direct.test(read(p)))
    expect(found).toEqual([])
  })
})

describe('#666 申し送り（#724 の推奨4）：枠と診察画面とその面の日時の書式は ui/format.ts に寄せる', () => {
  it('枠・診察画面・診察画面の面（処方・検査の指示・病名）のソースが、自分で Intl.DateTimeFormat を作らない', () => {
    const targets = files.filter(
      (p) =>
        /^(shell|records)\/[^/]+\.tsx?$/.test(p) ||
        ['prescriptions/PrescriptionPanel.tsx', 'labOrders/LabOrderPanel.tsx', 'labOrders/LabDueStage.tsx', 'diseases/format.ts'].includes(p),
    ).filter((p) => !p.includes('.test.'))
    expect(targets).toContain('records/ExamScreen.tsx')
    const found = targets.filter((p) => /Intl\.DateTimeFormat/.test(read(p)))
    expect(found).toEqual([])
  })
})
