// 時間切れで打ち切られた試験の本体を、次の試験が始まる前に終わらせる（#707）。試験だけが使う。
//
// vitest は試験が時間切れになると、その試験を失敗にして次の試験へ進むが、試験の本体（async 関数）は止めない。
// 本体は裏で動き続け、画面（document.body）と React の act の状態を次の試験と分け合う。
// 本体が後から `await act(async () => ...)` に入ると、その間に始まった次の試験の render（同期の act）は
// 外側の act の内側として扱われ、描画が確定しない（document.body が空の <div /> のまま）。
// #707 の CI では、こうして同じファイルの後の8件が「navigation「業務の行き先」が見つからない」で落ちた。
// また本体の findBy*・waitFor は、次の試験の画面で条件が満ちると先へ進み、次の試験の画面を操作する。
//
// 使い方：試験の本体を trackTestBody で包み、afterEach で cleanup() の後に `await settleTestBody()` する。
// cleanup の後は画面が空なので、本体の次の確かめは失敗し（getBy* はすぐ、findBy*・waitFor は待ちの上限
// asyncUtilTimeout で）、本体が終わる。本体が終わるまで次の試験を始めないので、act が重ならず、次の試験の画面にも触れない。
// 待つ長さは、本体が途中の待ち1つを終えるまでで、asyncUtilTimeout（5秒）より少し長い。afterEach の持ち時間
// （hookTimeout。既定 10 秒）に収まる。試験が時間切れにならなければ、本体はもう終わっていて待たない。

let running: Promise<unknown> = Promise.resolve()

/** 試験の本体を包み、afterEach で終わりを待てるようにする。it.each の引数はそのまま渡す。 */
export function trackTestBody<A extends unknown[]>(body: (...args: A) => Promise<void> | void): (...args: A) => Promise<void> {
  return async (...args: A) => {
    const done = Promise.resolve().then(() => body(...args))
    running = done.catch(() => undefined)
    await done
  }
}

/** 包んだ本体が終わるまで待つ（成否は問わない。失敗は試験の結果として報告済み）。afterEach で cleanup() の後に呼ぶ。 */
export async function settleTestBody(): Promise<void> {
  const leftover = running
  running = Promise.resolve()
  await leftover
}
