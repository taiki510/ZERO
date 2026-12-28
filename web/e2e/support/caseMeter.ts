// 代表症例を画面に当てて数える道具（#272。数え方の決まりは docs/requirements/case-comparison.md）。
// 試験の手順は、職員がする操作をこの道具を通して行う。道具は次を場面ごとに数える。
//   操作の回数：クリック1回、特別なキー1回（Enter・Tab・矢印・F2 など）、1つの欄への文字の入力のまとまり1回
//   二重入力：入力のまとまりのうち、同じ情報が既にどこかにあるもの（ZERO の中 / ZERO の外の元）。項目の数で数える
//   画面の移り変わり：本体の最初の見出し（main の中の最初の h1・h2。画面によって見出しの段が違うため）が変わった回数。確かめの窓（dialog）が開いた回数は別に数える
//   待ち時間：操作を終えてから、職員が次に進むために待つ表示が出るまでの時間（ready で測る）
// 数字は合否にしない（case-comparison.md の2）。合否（症例の R・S）は試験の expect で確かめる。
import { expect, type Locator, type Page } from '@playwright/test'
import { targetForScene } from './kTargets.ts'

/** 入力のまとまりが二重入力かどうか。ZERO の中にある情報か、症例では ZERO の外（紙・予約台帳・別の端末）にある情報を写したか。 */
export type Duplicate = { readonly inZero?: readonly string[]; readonly outside?: readonly string[] }

export type SceneCount = {
  readonly id: string
  readonly who: string
  operations: number
  clicks: number
  keys: number
  entries: number
  characters: number
  duplicateInZero: string[]
  duplicateOutside: string[]
  screenChanges: number
  dialogs: number
  waitsMs: number[]
}

export type CaseMeter = {
  /** 場面を始める。前の場面は閉じる。 */
  scene(id: string, who: string): Promise<void>
  click(target: Locator): Promise<void>
  /** 開いた選択の欄で値を選ぶ1回（欄を押す click と合わせて、開く・選ぶの2回。case-comparison.md の3.1）。クリックに数える。 */
  select(target: Locator, label: string): Promise<void>
  /** 今の場所（フォーカスのある所）でキーを押す。 */
  key(key: string): Promise<void>
  /**
   * 欄に文字を入れる（1つの欄への入力のまとまりを1回とする）。入れる前に、その欄にフォーカスがあることを確かめる。
   * 欄へ移る操作（Tab・クリック）は数える操作なので、手順の側で meter.key('Tab') か meter.click(欄) として書く（case-comparison.md の3.1）。
   */
  type(target: Locator, text: string, duplicate?: Duplicate): Promise<void>
  /** 選ぶ操作（矢印・クリック）で入れた二重入力を、今の場面に記す（操作の回数は増やさない）。 */
  note(duplicate: Duplicate): void
  /** 直前の操作の後、職員が待つ表示が出るまでを測る。 */
  ready(target: Locator, timeoutMs?: number): Promise<number>
  /** 数え終えて、場面ごとの数を返す。 */
  finish(): Promise<SceneCount[]>
}

