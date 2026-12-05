#!/bin/bash
# 模擬の相手の台本（docs/specs/billing-link.md 10.3 の組C）と「診察後に来院を送る」流れを、手元の WebORCA に当てる（#275）。
# 要求と応答は tests/fixtures/weborca/{requests,responses}/ に書き出す（架空のデータだけ）。製品・CI では使わない。
#
# 使い方: docs/research/weborca-probe/probe.sh [コンテナ名] [手元のポート]
#   setup-weborca.sh で作った、まだ何も登録していない WebORCA に対して1回だけ流す（患者番号・受付IDの採番が
#   最初からである前提で、見本の番号がそろう）。
# 一部の場面は、API では作れない状態を DB を直接書き換えて作る（下の「DB を直接書き換える」）。その場面の結果は、
# 画面で操作した場合と同じとは限らない（報告 `weborca-mock-comparison.md` の「確かめられなかったこと」）。
set -euo pipefail
name="${1:-w275-weborca}"
port="${2:-18000}"
pass="${WEBORCA_PASS:-ormaster123}"
root="$(cd "$(dirname "$0")/../../.." && pwd)"
out="$root/tests/fixtures/weborca"
mkdir -p "$out/requests" "$out/responses"
DAY="2026-12-05"      # 診療日（受付日）
PREV="2026-12-04"     # 別の日
base="http://127.0.0.1:${port}/api"

# call 名前 パス [Content-Type] : 本文を標準入力から読み、要求と応答を保存して要点を出す
call() {
  local n="$1" p="$2" ct="${3:-application/xml}" ext=xml
  [[ "$ct" == application/json ]] && ext=json
  cat > "$out/requests/$n.$ext"
  curl -sS -u "ormaster:${pass}" -H "Content-Type: ${ct}" --data-binary @"$out/requests/$n.$ext" "$base$p" > "$out/responses/$n.$ext"
  printf '%s\t%s\n' "$n" "$(grep -oE '(<Api_Result type="string">|"Api_Result": *")[^<"]*' "$out/responses/$n.$ext" | head -1 | sed -E 's/.*[>"]//')"
}

# DB を直接書き換える（API にない操作の代わり。報告に書いた場面だけで使う）
sql() { docker exec -i "$name" su postgres -c "psql -q -d orca -v ON_ERROR_STOP=1" ; }

accept() { # 名前 患者番号 受付日 受付時間 診療科 医師 [追加の要素]
  call "$1" /orca11/acceptmodv2 <<X
<data><acceptreq type="record"><Request_Number type="string">01</Request_Number><Patient_ID type="string">$2</Patient_ID><Acceptance_Date type="string">$3</Acceptance_Date><Acceptance_Time type="string">$4</Acceptance_Time><Department_Code type="string">$5</Department_Code><Physician_Code type="string">$6</Physician_Code><Medical_Information type="string">01</Medical_Information>${7:-}</acceptreq></data>
X
}
inquire() { # 名前 患者番号 受付日 診療科 [追加の要素]（受付情報・診察料照会 Request_Number=00）
  call "$1" /orca11/acceptmodv2 <<X
<data><acceptreq type="record"><Request_Number type="string">00</Request_Number><Patient_ID type="string">$2</Patient_ID><Acceptance_Date type="string">$3</Acceptance_Date><Department_Code type="string">$4</Department_Code>${5:-}</acceptreq></data>
X
}
acceptlist() { # 名前 class 受付日 診療科（受付一覧 01 受付中・02 会計済・03 全受付）
  call "$1" "/api01rv2/acceptlstv2?class=$2" <<X
<data><acceptlstreq type="record"><Acceptance_Date type="string">$3</Acceptance_Date><Department_Code type="string">$4</Department_Code><Physician_Code type="string"></Physician_Code></acceptlstreq></data>
X
}
medical() { # 名前 患者番号 診療日 時刻 診療科 医師 保険組合せ（中途データ登録 class=01。再診料1行だけ）
  call "$1" "/api21/medicalmodv2?class=01" <<X
<data><medicalreq type="record"><InOut type="string">O</InOut><Patient_ID type="string">$2</Patient_ID><Perform_Date type="string">$3</Perform_Date><Perform_Time type="string">$4</Perform_Time><Diagnosis_Information type="record"><Department_Code type="string">$5</Department_Code><Physician_Code type="string">$6</Physician_Code><HealthInsurance_Information type="record"><Insurance_Combination_Number type="string">$7</Insurance_Combination_Number></HealthInsurance_Information><Medical_Information type="array"><Medical_Information_child type="record"><Medical_Class type="string">120</Medical_Class><Medical_Class_Number type="string">1</Medical_Class_Number><Medication_info type="array"><Medication_info_child type="record"><Medication_Code type="string">112007410</Medication_Code><Medication_Number type="string">1</Medication_Number></Medication_info_child></Medication_info></Medical_Information_child></Medical_Information></Diagnosis_Information></medicalreq></data>
X
}
user() { # 名前 ユーザID 氏名 カナ
  call "$1" /orca101/manageusersv2 <<X
<data><manageusersreq type="record"><Request_Number type="string">02</Request_Number><User_Information type="record"><User_Id type="string">$2</User_Id><User_Password type="string">$2-pass1</User_Password><Group_Number type="string">1</Group_Number><Full_Name type="string">$3</Full_Name><Kana_Name type="string">$4</Kana_Name></User_Information></manageusersreq></data>
X
}
patient() { # 名前 氏名 カナ 生年月日 性別 [保険の要素]
  call "$1" "/orca12/patientmodv2?class=01" <<X
<data><patientmodreq type="record"><Mod_Key type="string">2</Mod_Key><Patient_ID type="string">*</Patient_ID><WholeName type="string">$2</WholeName><WholeName_inKana type="string">$3</WholeName_inKana><BirthDate type="string">$4</BirthDate><Sex type="string">$5</Sex>${6:-}</patientmodreq></data>
X
}
INS='<HealthInsurance_Information type="record"><InsuranceProvider_Class type="string">060</InsuranceProvider_Class><InsuranceProvider_Number type="string">138057</InsuranceProvider_Number><InsuranceProvider_WholeName type="string">国保</InsuranceProvider_WholeName><HealthInsuredPerson_Symbol type="string">９９</HealthInsuredPerson_Symbol><HealthInsuredPerson_Number type="string">９９００００１</HealthInsuredPerson_Number><RelationToInsuredPerson type="string">1</RelationToInsuredPerson><Certificate_StartDate type="string">2020-04-01</Certificate_StartDate></HealthInsurance_Information>'

