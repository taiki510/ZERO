// 処方の「時点と量の組」が折れないことの通し試験（#821 の (1)。リスクA。実装前の受入テスト。テスト担当が書いた）。
// 設計の正本は、チケット #821 の画面の設計（2026-12-30）の2節：「昼 0.5錠」を折れない1組にし、折ってよいのは組と組の間だけ。
//   「昼」が行の終わり、「0.5錠」が次の行の頭に分かれると、隣の時点の量と読み違える（HZ-104。用量の取り違え）。
// 見る場所：確定した処方のカード、確定の窓、写す元の一覧。1日3回で量が違う処方（朝 1錠・昼 0.5錠・夕 1錠）を、本物のサーバーで確定して出す。
// 測り方：組の1字ずつの高さを測り、1つでも段が違えば折れたとする。画面の大きさだけだと、たまたま折れない幅で通るので、文の入れ物の幅を 80〜480px まで変え、どの幅でも折れないことを見る。
//   一番狭い幅では、最初の組と最後の組が別の段になることも見る（全体を折れなくして、はみ出させる作りを通さない）。
// ここで見ないこと：区画からのはみ出し、行の高さ、V-02・V-03（実装のPRの通し試験。#821 の画面の設計の8節）。印刷した紙。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-dose-pairs
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, own, prepareLongPatient, sameDay, startExamination, type Visit } from './support/nutrition.ts'

const PAIRS = ['朝1錠', '昼0.5錠', '夕1錠']

const rxPanel = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })

