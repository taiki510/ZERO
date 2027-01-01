// #821 (3)（リスクA）の受入テスト（実装前。qa が、実装者とは別に書いた）：診察画面の参照の面で、長い「服用中の薬（申告）」を切らない（【画面の設計】4節。questionnaire-intake.md 17.8）。
// 今の画面でも通る。参照の面の見た目を作り直すとき（血圧を見えるようにするとき）に、申告を短くして見落とさせないための守り。
// 血圧が面を送らずに見える字数は、設計のとおり実装で測って V-QI-11 に書くので、ここでは見ない。架空の患者・架空の薬の名前だけを使う。
import { waitFor } from '@testing-library/react'
import { expect, it } from 'vitest'
import { answer, asDoctor, openExam, questionnaire, segment, serve, show } from './testkit.test'

it('【回帰】#821 4節：服用中の薬の申告が30個（約500字）でも、最初から最後の薬まで省略なしで本文に出て、開く操作も title だけの全文もない。別の患者の受付へ移ると残らない', async () => {
  const drugs = Array.from({ length: 30 }, (_, i) => `架空薬${String(i + 1).padStart(2, '0')}錠 朝夕食後に1錠`)
  const medicines = drugs.join('、')
  serve({ 'e-1': questionnaire('q-1', [answer('current_medications', 'yes', medicines), answer('chief_complaint', null, 'のどが渇く')]) })
  show(asDoctor)
  const area = await openExam('e-1')
  await waitFor(() => expect(area.textContent).toContain('架空薬01錠'))
  const declared = segment(area, '服用中の薬（申告）')
  expect(declared).toContain(medicines)
  expect(declared).not.toMatch(/…|\.\.\.|続きを|すべて見る|全文を/)
  const other = await openExam('e-2')
  await waitFor(() => expect(other.textContent).toContain('この受付に問診はありません。'))
  expect(document.body.textContent).not.toContain('架空薬01錠')
})