export function caseMeter(page: Page): CaseMeter {
  const scenes: SceneCount[] = []
  let current: SceneCount | null = null
  let lastHeading: string | null = null
  let lastActionEnd = performance.now()
  let dialogOpen = false

  const heading = async (): Promise<string | null> =>
    page.evaluate(() => {
      // 画面の見分けは見出しの id（同じ画面の読み込み中と読み込み後で見出しの文が変わっても、移り変わりと数えない）。id のない見出しは文で見分ける。
      const h = document.querySelector('main :is(h1, h2)')
      if (h === null) return null
      return h.id !== '' ? `#${h.id}` : (h.textContent?.replace(/\s+/g, ' ').trim() ?? null)
    })

  // 見出しと確かめの窓の変化を見る。操作の前後と待ちの後に呼ぶ。
  const observe = async (): Promise<void> => {
    const h = await heading()
    if (current !== null && lastHeading !== null && h !== null && h !== lastHeading) current.screenChanges++
    if (h !== null) lastHeading = h
    const open = (await page.getByRole('dialog').count()) > 0
    if (current !== null && open && !dialogOpen) current.dialogs++
    dialogOpen = open
  }

  const scene = (): SceneCount => {
    if (current === null) throw new Error('場面を始めてから操作してください（meter.scene）')
    return current
  }

  return {
    async scene(id, who) {
      // 場面の始まりの画面を基準にする（前の場面の後に職員が替わってログインし直した画面の変化は、どちらの場面にも数えない）。
      current = null
      await observe()
      current = {
        id,
        who,
        operations: 0,
        clicks: 0,
        keys: 0,
        entries: 0,
        characters: 0,
        duplicateInZero: [],
        duplicateOutside: [],
        screenChanges: 0,
        dialogs: 0,
        waitsMs: [],
      }
      scenes.push(current)
    },
    async click(target) {
      const s = scene()
      await observe()
      await target.click()
      s.operations++
      s.clicks++
      lastActionEnd = performance.now()
    },
    async select(target, label) {
      const s = scene()
      await observe()
      await target.selectOption({ label })
      s.operations++
      s.clicks++
      lastActionEnd = performance.now()
    },
    async key(key) {
      const s = scene()
      await observe()
      await page.keyboard.press(key)
      s.operations++
      s.keys++
      lastActionEnd = performance.now()
    },
    async type(target, text, duplicate) {
      const s = scene()
      await observe()
      // fill() は狙った欄へ自分でフォーカスを移すため、欄を移る操作が数から漏れる。職員がその欄にいることを先に確かめる（#316 のレビュー）。
      await expect(target, 'meter.type：入れる前にその欄にフォーカスがありません。欄へ移る操作（Tab・クリック）を手順に書いてください').toBeFocused()
      await target.fill(text)
      s.operations++
      s.entries++
      s.characters += [...text].length
      s.duplicateInZero.push(...(duplicate?.inZero ?? []))
      s.duplicateOutside.push(...(duplicate?.outside ?? []))
      lastActionEnd = performance.now()
    },
    note(duplicate) {
      const s = scene()
      s.duplicateInZero.push(...(duplicate.inZero ?? []))
      s.duplicateOutside.push(...(duplicate.outside ?? []))
    },
    async ready(target, timeoutMs = 30_000) {
      const s = scene()
      await target.waitFor({ state: 'visible', timeout: timeoutMs })
      const ms = Math.round(performance.now() - lastActionEnd)
      s.waitsMs.push(ms)
      await observe()
      return ms
    },
    async finish() {
      await observe()
      current = null
      return scenes
    },
  }
}

/** 場面の K の ID と目標を並べる列。目標を超えても合否にしない（超えた印だけ付ける）。 */
function kCells(s: SceneCount): string {
  const own = s.operations - s.entries
  const t = targetForScene(s.id)
  if (t === null) return `― | ${own} | ― | ―`
  const over = own > t.operations || s.screenChanges > t.screenChanges ? '（目標超え）' : ''
  return `${t.id} | ${own} | 目標 ${t.operations} ／ ${t.screenChanges}${over} | ${t.sceneNote ?? ''}`
}

/** 数えた結果を、case-measurements.md に写せる表の行にする。 */
export function formatCounts(caseId: string, scenes: readonly SceneCount[]): string {
  const lines = [
    `${caseId} の数（場面ごと）`,
    '| 場面 | 人 | 操作 | うちクリック | うちキー | うち入力 | 文字数 | 二重入力（ZERO の中） | 二重入力（ZERO の外の元） | 画面の移り変わり | 確かめの窓 | 待ち（合計 ms） | 待ち（最長 ms） | 待ちの回数 | K | 入力を除く操作 | 目標（入力を除く操作／画面の移り変わり。体験の設計 6節。合否にしない） | K の注 |',
    '| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |',
  ]
  const sum = (f: (s: SceneCount) => number) => scenes.reduce((a, s) => a + f(s), 0)
  for (const s of scenes) {
    lines.push(
      `| ${s.id} | ${s.who} | ${s.operations} | ${s.clicks} | ${s.keys} | ${s.entries} | ${s.characters} | ${s.duplicateInZero.length}${s.duplicateInZero.length > 0 ? `（${s.duplicateInZero.join('、')}）` : ''} | ${s.duplicateOutside.length}${s.duplicateOutside.length > 0 ? `（${s.duplicateOutside.join('、')}）` : ''} | ${s.screenChanges} | ${s.dialogs} | ${s.waitsMs.reduce((a, b) => a + b, 0)} | ${Math.max(0, ...s.waitsMs)} | ${s.waitsMs.length} | ${kCells(s)} |`,
    )
  }
  lines.push(
    `| 計 | ― | ${sum((s) => s.operations)} | ${sum((s) => s.clicks)} | ${sum((s) => s.keys)} | ${sum((s) => s.entries)} | ${sum((s) => s.characters)} | ${sum((s) => s.duplicateInZero.length)} | ${sum((s) => s.duplicateOutside.length)} | ${sum((s) => s.screenChanges)} | ${sum((s) => s.dialogs)} | ${sum((s) => s.waitsMs.reduce((a, b) => a + b, 0))} | ${Math.max(0, ...scenes.flatMap((s) => s.waitsMs))} | ${sum((s) => s.waitsMs.length)} | ― | ${sum((s) => s.operations - s.entries)} | ― | ― |`,
  )
  return lines.join('\n')
}