# ---- 準備：架空の医師2人（10001・10002）、架空の患者3人（00001 保険あり、00002 保険なし、00003 保険あり）----
user s00-user-doctor-a doctora '架空　医師甲' 'カクウ　イシコウ'
user s00-user-doctor-b doctorb '架空　医師乙' 'カクウ　イシオツ'
patient s01-patient-1-with-insurance '試験　一郎' 'シケン　イチロウ' 1960-04-01 1 "$INS"
patient s01-patient-2-no-insurance '試験　花子' 'シケン　ハナコ' 1975-08-15 2
patient s01-patient-3-with-insurance '試験　三郎' 'シケン　サブロウ' 1958-01-20 1 "${INS//９９００００１/９９００００３}"
# 診療科 02 を足す（初期データは 01 内科だけ。画面のシステム管理 1005 の代わりに DB を直接書き換える）
sql <<'S'
insert into tbl_syskanri select kanricd,'02',styukymd,edyukymd,replace(replace(kanritbl,'内科','外科'),'内  ','外  '),termid,opid,creymd,upymd,uphms,hospnum from tbl_syskanri where kanricd='1005' and kbncd='01';
S

# ---- 組C（billing-link.md 10.3）を受付API（acceptmodv2）に当てる ----
accept  c1-send-new                     00001 "$DAY" 09:00:00 01 10001
inquire c2-inquire-by-key               00001 "$DAY" 01
acceptlist c2-inquire-by-list           03 "$DAY" 01
inquire c3-inquire-never-sent           00002 "$DAY" 01
acceptlist c3-inquire-list-empty-day    03 "$PREV" 01
accept  c4-resend-same-key              00001 "$DAY" 09:00:00 01 10001
accept  c4-resend-same-key-other-time   00001 "$DAY" 11:30:00 01 10001
acceptlist c4-list-after-resends        03 "$DAY" 01
accept  c5-same-day-other-department    00001 "$DAY" 09:30:00 02 10002
accept  c6-other-day                    00001 "$PREV" 10:00:00 01 10001
accept  c7-patient-not-in-orca          99009 "$DAY" 09:10:00 01 10001
# C8（確定した記録の件数）は ORCA の受付に項目がないので当てない。C9（取り消しの合図）は部品の作りの台本なので当てない。

