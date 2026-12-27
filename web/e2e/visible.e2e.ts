// 通し試験の「画面の中に全部見えているか」の部品（support/visible.ts の hiddenBecause）そのものの試験（#823）。
// 窓（position: fixed）を外側の区画で切れると数えない直しが、見えないものを見えると言う形に緩んでいないことを、空のページに置いた架空の文字で確かめる。
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visible.ts'

/** 上端 100px・高さ 200px で中身を切り取る区画（業務画面の main に当たる）の中に、body を置く。 */
const page823 = (body: string, clipStyle = '') =>
  `<!doctype html><html lang="ja"><body style="margin:0"><div style="position:absolute;top:100px;left:0;width:600px;height:200px;overflow:clip;${clipStyle}">${body}</div></body></html>`
const target = '<p id="t" style="margin:0;height:20px;line-height:20px">架空の氏名</p>'
const fixed = (body: string, top: number, style = '') => `<div style="position:fixed;top:${top}px;left:0;width:400px;${style}">${body}</div>`
const spacer = '<div style="height:90px"></div>'

for (const c of [
  { name: '外側の区画より上に出た窓の文字は、見えている', html: page823(fixed(target, 40)), hidden: null },
  { name: '外側の区画より下に出た窓の文字は、見えている', html: page823(fixed(target, 400)), hidden: null },
  { name: '窓でない文字が区画の下に出ていれば、見えていない', html: page823(`<div style="height:195px"></div>${target}`), hidden: /はみ出している/ },
  { name: '窓が画面の下の端から出ていれば、見えていない', html: page823(fixed(target, 590)), hidden: /はみ出している/ },
  { name: '窓の中のスクロールする区画で切れていれば、見えていない', html: page823(fixed(`<div style="height:100px;overflow:auto">${spacer}${target}</div>`, 40)), hidden: /はみ出している/ },
  { name: '窓そのものが中身を切り取っていれば、見えていない', html: page823(fixed(`${spacer}${target}`, 40, 'height:100px;overflow:hidden')), hidden: /はみ出している/ },
  { name: '窓の文字の上に別のものが重なっていれば、見えていない', html: page823(fixed(target, 40) + fixed('<div style="height:60px;background:#fff"></div>', 30)), hidden: /重なっている/ },
  { name: '区画が transform で窓の基準になり、窓を切り取るなら、見えていない', html: page823(fixed(target, 190), 'transform:translateX(0)'), hidden: /はみ出している/ },
]) {
  test(`#823・通し試験の「見えているか」の部品：${c.name}`, async ({ page }) => {
    await page.setViewportSize({ width: 800, height: 600 })
    await page.setContent(c.html)
    const because = await hiddenBecause(page.locator('#t'))
    if (c.hidden === null) expect(because).toBeNull()
    else expect(because).toMatch(c.hidden)
  })
}
