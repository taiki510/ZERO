// ページを離れ始めたら、画面の全体を無地で覆う（#1402、docs/specs/web-shell.md 2.3節）。
//
// ブラウザは最後に描いた絵を持っていて、記憶から復元した直後に、画面を描き直すより先にそれを出すことがある。pagehide で書き換えた画面は
// 離れる前には描かれないので、患者の画面が一瞬出る。離れ始める beforeunload で覆えば、覆いが最後の絵になる。
//
// beforeunload の後に離れなかったこと（確かめの窓で「とどまる」、読み込みの中止など）はブラウザが知らせないので、時間で外す。
// 覆うだけで、業務画面には触らない：フォーカス・入力・スクロールの位置が変わらず、確かめのときに欄の onBlur で保存を送ることもない。
import styles from './leaveCover.module.css'

/** 確かめの窓が出たとき。「とどまる」を選んだ人を待たせない長さ。 */
export const coverAfterPromptMs = 1000
/** 確かめの窓が出ないとき。ほぼ必ず離れるので、行き先の応答が遅い場合に備えて長くする。 */
export const coverWithoutPromptMs = 5000

/**
 * 覆いを出してから、離れるのを待たせる長さ。画面の描画の間隔（約16ミリ秒）より長くする。
 * 行き先も記憶から出るときは、次の描画より先に離れて、覆いが描かれないことがある。描画の時刻を過ぎるまで待つと、覆いの描画が先になる。
 */
export const paintWaitMs = 50

/** 時計が進まなくても（試験で止めたときなど）、必ず終わる。 */
function waitForPaintTime(): void {
  const until = performance.now() + paintWaitMs
  for (let i = 0; i < 3_000_000 && performance.now() < until; i++);
}

export type LeaveCover = { /** 覆いを外す（出ていなければ何もしない）。 */ readonly remove: () => void; /** 覆いを外し、離れ始めても覆わないようにする。 */ readonly stop: () => void }

export function coverOnLeave(): LeaveCover {
  const cover = document.createElement('div')
  cover.className = styles.cover
  cover.dataset.leaveCover = '' // 試験が探す印
  let timer: number | undefined
  const remove = () => {
    window.clearTimeout(timer)
    cover.remove()
  }
  const onLeaving = (event: BeforeUnloadEvent) => {
    window.clearTimeout(timer)
    document.body.append(cover)
    waitForPaintTime()
    // 確かめの窓が出ている間はページが止まる。答えた後から数えるために、一度あとの番に回す（そのときには、窓を出すかどうかも決まっている）。
    timer = window.setTimeout(() => {
      timer = window.setTimeout(remove, event.defaultPrevented ? coverAfterPromptMs : coverWithoutPromptMs)
    }, 0)
  }
  window.addEventListener('beforeunload', onLeaving)
  return {
    remove,
    stop: () => {
      window.removeEventListener('beforeunload', onLeaving)
      remove()
    },
  }
}