/** 準備（API。医師で）：朝 1錠・昼 0.5錠・夕 1錠の下書きを作って保存する。finalize なら確定までする。 */
async function prescribeByTiming(page: Page, v: Visit, finalize: boolean): Promise<void> {
  const drug = ((await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX0001&limit=50')).items as { code: string; releaseId: string }[]).find((d) => d.code === 'ZX0001')
  const usage = ((await apiOk(page, 'GET', '/api/order-masters/usages')).items as { code: string; releaseId: string }[]).find((u) => u.code === 'ZU0103')
  if (drug === undefined || usage === undefined) throw new Error('架空のマスタに、ZX0001 か ZU0103 がない')
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const url = `/api/prescriptions/${String(made.prescriptionId)}`
  const numbers = { versionNumber: 1, attemptNumber: 1 }
  const doses = [{ timing: 'morning', amount: '1' }, { timing: 'noon', amount: '0.5' }, { timing: 'evening', amount: '1' }]
  const saved = await apiOk(page, 'PUT', `${url}/draft`, {
    ...own(v), ...numbers, expectedRevision: made.revision, dispensing: 'outside',
    lines: [{
      lineNo: 1, drugReleaseId: drug.releaseId, drugCode: drug.code, dose: { mode: 'per_timing', unit: 'tablet', substance: 'product', doses },
      usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
    }],
  })
  if (finalize) await apiOk(page, 'POST', `${url}/finalize`, { ...own(v), ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledgedNoteLines: [] })
}

type Measured = { width: number; pairs: { text: string; tops: number[] }[] }

/**
 * 「朝 1錠」などの組を含む入れ物（li・td・p・dd・div のうち、いちばん内側で3組とも含むもの）の幅を変え、組ごとに、字の段（上端の位置）を集める。
 * 空白と、見えない文字（折れを止める U+2060 など）は測らない。
 */
const measure = (scope: Locator) =>
  scope.evaluate((root) => {
    const squeeze = (s: string) => s.replace(/[\s\u2060\u200b]/g, '')
    const whole = ['朝1錠', '昼0.5錠', '夕1錠']
    const holds = (el: Element) => whole.every((p) => squeeze(el.textContent ?? '').includes(p))
    const box = Array.from(root.querySelectorAll<HTMLElement>('li, td, p, dd, div')).filter(holds).at(-1)
    if (box === undefined) return []
    const pairsAt = () => {
      const chars: { c: string; top: number }[] = []
      const walker = document.createTreeWalker(box, NodeFilter.SHOW_TEXT)
      for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
        const text = n as Text
        for (let i = 0; i < text.data.length; i++) {
          if (squeeze(text.data[i]) === '') continue
          const range = document.createRange()
          range.setStart(text, i)
          range.setEnd(text, i + 1)
          const rect = range.getClientRects()[0]
          if (rect !== undefined) chars.push({ c: text.data[i], top: rect.top })
        }
      }
      const line = chars.map((x) => x.c).join('')
      return Array.from(line.matchAll(/[朝昼夕][0-9.]+錠/g), (m) => ({ text: m[0], tops: chars.slice(m.index, m.index + m[0].length).map((x) => x.top) }))
    }
    const out: { width: number; pairs: { text: string; tops: number[] }[] }[] = [{ width: 0, pairs: pairsAt() }] // 0：今の画面のままの幅
    const before = box.getAttribute('style')
    for (let width = 80; width <= 480; width += 8) {
      for (const p of ['width', 'min-width', 'max-width']) box.style.setProperty(p, `${width}px`, 'important')
      box.style.setProperty('display', 'block', 'important')
      out.push({ width, pairs: pairsAt() })
    }
    if (before === null) box.removeAttribute('style')
    else box.setAttribute('style', before)
    return out
  })

const spread = (tops: number[]) => Math.max(...tops) - Math.min(...tops)

async function expectPairsWhole(where: string, scope: Locator): Promise<void> {
  const result: Measured[] = await measure(scope)
  expect(result.length, `${where}：3つの組を含む文が見つからない`).toBeGreaterThan(1)
  for (const m of result) expect(m.pairs.map((p) => p.text), `${where}：組の並びが違う`).toEqual(PAIRS)
  const split = result.flatMap((m) => m.pairs.filter((p) => spread(p.tops) >= 4).map((p) => `${m.width === 0 ? '今の画面の幅' : `幅 ${m.width}px`}：${p.text}`))
  expect(split, `${where}：時点と量の組が途中で折れた`).toEqual([])
  const narrow = result.find((m) => m.width === 80)!
  expect(narrow.pairs[2].tops[0] - narrow.pairs[0].tops[0], `${where}：狭い幅で、組の間でも折れていない（はみ出す）`).toBeGreaterThan(4)
}

test('HZ-104（時点と量の組が折れないことだけ）#821(1)：朝 1錠・昼 0.5錠・夕 1錠の処方で、確定したカード・確定の窓・写す元の一覧のどれでも、どの幅でも「昼」と「0.5錠」が別の行に分かれない。折れるのは組の間だけ', async ({ page }) => {
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareLongPatient(page)
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, visit)
  await prescribeByTiming(page, visit, true)
  await prescribeByTiming(page, visit, false)

  await page.setViewportSize({ width: 1366, height: 660 })
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^処方/ }).click()

  // 確定した処方のカード（下書きの欄の中の文とは分けて測る。下書きの欄には、組の文を出さなくてもよい）
  const finalized = rxPanel(page).locator('article, section, li, div').filter({ hasText: /昼/ }).filter({ has: page.getByRole('button', { name: /訂正/ }) }).filter({ hasNot: page.getByRole('button', { name: '内容を確かめて確定する' }) }).last()
  await expect(finalized).toBeVisible()
  const sizes = [{ width: 1920, height: 1080 }, { width: 1366, height: 768 }, { width: 1366, height: 660 }]
  for (const size of sizes) {
    await page.setViewportSize(size)
    await expectPairsWhole(`${size.width}×${size.height}・確定した処方のカード`, finalized)
  }

  // 写す元の一覧
  await rxPanel(page).getByRole('button', { name: '前回の処方を写す' }).click()
  await expect(rxPanel(page).getByRole('heading', { name: /の処方（今の確定版。受診の新しい順）/ })).toBeVisible()
  const source = rxPanel(page).getByRole('row').filter({ has: page.getByRole('button', { name: 'この処方を写す' }) })
  await expect(source).toHaveCount(1)
  for (const size of sizes) {
    await page.setViewportSize(size)
    await expectPairsWhole(`${size.width}×${size.height}・写す元の一覧`, source)
  }

  // 確定の窓
  await rxPanel(page).getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '処方を確定する' })
  await expect(dialog).toBeVisible()
  for (const size of sizes) {
    await page.setViewportSize(size)
    await expectPairsWhole(`${size.width}×${size.height}・確定の窓`, dialog)
  }
})
