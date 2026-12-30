// 認証アプリの QR コード（web/src/staff/qr.ts。自作）を、別に書いた読み取り（qrReader.ts）で照らす。画像からの読み取りは通し試験 staff-admin の SM-V7。#84
import { describe, expect, it } from 'vitest'
import { qrModules } from '../../src/staff/qr.ts'
import { decodeQr } from './qrReader.ts'

const uri = (user: string) => `otpauth://totp/ZERO:kakuu-dev%3A${user}?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&issuer=ZERO&algorithm=SHA1&digits=6&period=30`
/** 大きすぎなければ升目。大きすぎるときは null を返す決まりなので、ここでは落とす。 */
const modules = (text: string) => {
  const grid = qrModules(text)
  if (grid === null) throw new Error('QR コードにできない長さ')
  return grid.map((row) => [...row])
}

describe('#84 SM-V7（升目の側）：QR コードを読むと、元の otpauth の文字に戻る', () => {
  it.each([3, 20, 64])('利用者ID が %i 文字', (length) => {
    const text = uri('k'.repeat(length))
    expect(decodeQr(modules(text))).toBe(text)
  })

  it('版の変わり目を含むどの長さ（1〜600文字）でも、読むと同じ文字に戻る', () => {
    for (let n = 1; n <= 600; n += 7) {
      const text = Array.from({ length: n }, (_, i) => String.fromCharCode(33 + ((i * 31 + n) % 94))).join('')
      expect(decodeQr(modules(text)), `${n}文字`).toBe(text)
    }
  })

  it('入りきらない長さは、壊れた図を出さずに null を返す', () => {
    expect(qrModules('k'.repeat(5000))).toBeNull()
  })
})
