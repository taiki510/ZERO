// 予約の画面の出し分けに使う権限の名前（表示の補助。許可の判断はサーバー。ADR-0005）。
export const APPOINTMENT_PERM = {
  /** 予約を見る（どちらか）。appointment.manage.view を持たない職員（管理栄養士）は栄養指導の行だけ（7.1）。 */
  view: 'appointment.manage.view',
  nutritionView: 'appointment.manage.nutrition.view',
  /** 予約を書く（どちらか）。 */
  manage: 'appointment.manage',
  nutritionManage: 'appointment.manage.nutrition',
  /** 受付を作る（管理栄養士は持たない）。 */
  accept: 'appointment.manage',
  read: 'patient.basic.read',
} as const