# ---- 受付に要る項目（billing-link.md 10.4）----
accept  x1-no-physician                 00002 "$DAY" 09:20:00 01 ""
accept  x2-unknown-physician            00002 "$DAY" 09:20:00 01 10099
accept  x3-unknown-department           00002 "$DAY" 09:20:00 03 10001
accept  x4-no-acceptance-time           00002 "$DAY" "" 01 10001
call    x5-new-patient-without-registration /orca11/acceptmodv2 <<X
<data><acceptreq type="record"><Request_Number type="string">01</Request_Number><WholeName type="string">試験　新患</WholeName><Acceptance_Date type="string">$DAY</Acceptance_Date><Acceptance_Time type="string">09:25:00</Acceptance_Time><Department_Code type="string">01</Department_Code><Physician_Code type="string">10001</Physician_Code></acceptreq></data>
X

# ---- 同じ日・同じ診療科の2つ目の受付 ----
accept  d1-second-visit-same-department-other-doctor 00001 "$DAY" 14:00:00 01 10002
# 1つ目の受付を「会計済」にする（画面での会計の確定の代わりに、受付の会計時刻だけを DB で入れる）
sql <<S
update tbl_uketuke set kaikeitime=1015 where ukeymd='${DAY//-/}' and ukeid=1;
S
acceptlist d2-list-paid-after-simulated-payment 02 "$DAY" 01
accept  d3-second-visit-after-first-paid 00001 "$DAY" 14:10:00 01 10001
inquire d4-inquire-by-key-two-visits    00001 "$DAY" 01
inquire d5-inquire-by-key-with-first-time 00001 "$DAY" 01 '<Acceptance_Time type="string">09:00:00</Acceptance_Time>'
acceptlist d6-list-all-two-visits       03 "$DAY" 01

# ---- 受付の持ち主が ORCA のとき：来院時に ORCA で受け付け（画面の代わりに API で作る）、診察後に ZERO が来院を送る ----
accept  o1-orca-reception-at-arrival    00003 "$DAY" 08:50:00 01 10001
accept  o2-zero-sends-after-exam        00003 "$DAY" 08:55:00 01 10002
inquire o3-zero-inquires-after-16       00003 "$DAY" 01
o1id="$(grep -oE '<Acceptance_Id type="string">[0-9]+' "$out/responses/o1-orca-reception-at-arrival.xml" | head -1 | sed -E 's/.*>//')"
# 診察後に「会計待ち」を ORCA の受付に付ける（受付送受信状態設定 Request_Number=04。2026-01-27 追加）
call    o4-set-status-awaiting-payment /orca11/acceptmodv2 <<X
<data><acceptreq type="record"><Request_Number type="string">04</Request_Number><Patient_ID type="string">00003</Patient_ID><Acceptance_Date type="string">$DAY</Acceptance_Date><Acceptance_Id type="string">${o1id}</Acceptance_Id><Claim_Send_Info type="string">03</Claim_Send_Info></acceptreq></data>
X

# ---- 取消してから送り直す ----
call    r1-cancel-other-day-visit /orca11/acceptmodv2 <<X
<data><acceptreq type="record"><Request_Number type="string">02</Request_Number><Patient_ID type="string">00001</Patient_ID><Acceptance_Date type="string">$PREV</Acceptance_Date><Acceptance_Id type="string">00001</Acceptance_Id><Acceptance_Time type="string">10:00:00</Acceptance_Time></acceptreq></data>
X
accept  r2-resend-after-cancel          00001 "$PREV" 10:00:00 01 10001

# ---- 診察後の送信を中途データ（medicalmodv2）にした場合 ----
medical m1-medical-after-acceptance     00001 "$DAY" 09:40:00 01 10001 0001
medical m2-medical-without-acceptance   00002 "$DAY" 10:00:00 01 10002 ""
medical m3-medical-resend-same-day      00001 "$DAY" 09:40:00 01 10001 0001
medical m4-medical-same-day-other-department 00001 "$DAY" 09:50:00 02 10002 0001
medical m5-medical-patient-not-in-orca  00099 "$DAY" 09:50:00 01 10001 ""
call    m6-inquire-medical-drafts /api01rv2/tmedicalgetv2 <<X
<data><tmedicalgetreq type="record"><Perform_Date type="string">$DAY</Perform_Date></tmedicalgetreq></data>
X
acceptlist m7-list-all-after-medical    03 "$DAY" ""

# ---- JSON で送った場合（照会） ----
call    j1-inquire-by-key-json /orca11/acceptmodv2 application/json <<X
{"acceptreq":{"Request_Number":"00","Patient_ID":"00001","Acceptance_Date":"$DAY","Department_Code":"02"}}
X
