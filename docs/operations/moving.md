# 医療機関を別の環境へ引っ越す手順

1つの医療機関のデータを、今の環境（**元**）から新しい環境（**先**）へ移す手順書（#1633、M4-02）。上から順に行う。要求は NFR-043 と NFR-049 の3。コマンドの決まりと理由の正本は `docs/specs/tenant-export.md`。

**使ってよい範囲**：今は試作の段階で、架空のデータだけに使う。次の3つがそろうまで、実在のデータの引っ越しには使わない。

- 書き出したファイルの暗号化と署名（M4-06）
- 本物のレセコンにつなぐ部品（M4-10・M4-11）。今は模擬の相手だけで、本番の環境名ではアプリが起動しない
- 外から読み込んだマスタの渡し方（M4-07b）

障害で元が壊れたときの復旧には使わない（それは DB のバックアップ。M4-01、`docs/specs/db-backup-restore.md`）。

## 1. 全体の流れ

| 段 | 行うこと | 元の診療 |
| --- | --- | --- |
| 3 | 版をそろえ、イメージを作る | 続けてよい |
| 4 | 先の環境を作る（DB だけ。アプリはまだ起動しない） | 続けてよい |
| 5 | 元で確かめて書き留める | 続けてよい |
| 6 | 予行：使い捨ての環境へ、一度取り込んでみる | 続けてよい |
| 7 | 元を止めて無効にし、書き出す | **ここから止まる** |
| 8 | 先へ取り込む | 止まっている |
| 9 | 件数・内容・職種を比べる | 止まっている |
| 10 | アプリを起動し、正しい版かを確かめる | 止まっている |
| 11 | 管理者を戻し、職員を再発行する | 止まっている |
| 12 | 引き継がれない設定を入れ、画面で比べて、使い始める。会計連携は、その後に手で送る | **先で再開** |
| 13 | 片付ける | 先で続けている |

守ること：

1. **元を無効にしてから書き出す。** 書き出しの後に元で書いた記録は、先にない（HZ-305）。両方が動いていると、同じ受付をレセコンへ2回送りうる（HZ-306、#490）。
2. **元と先を、同時に使える状態にしない。**
3. **どの段でも、書いてあるとおりの結果にならなければ、次へ進まない。** 段12で使い始める（12.3）までは、14節のとおり元へ戻せる。
4. 段7〜12の間は画面を使えない。診療のない時間に行い、紙で続ける用意をしておく。予行でかかった時間を、止める時間の見積もりに使う。

**運用者**は、サーバーに入れて DB の所有者の接続を持つ人をいう。段11・12には、医療機関の管理者の全員が、認証アプリを持って立ち会う。

## 2. 用意するもの

- 元と先のサーバー（同じ機械でもよい）：Docker と Docker Compose、git、jq、openssl
- 先のサーバーの時刻合わせ（`deploy/README.md`）
- ZERO のリポジトリの作業コピー。コマンドはすべて、その根で打つ
- 患者の情報を置いてよい、暗号化されたディスク。書き出したフォルダには全患者の情報が入る

### 2.1 引っ越しのフォルダを作る

```sh
mkdir -m 700 ~/zero-move
mkdir -m 700 ~/zero-move/data
```

`~/zero-move/move.yaml`（3つの環境に共通の構成）：

```yaml
# deploy/compose.yaml に重ねる。パスワードは環境ごとの .env から読み、ここには書かない。
services:
  db:
    ports: !reset []
    environment:
      POSTGRES_PASSWORD: ${ZERO_ADMIN_PASSWORD:?}
  app-bootstrap:
    build: !reset null
    image: ${ZERO_IMAGE:?}
    environment:
      ConnectionStrings__ZeroAdmin: "Host=db;Port=5432;Database=zero;Username=zero;Password=${ZERO_ADMIN_PASSWORD:?}"
      ZERO_DB_OWNER_PASSWORD: ${ZERO_OWNER_PASSWORD:?}
      ZERO_DB_APP_PASSWORD: ${ZERO_APP_PASSWORD:?}
  app-migrate:
    build: !reset null
    image: ${ZERO_IMAGE:?}
    environment:
      ConnectionStrings__ZeroMigration: "Host=db;Port=5432;Database=zero;Username=zero_owner;Password=${ZERO_OWNER_PASSWORD:?}"
  app:
    build: !reset null
    image: ${ZERO_IMAGE:?}
    environment: &care
      ConnectionStrings__Zero: "Host=db;Port=5432;Database=zero;Username=zero_app_login;Password=${ZERO_APP_PASSWORD:?}"
      # 継続管理を使う医療機関だけ、次の行の <医療機関コード> を書き換えて残す（5.4）。使わないなら消す。
      CareSupport__Sources__<医療機関コード>__Kind: zero
    ports: !override
      - "127.0.0.1:${ZERO_PORT:?}:8080"
  # 運用者のコマンドだけに使う。終わったら消える（run --rm）。
  operator:
    profiles: [operator]
    image: ${ZERO_IMAGE:?}
    user: "${ZERO_UID:?}:${ZERO_GID:?}"
    environment:
      <<: *care
      ASPNETCORE_ENVIRONMENT: LocalCompose
      ConnectionStrings__ZeroMigration: "Host=db;Port=5432;Database=zero;Username=zero_owner;Password=${ZERO_OWNER_PASSWORD:?}"
    volumes:
      - ${ZERO_MOVE_DATA:?}:/move
    restart: "no"
```

`~/zero-move/try.yaml`（予行の環境だけに重ねる。アプリを起動できず、外へも出られない）：

```yaml
services:
  app:
    deploy:
      replicas: 0
networks:
  default:
    internal: true
```

`~/zero-move/z`（環境を選んで `docker compose` を呼ぶ。作った後に `chmod 700 ~/zero-move/z`）：

```sh
#!/bin/sh
# 使い方：z <old|try|new> <docker compose の引数>
set -eu
dir=$(cd "$(dirname "$0")" && pwd)
name=$1
shift
case "$name" in
  old | new) ;;
  try) set -- -f "$dir/try.yaml" "$@" ;;
  *) echo "old・try・new のどれかを指定してください" >&2; exit 2 ;;
esac
project=$(sed -n 's/^ZERO_PROJECT=//p' "$dir/$name.env")
[ -n "$project" ] || { echo "$name.env に ZERO_PROJECT がありません" >&2; exit 2; }
ZERO_UID=$(id -u) ZERO_GID=$(id -g) ZERO_MOVE_DATA=$dir/data
export ZERO_UID ZERO_GID ZERO_MOVE_DATA
exec docker compose -p "$project" --env-file "$dir/$name.env" -f deploy/compose.yaml -f "$dir/move.yaml" "$@"
```

`~/zero-move/old.env`・`try.env`・`new.env`（作った後に `chmod 600`）：

```sh
ZERO_PROJECT=zero-new
ZERO_IMAGE=zero-release:<リリースの名前>
ZERO_PORT=8081
ZERO_ADMIN_PASSWORD=<openssl rand -hex 24 の出力>
ZERO_OWNER_PASSWORD=<別の値>
ZERO_APP_PASSWORD=<別の値>
```

- `try.env` と `new.env`：`ZERO_PROJECT` を `zero-try`・`zero-new` のように別の名前にする。パスワードは6つとも別の値にする。`deploy/compose.yaml` にある開発用の値は使わない。
- `old.env`：新しく作らず、**今動いている元の値**を書く。`ZERO_PROJECT` は `docker compose ls`、`ZERO_IMAGE` は 3.1 で調べる。
- 元と先が別の機械なら、`old.env` は元に、`try.env`・`new.env` は先に置く。

`operator` のコマンドは、最初に `Cannot load library libgssapi_krb5.so.2` と `Error: … No such file or directory` の2行を出す。使っていない認証方式の部品がないという表示で、**失敗ではない**。成否は、その後に出る日本語の文で見る。

### 2.2 引っ越しの記録を用意する

16節のひな形を写し、段ごとに書き込む。患者の氏名、パスワード、鍵は書かない。

## 3. 版をそろえる

**元と先は、同じコミットから作った ZERO にする。** 書き出しは「今の版の形」でしか書けないので、元が古いと、入らないデータがある（15節）。元が古ければ、先に元を更新して、診療で使えることを確かめてから引っ越す（更新の手順は M4-09）。

### 3.1 元で動いている版を調べる

```sh
docker ps --filter "label=com.docker.compose.project=<元のプロジェクト名>" --filter "label=com.docker.compose.service=app"
docker inspect --format '{{.Image}}' <上で出たコンテナの名前>
```

出た `sha256:…` を `old.env` の `ZERO_IMAGE` に書く。

### 3.2 先のイメージを作る

使うコミットは、main にあり、CI がすべて通ったものにする。作り方の正本は `release.md` 1節。

```sh
git fetch origin
git checkout <コミット>
scripts/release.sh build <リリースの名前> --since <前のリリースの名前か none>
scripts/release.sh check <リリースの名前>
```

できた `~/zero-releases/<リリースの名前>/` を先のサーバーに置き、次を打つ。元のサーバーも同じリリースから動いているなら、そのフォルダを写せばよい（作り直さない。OS の部品の版が変わりうる）。

```sh
cd ~/zero-releases/<リリースの名前>
sha256sum --check --strict SHA256SUMS
docker load -i image.tar
docker image inspect --format '{{.Id}} {{index .Config.Labels "org.opencontainers.image.revision"}}' zero-release:<リリースの名前>
jq -r '.commit, .imageId' release.json
jq -c '.tenantExport.writes, .database.migrations' data-formats.json
cd -
```

- `sha256sum` は、すべて `OK` と出ること。
- `docker image inspect` の `sha256:…` とコミットを、引っ越しの記録に書く。段10で、動いているものと照らす。コミットが `release.json` と同じであること。
- 作業コピーも、同じコミットにしておく（構成ファイルとマスタの一覧を、ここから読む）。

## 4. 先の環境を作る

```sh
docker volume ls --filter name=<先のプロジェクト名>
docker ps -a --filter name=<先のプロジェクト名>
~/zero-move/z new config --quiet
~/zero-move/z new run --rm app-migrate
```

1. 1・2行目で、見出しのほかに何も出ないこと。出たら、前に作った DB が残っている。別のプロジェクト名にする。
2. 最後に「移行しました。」と出ること。DB の利用者と表ができた。`pull access denied for zero-release` と出たら、先の機械にイメージがない。3.2 の `docker load` を打ってからやり直す（外から取ってこようとして断られただけで、何も作られていない）。

**アプリはまだ起動しない。** 医療機関も作らない（取り込みが作る。`--create-tenant` で作ると、取り込みが拒まれる）。

## 5. 元で確かめて書き留める

### 5.1 止まっている仕事を片付ける

| 見る所 | 片付けること | 残すとどうなるか |
| --- | --- | --- |
| 受付一覧と会計連携の画面（医事職員） | 未送信・送信の結果が不明のものを、送るか照会して終わらせる | 先では自動で送らない。使い始めた後に手で送る（12.4） |
| ［全職員の記録の下書き］（管理者） | 書きかけの記録を、書いた人が確定するか破棄する | 下書きのまま移る。書いた本人が先で続けられる |
| 申請（管理者） | 承認待ちの申請を、承認・却下・取り下げのどれかにする | 先では承認できない。出し直す |

### 5.2 引き継がれない設定を書き留める

次を `~/zero-move/settings.sql` に保存する。書き出しに入らない設定のうち、既定値から変えたものだけを出す。

```sql
with t as (select id from tenancy.tenant where code = :'code')
select 'auth.lockout_failure_count' as setting, lockout_failure_count::text as value
  from access.auth_setting where tenant_id in (select id from t) and lockout_failure_count is not null
union all
select 'auth.lockout_duration', lockout_duration_minutes::text
  from access.auth_setting where tenant_id in (select id from t) and lockout_duration_minutes is not null
union all
select 'auth.idle_lock_after', idle_lock_after_minutes::text
  from access.auth_setting where tenant_id in (select id from t) and idle_lock_after_minutes is not null
union all
select 'self_approval', self_approval::text
  from access.approval_policy where tenant_id in (select id from t) and self_approval
union all
select key, value::text
  from access.permission_setting where tenant_id in (select id from t) and value is not null
union all
select key, value::text
  from (select distinct on (key) key, value from audit.setting_change
         where tenant_id in (select id from t) order by key, revision desc) latest
 where value is not null
order by setting;
```

```sh
~/zero-move/z old exec -T db psql -U zero -d zero -v code=<医療機関コード> < ~/zero-move/settings.sql
```

出た行を、引っ越しの記録に書く（患者の情報は入らない）。`(0 rows)` なら、入れ直すものはない。入れ方は 12.1。**`self_approval` のほかに行が出たら、入れ直す方法（12.1）を、元を止める前に決めておく。** 変える画面がまだない。

### 5.3 比べる患者を選ぶ

3人以上を選び、患者番号と、画面に出ているものを紙に書き留める：氏名・生年月日、アレルギー、直近の確定した記録、処方、検査結果、次の予約。できるだけ、訂正した記録のある人、アレルギーが「なし（確認済み）」の人、継続管理の作業がある人を含める。この紙は患者の情報なので、診療録と同じに扱い、引っ越しが終わったら裁断する。

### 5.4 継続管理の連携元を確かめる

継続管理を使う医療機関だけ。連携元（患者をどこから読むか）の構成は、書き出しに**入らない**（ADR-0044）。元のアプリの構成から `CareSupport:Sources:<医療機関コード>` の値を書き留め、同じものを `move.yaml` に置く。

- `Kind` が `zero`（本体）なら、患者番号も一緒に移るので、同じ患者を指す。
- **`zero` でないときは、先が、元と同じ実体（同じ電子カルテの、同じ環境）を指すことを確かめる。** 患者番号の種類が同じでも実体が違うと、別の人の氏名と電話番号が出る（HZ-313）。取り込みでは見つけられない。段12の比べで、作業のある患者を全員、元の一覧と比べる。今の ZERO に、実在の連携元につなぐ部品はない。

## 6. 予行：使い捨ての環境へ取り込んでみる

拒まれる理由（マスタの版、古い食い違い）に、元を止める前に気づくための段。元は動かしたままでよい。**予行の写しにも全患者の情報が入る。**

### 6.1 元から書き出す

```sh
~/zero-move/z old run --rm --no-deps operator --export-tenant <医療機関コード> /move/try-export
```

`--no-deps` を必ず付ける（付けないと、元の DB に初期化と移行がかかる）。「書き出しました。」と出ること。件数が1行ずつ出る。患者の情報は出ない。

元と先が別の機械なら、`data/try-export` を暗号化された経路（ssh など）で先の `~/zero-move/data/` へ写す。書き出した側と写した側の両方で次を打ち、同じ値であることを確かめる。

```sh
sha256sum ~/zero-move/data/try-export/manifest.json
```

ほかのファイルの壊れは、取り込みが目録の値と照らして見つける。

### 6.2 形の版とマスタの版を確かめる

```sh
jq '.formatVersion, .producer.migrations' ~/zero-move/data/try-export/manifest.json
jq -c '[.kind, .source, .version]' ~/zero-move/data/try-export/orders/master_reference.ndjson
grep '"version"\|"source"' src/Modules/Zero.Modules.Orders/Masters/*.json
```

- マスタ（医薬品・用法・病名・検査）の中身は、書き出しに入らない。出典と版の名前だけが入り、先の ZERO が同じ版を持っていなければ、取り込みは拒まれる（ADR-0039、HZ-310）。
- 1行目の形の版は、今は 39。元と先が同じコミットなら、食い違わない。
- 2行目に出た出典と版が、**すべて** 3行目に出ること。種類も合わせて見る（版の名前は種類どうしで重なる）：`disease` は `…-disease-master-…`、`lab` は `…-lab-master-…`、`drug`（医薬品）と `usage`（用法）は `zero-fictional-master-…` のファイル。なければ、その版を持つ ZERO のコミットで 3.2 からやり直す。版の名前を書き換えて通さない（確定した処方の読み方が変わる。HZ-309）。

### 6.3 取り込む

```sh
~/zero-move/z try run --rm app-migrate
~/zero-move/z try run --rm --no-deps operator --import-tenant /move/try-export
```

- 「取り込みました。」と出れば、8節の表で知らせを読む。9節の比べも、`new` を `try`、`move-export` を `try-export` に読み替えて行い、手順に慣れておく。読み替えた比べで違いが出たら、本番でも出る。元を止める前に調べる。
- 「拒みました」と出たら、ファイル・行・規則の符号が出る。**元はまだ止めない。** `tenant-export.md` で符号を引き、原因を直して 6.1 からやり直す。

予行の環境では、アプリを起動しない。自動の送信はアプリの中で動くので、起動しなければ何も送られない。`try.yaml` は、誤って起動しようとしても動かず、外へも出られないようにする二重の守りである。

### 6.4 消す

```sh
~/zero-move/z try --profile app down --volumes
rm -r ~/zero-move/data/try-export ~/zero-move/data/check-export
docker volume ls --filter name=<予行のプロジェクト名>
docker ps -a --filter name=<予行のプロジェクト名>
```

`--profile app` を付ける（付けないと、初期化と移行のコンテナが残る）。最後の2行で、見出しのほかに何も出ないこと。

**元と先が別の機械なら、元にも予行の書き出しが残っている。元でも消す**（全患者の情報が入っている）：

```sh
rm -r ~/zero-move/data/try-export
```

**`check-export` を残すと、9節の書き出しが「空でないフォルダ」として断られる。**

拒まれてやり直すときは、ここで消さなくてよい。取り込みは失敗すると何も残さないので（#1634）、6.1 で書き出し直したら、6.3 の2つ目のコマンドを同じ DB で打ち直せる（古い `try-export` は先に消す）。一度取り込めた後にもう一度試すときは、ここで消してから始める。

## 7. 元を止めて無効にし、書き出す

診療が終わり、全員がログアウトしてから行う。

```sh
~/zero-move/z old run --rm --no-deps operator --deactivate-tenant <医療機関コード>
~/zero-move/z old stop app
docker ps --filter "label=com.docker.compose.project=<元のプロジェクト名>" --filter "label=com.docker.compose.service=app"
```

1. 「医療機関を無効にしました。」と出ること。ログインと、自動の送信の対象から外れる。
2. 3行目に、コンテナが1つも出ないこと。アプリを複数動かしているなら、全部止める。**同じ環境を使うほかの医療機関も、書き出しが終わるまで止まる。** 先に知らせておく。

今の `--export-tenant` は、有効な医療機関しか書き出せない。そこで、**アプリを止めたまま、書き出す間だけ有効にする**。アプリが動いていなければ、有効でも、誰も書けず、何も送られない。

```sh
~/zero-move/z old run --rm --no-deps operator --activate-tenant <医療機関コード>
~/zero-move/z old run --rm --no-deps operator --export-tenant <医療機関コード> /move/move-export
~/zero-move/z old run --rm --no-deps operator --deactivate-tenant <医療機関コード>
~/zero-move/z old exec db psql -U zero -d zero -c "select code, status from tenancy.tenant"
```

- 最後の行で、この医療機関が `inactive` であること。**ここを確かめるまで、元のアプリを起動しない。** 書き出しに失敗したときも、無効に戻してから原因を調べる。
- 書き出しID と、`sha256sum ~/zero-move/data/move-export/manifest.json` の値を、記録に書く。別の機械なら、6.1 と同じに写して照らす。
- 元にほかの医療機関があれば、ここで `~/zero-move/z old start app` で再開する。なければ、止めたままにする。

書き出しの後に、元で何も書かれていないことを確かめる：

```sh
~/zero-move/z old exec db psql -U zero -d zero -c "select count(*) as after_export from audit.audit_entry a join tenancy.tenant t on t.id = a.tenant_id where t.code = '<医療機関コード>' and a.occurred_at > (select max(occurred_at) from audit.audit_entry e where e.tenant_id = a.tenant_id and e.action = 'tenant_export')"
```

`0` であること。0 でなければ、書き出しに入っていない操作がある。書き出しをやり直す（前の `move-export` は消す）。使い始める直前（12.3）にも、もう一度打つ。数えるのは監査に残る操作（ログイン、患者を開く、書き込み）で、`--activate-tenant`・`--deactivate-tenant` は監査に残らないので、運用の記録に日時と実行した人を書く。

**別の方法を採らなかった理由**：「送信の設定を止めるだけで、医療機関は有効のまま」だと、受付と記録は続き、書き出しに入らない。止めた設定そのものも先へ移り、先で自動の処理が止まったままになる。

## 8. 先へ取り込む

```sh
~/zero-move/z new run --rm --no-deps operator --import-tenant /move/move-export
```

「取り込みました。」と、段7と同じ書き出しID が出ること。**この時点で、先の医療機関は有効になる。** アプリは、比べが終わるまで起動しない。

出た知らせを読む：

| 知らせの規則 | すること |
| --- | --- |
| `care.source_not_configured` | `move.yaml` の継続管理の行がないか、コードが違う（5.4）。直す。取り込みはやり直さなくてよい |
| `care.key_system_differs` | 連携元の構成が元と違う。直すまで段10へ進まない |
| `care.source_identity_not_verified` | 継続管理を使っていれば必ず出る。12.2 で比べる |
| `reception.appointment_encounter_cancelled` | 「受診済み」の予約の受付が取り消されている。元のとおりなので、そのままでよい |
| `…_not_in_export` で終わるもの | 書き出しが古い版。**引っ越しでは止める**（15節） |
| `billing_link.submitted_without_ledger` | 同上 |

うまくいかないとき：

| 出たもの | 先の DB | すること |
| --- | --- | --- |
| 「何も書いていません」 | 変わっていない | 原因を直して、同じコマンドを打つ |
| 「取り消しました」 | 変わっていない（取り込みの記録だけが残る） | 規則の符号を `tenant-export.md` で引き、原因を直して、同じ DB で同じコマンドを打つ |
| 「コミットの結果が分かりません」 | 全部入ったか、何も入っていないか | 同じコマンドをもう一度打つ。入っていれば「この書き出しは取り込み済みです」と出て何も変わらず、入っていなければ取り込む |
| 「この書き出しは取り込み済みです」 | 入っている | 9節へ進む |
| 「別の書き出しが入っています。この書き出しは入っていません」 | **別の書き出し**が入っている | 出た書き出しID を段7の控えと照らす。**そのまま使い始めない**（最後の記録が欠けていることがある） |
| 「`--bootstrap-db` をもう一度流してください」 | 変わっていない | この版より前に初期化した DB。`~/zero-move/z new run --rm app-migrate` をもう一度打つ（初期化も一緒に動く）。その後、同じコマンドを打つ |
| 「幅を広げて取り込めます」 | 変わっていない | 元のサーバーの時計がずれていたと分かっているときだけ、`--clock-tolerance-minutes <10〜1440>` を足して打つ。「幅を…広げたので通りました」と出た行は、書いた職員と日付を1件ずつ確かめ、使った幅を運用の記録に書く（`tenant-import-retry.md` 7.3節） |

## 9. 件数・内容・職種を比べる

先からもう一度書き出し、2つの目録を比べる。目録には、データの種類ごとの件数と、中身の要約値（SHA-256。1文字でも違えば変わる）が入っている。

```sh
~/zero-move/z new run --rm --no-deps operator --export-tenant <医療機関コード> /move/check-export
jq -r '.files[] | [.path, .count, .sha256] | @tsv' ~/zero-move/data/move-export/manifest.json > ~/zero-move/data/old.tsv
jq -r '.files[] | [.path, .count, .sha256] | @tsv' ~/zero-move/data/check-export/manifest.json > ~/zero-move/data/new.tsv
wc -l ~/zero-move/data/old.tsv ~/zero-move/data/new.tsv
diff ~/zero-move/data/old.tsv ~/zero-move/data/new.tsv
```

行数が同じで、違いとして出てよいのは、次のファイルだけである。

| ファイル | 違う理由 | 中身の確かめ |
| --- | --- | --- |
| `access/user.ndjson` | 取り込みが、利用者の全員の資格情報の版を1つ進める。いつも出る | 下の1 |
| `audit/audit_entry.ndjson` | 元の監査は記録庫のままで、先の監査は取り込みの1件から始まる。いつも出る | 見ない（元の連鎖は、取り込みが確かめている） |
| `audit/chain_checkpoint.ndjson` | 同上。元で連鎖の区切りを作っていれば出る | 見ない |
| `access/staff_role_change.ndjson`・`billing_link/manual_resolution.ndjson` | 先で番号を振り直す。元の番号が1から欠けずに並んでいなければ出る。件数は同じ | 下の2・3 |
| `billing_link/auto_send_request.ndjson`・`auto_send_outcome.ndjson`・`auto_resend_stop.ndjson` | 終わっていない自動の送信があると、取り込みが「取り込んだので止めた」行を足す。件数は増えるだけ | 下の4 |

```sh
cd ~/zero-move/data
jq -c 'del(.credentialRevision)' move-export/access/user.ndjson > move-1.txt
jq -c 'del(.credentialRevision)' check-export/access/user.ndjson > check-1.txt
diff move-1.txt check-1.txt
jq -c 'del(.id)' move-export/access/staff_role_change.ndjson > move-2.txt
jq -c 'del(.id)' check-export/access/staff_role_change.ndjson > check-2.txt
diff move-2.txt check-2.txt
jq -c 'del(.seq)' move-export/billing_link/manual_resolution.ndjson > move-3.txt
jq -c 'del(.seq)' check-export/billing_link/manual_resolution.ndjson > check-3.txt
diff move-3.txt check-3.txt
diff move-export/billing_link check-export/billing_link
cd -
```

1〜3の `diff` は、何も出ないこと。4（最後の `diff`）は、`manual_resolution.ndjson` の違い（番号の振り直し。3で見たので除く）のほかは、何も出ないか、`auto_…` の3つに `>` で始まる行だけが出ること。`>` の行の受付は、使い始めた後に 12.4 で手で送る。

**ほかのファイルが1つでも出たら、使い始めない。** 14節で元へ戻し、原因を調べる。

職種は、`access/staff.ndjson`（職員ごとの今の職種）が違いに出ないことで、全員が同じだと分かる。人の目でも確かめるため、職種ごとの人数を記録に書く。

```sh
jq -r '.roles | sort | join("+")' ~/zero-move/data/check-export/access/staff.ndjson | sort | uniq -c
```

`old.tsv`・`new.tsv` と、2つを比べた `diff` の出力を、引っ越しの記録に付ける（件数と要約値だけで、患者の情報は入らない）。`move-1.txt`・`check-1.txt` などの6つは、職員の氏名が入るので、ここで消す。

```sh
rm ~/zero-move/data/move-1.txt ~/zero-move/data/move-2.txt ~/zero-move/data/move-3.txt
rm ~/zero-move/data/check-1.txt ~/zero-move/data/check-2.txt ~/zero-move/data/check-3.txt
```

## 10. アプリを起動し、正しい版かを確かめる

```sh
~/zero-move/z new up -d app
docker ps --filter "label=com.docker.compose.project=<先のプロジェクト名>" --filter "label=com.docker.compose.service=app"
docker inspect --format '{{.Image}} {{index .Config.Labels "org.opencontainers.image.revision"}}' <上で出たコンテナの名前>
curl -sS http://127.0.0.1:<ZERO_PORT>/healthz
jq '.producer.migrations' ~/zero-move/data/check-export/manifest.json
```

1. コンテナは1つだけであること。
2. `sha256:…` とコミットが、**3.2 で記録した値と同じ**であること。違えば、別のイメージが動いている。`z new stop app` で止め、`new.env` の `ZERO_IMAGE` を直してやり直す。
3. `{"status":"alive"}` が返ること。
4. 移行の一覧が、`move-export/manifest.json` のものと同じであること。

［システムの状態］の画面や `api/system/status` の版（`1.0.0`）では確かめられない。どのコミットから作っても同じ値が出る。

アプリは 127.0.0.1 だけに開いている。**診療所からの入口は、12.3 が終わるまで先へ向けない。**

## 11. 管理者を戻し、職員を再発行する

取り込んだ職員は、パスワードと認証アプリが消えていて、誰もログインできない。

### 11.1 管理者を、運用者が1人ずつ戻す

管理者の**全員**を、本人が目の前にいるときに戻す。画面で、管理者どうしが戻し合わない（1人が全員分の鍵を持てるため）。

```sh
~/zero-move/z new run --rm --no-deps operator --reissue-imported-admin <医療機関コード> <利用者ID>
```

1. 本人がパスワードを打つ（画面には出ない）。
2. `otpauth://` の行が**1度だけ**出る。本人が認証アプリに登録する（アプリの「手で入力」に、`secret=` の後ろから `&` の前までを入れる）。
3. 最後の行の「連鎖の番号」と「日時」を、実行した人・端末と一緒に引っ越しの記録に書く。監査には、誰が打ったかが残らない。
4. 端末の表示を消す（スクロールの記録も）。`--rm` を忘れたら、`docker ps -a` で探したコンテナを `docker rm` で消す。

使わない管理者（辞めた人など）は、戻さない。戻した管理者が、その人の［管理者］の職種を画面で外す。

### 11.2 管理者でない職員を、2人の管理者が分けて戻す

［職員の管理］で職員を選び、［職員を開く］。札「ログインに使うもの」で：

1. 1人目の管理者が［仮のパスワードを出す］。本人に伝える。
2. **2人目の管理者が**［認証アプリを登録する］。本人が QR コードを読み込み、6桁の数字が出たことを見る。
3. 本人がログインし、「いまのパスワード」に仮の値を、「新しいパスワード」に自分で決めた値を入れる。

同じ管理者が両方はできない（ボタンが押せず、「別の管理者が出します」と出る）。管理者が1人だけの医療機関では、1人で両方できる。

- 仮のパスワードには期限（24時間）がある。その日に来ない職員の分は、来た日に出す。
- 全員分を先に作らない。まず、12節の比べに要る医師・看護師・医事職員を1人ずつ戻す。

### 11.3 患者番号を確かめ、新しい患者を登録できるようにする

取り込んだ医療機関は、運用者が患者番号を確かめるまで、新しい患者を登録できない（登録の画面に「いまは、新しい患者を登録できません」と出る）。元で渡した番号が、先で別の人に付くのを防ぐため（HZ-319、`docs/specs/db-backup-restore.md` 6.3）。登録済みの患者の診療には影響しない。

```sh
jq -s 'map(.patientNumber) | max' ~/zero-move/data/move-export/patients/patient.ndjson
~/zero-move/z new run --rm --no-deps operator --confirm-patient-number <医療機関コード> --by <あなたの名前>
```

1. 1行目で、元で最後に渡した患者番号が出る。元を止めてから書き出したので、これより大きい番号は渡していない。診療所の控え（最後に作った診察券）の番号とも比べ、**控えのほうが大きければ、先へ進まない**（元を止めた後に登録した人がいる）。
2. 2行目の問いに答える。診察券：上の番号。戻した時点の後に刷った紙：「なし」。前に戻した環境：「なし」（この医療機関を前にも引っ越した・写しから戻したことがあれば、そのとき控えた番号）。患者が1人もいない医療機関は、3つとも「なし」。
3. 「新しい患者を登録できます」と出ること。最後に出る連番の本体を、引っ越しの記録に書く。次の患者の番号は、ここから 1000 ほど飛ぶ。

## 12. 設定を入れ、画面で比べて、使い始める

**12.3 を終えるまで、先の画面は比べるためだけに使う。記録を書かず、レセコンへは何も送らない。**

### 12.1 引き継がれないものの一覧

| 引き継がれないもの | 先での状態 | すること |
| --- | --- | --- |
| パスワード、認証アプリの鍵、ログイン中の状態 | 全員ログインできない | 11節 |
| 認証の設定：ロックまでの失敗の回数、ロックが続く時間、操作がないときのロックの時間 | 5回、30分、10分 | 5.2 で `auth.…` が出ていれば入れ直す（※） |
| 職種に許す操作（患者の登録、代行入力、処方箋の印刷） | どれも「なし」 | `staff.…` が出ていれば入れ直す（※） |
| 監査の設定：受付のない患者を開く理由を求める、目立つ閲覧を拾う条件 | 求めない、使わない | `audit.…` が出ていれば入れ直す（※） |
| 申請と承認を同じ人が行えるか | 別の人が行う | 管理者が本当に1人だけなら `--allow-self-approval`（`staff-accounts.md`）。2人以上なら、そのまま |
| 「安全設定を確かめた」記録 | まだ一度も確かめていない | ［安全設定の確かめ］に全部の設定と職員が出る。管理者が元の紙と比べ、［確かめたと記録する］ |
| 過去の監査ログ、ログインの履歴、権限がなくて断った記録、設定を変えた履歴 | 先では検索できない | 元の DB を消さずに保管する（13節） |
| マスタの中身のうち、記録が参照していない版 | 入らない | しない |
| 終わっていない自動の送信 | 止まっている | 使い始めた後に 12.4 |
| 承認待ちの申請 | 承認できない | 出し直す |
| アプリの構成（継続管理の連携元、会計連携の接続先、逆プロキシ、ログインの守り） | 先の構成ファイルの値 | 5.4。ほかの値も、元の構成と並べて同じにする |

※ **これらを変える画面は、まだない**（`staff-administration.md` 22節の12）。元でも API で変えたはずなので、同じ方法で入れる。職種に許す操作は、API で申請し、もう1人の管理者が［申請］で承認する。入れ終えたら、［安全設定の確かめ］の値と 5.2 の紙を比べる。

会計連携、継続管理、受付、検査・処方、文書、測定と問診の項目、記録のひな形、施設の情報の設定は、引き継がれる。

### 12.2 画面で比べる

医師がログインし、5.3 の紙と、先の画面を比べる。

1. 患者番号で開き、氏名・生年月日・アレルギーを見る。
2. ［過去の記録］で、記録・処方・検査結果の件数、日時、中身を見る。
3. 受付一覧から開いた診察の画面で、処方・検査結果・次回の目安を見る。「〇〇時点」の時刻と、待ち時間は違ってよい。
4. 継続管理を使う医療機関：［継続管理（対応候補）］を開くと、最初の抽出が動く。**「抽出の条件」に使っている条件が1つ以上あり、**「台帳の要確認」が 0件であること。1件でもあれば、その登録の患者を、連携元で読めないか、生年月日が合わない。5.4 の構成を直すまで使い始めない。「抽出の条件を1つも使っていない」と出るときは、連携元を読まないので、0件でも確かめたことにならない。登録した患者を全員、元の画面と比べる。作業のある患者の数人（連携元が `zero` でなければ**全員**）の、氏名・生年月日・患者番号を元の一覧と比べる。生年月日が同じ別の人は、ほかに見つける手段がない。

**1つでも違えば、使い始めない。** 14節で元へ戻す。

### 12.3 使い始める直前の確かめ

1. 元のアプリが動いていない（段7の `docker ps`）。元にほかの医療機関がいるなら、この医療機関が `inactive` である。
2. 段7の `after_export` が、まだ `0` である。
3. 9節の表・11.1 の番号・12.2 の結果が、記録に書いてある。
4. 先からレセコンへ、1件も送っていない。

4つともそろったら、診療所からの入口を先へ向ける。**ここから先は、元へ戻せない**（先で書いた記録が元にないため）。

### 12.4 使い始めた後：会計連携で、手で送る

会計連携を使う医療機関だけ。**12.3 を終えて使い始めてから行う。** 送った受付は元の台帳に残らないので、この後で元へ戻すと、元が同じ受付をもう一度送りうる（HZ-306）。医事職員が［受付一覧］と会計連携の画面を開き、未送信と「取り込んだので自動では送らない」ものを見る。**送る前に、レセコンの画面で、その受付がもう入っていないかを確かめる。** 入っていれば送らない。送った件数を記録に書く。

## 13. 片付ける

| もの | 扱い |
| --- | --- |
| `data/` の中の書き出しフォルダ（`move-export`・`check-export`。予行の `try-export` は 6.4 で消してある）。写したなら、元と先の両方 | 使い始めて、全員が記録を開けることを確かめたら消す。全患者の情報が入っている |
| 5.3 の紙 | 裁断する |
| `old.tsv`・`new.tsv`、引っ越しの記録 | 保管する |
| `new.env`・`move.yaml`・`z` | **消さない。** 先の環境の DB のパスワードと構成。次からの起動・更新にも使う |
| `settings.sql`・`try.env`・`try.yaml` | 消す |
| 元の DB（ボリューム）と `old.env` | **消さない。** 過去の監査ログとログインの履歴の正本。止めて、医療機関は無効のまま、暗号化されたディスクに置く。置く期間は本番前に決める |

```sh
rm -r ~/zero-move/data/move-export ~/zero-move/data/check-export
```

元と先が別の機械なら、`check-export` は先にだけある。元では次を打つ。

```sh
rm -r ~/zero-move/data/move-export
```

終わったら、両方の機械で `ls ~/zero-move/data` を打ち、`-export` で終わるフォルダがないことを確かめる。

## 14. 元へ戻す

使い始める前（12.3 を終える前）で、**先からレセコンへ1件も送っていないとき**だけ。送っていたら、元のアプリを起動しない（元が同じ受付をもう一度送りうる）。紙で続け、送った受付を書き留めて、扱いを決めてから動かす。

**先を止めてから、元を動かす。**

```sh
~/zero-move/z new run --rm --no-deps operator --deactivate-tenant <医療機関コード>
~/zero-move/z new stop app
~/zero-move/z old run --rm --no-deps operator --activate-tenant <医療機関コード>
~/zero-move/z old start app
```

取り込みの前・途中で止まったなら、1行目は「見つかりません」で終わってよい。元では、職員が今までのパスワードと認証アプリでログインできる。

やり直すときは、`~/zero-move/z new --profile app down --volumes` で先の DB を消し、`data/` の書き出し（別の機械なら元と先の両方）と、9節の6つのファイルを消して、4節から始める。やり直さないときも、原因を調べ終えたら消す。**前の書き出しを使い回さない**（元で診療を続けた分が入っていない）。

## 15. 古い版の書き出ししか残っていないとき

引っ越しでは使わない（3節。元を先に更新する）。元の環境が失われ、古い版の書き出しだけが残ったときの扱いを書く。

古い版（目録の `formatVersion` が39より小さい）には、その後に足した種類のデータが入っていない。取り込みは通り、知らせが出る。**知らせを読み飛ばすと、先の画面では「ない」ように見える。**

| 知らせ | 入っていないもの | 当たる版 | 元の画面か紙で確かめること |
| --- | --- | --- | --- |
| `orders.not_in_export` | 処方と病名 | 6以下 | 今の処方と病名 |
| `orders.disease_not_in_export` | 病名 | 7・8 | 今の病名 |
| `care.not_in_export` | 継続管理の台帳と作業 | 10以下 | 連絡を待っている患者 |
| `patients.insurance_not_in_export` | 保険 | 12以下 | 次の受診で保険を確かめる |
| `orders.lab_not_in_export` | 検査の指示と結果 | 15以下 | 結果を待っている指示、未確認の結果 |
| `orders.nutrition_request_not_in_export` | 栄養指導の依頼 | 15以下 | **管理栄養士がまだ受け付けていない依頼。** 1件ずつ出し直す（HZ-512） |
| `orders.lab_followup_not_in_export` | 検査結果への対応 | 16〜25 | 説明・再検の途中の患者 |
| `patients.background_not_in_export` | アレルギー・既往・他院の薬 | 30以下 | 全員。画面は「未確認」になる（「なし」には見えない）。次の受診で聞き直す |
| `billing_link.…` | 会計への送信の記録の一部 | `tenant-export.md` 14節 | レセコンの画面で、受付が入っているかを見てから送る |

この表にない種類のデータは、知らせが出ないことがある。版ごとの違いの正本は `tenant-export.md`。

手順：

1. 6.1 の後で、`jq .formatVersion` を見て、表の当たる行を紙に書き出す。
2. 元の画面か DB がまだ読めるなら、元を止める前に、右の列を1つずつ確かめて書き留める。**受け付けていない栄養指導の依頼は、［栄養指導の一覧］の「引き受け待ち」を全部書き留める。**
3. 使い始める前に、「何が入っていないか」を、診察する職員の**全員**に紙で渡して説明し、受け取った人の名前を記録に書く。
4. 2で書き留めたものを、先の画面で入れ直す。終わるまで、紙を診察室に置く。

### 15.1 決めたこと：古い版から取り込んだことを、職員の画面には出さない

`tenant-export.md` 30.10 の2で「M4 の手順書で決める」としていた点。今は画面に出さず、上の手順で伝える。

- 古い版の書き出しは、ふつうの引っ越しでは使わない。元を更新してから書き出すので、当たるのは元を失ったときだけである。その復旧はバックアップ（M4-01）で行う。
- いちばん害の大きいアレルギーは、画面が「未確認」と出す。「なし」には見えない。
- 比べた案：(a) 画面の上に、いつも帯を出す。消す条件（全患者で聞き直しが済んだ、など）が決めにくく、出続ける帯は読まれなくなる。(b) 患者ごとに「この項目は古い書き出しにない」と出す。正確だが、種類ごとに印の保存と画面が要り、今は使う場面がない。
- **見直す条件**：実在のデータを使い始めた後に、書き出しの形の版を初めて上げるとき。古い版の書き出しが、実在の患者の唯一の写しになりうるからである。そのときは (b) を先に考える。

## 16. 引っ越しの記録のひな形

患者の氏名、パスワード、鍵は書かない。

```text
医療機関コード：            実行した人：            立ち会った管理者：
日付：          元の診療を止めた時刻：        先で使い始めた時刻：

3   元のイメージ sha256：
    先のイメージ sha256：               コミット：
5.2 入れ直す設定（なければ「なし」）：
6   予行：  取り込み（通った／拒まれた。理由：          ）  かかった時間：
        try の DB と書き出しを消した（別の機械なら、書き出しは元と先の両方）：
7   --deactivate-tenant の日時：
    書き出しのための有効化の日時：        無効に戻した日時：
    書き出しID：                  manifest.json の sha256：
    元のアプリが0個：    元が inactive：    after_export：
8   取り込みの書き出しID（同じ）：        出た知らせ：
9   違いが出たファイル：
    職種ごとの人数：                  （old.tsv・new.tsv・diff を添付）
10  動いているイメージ sha256（3 の先と同じ）：
11  戻した管理者（利用者ID、監査の番号、日時、打った人、端末）：
    職種を外した管理者：
    患者番号の確かめ：答えた番号：          新しい連番の本体：          打った人：
12  設定を入れた：
    比べた患者の数：        違い：        台帳の要確認：    件
    使い始める直前：元のアプリが0個・inactive：    after_export：    先から何も送っていない：
    使い始めた後に手で送った受付の件数：
13  書き出しを消した（別の機械なら元と先の両方）：      紙を裁断した：      元の DB の置き場所：
```

## 17. これから書き足すこと

| 先に要るもの | 書き足す・変える段 |
| --- | --- |
| M4-05 書き出しの範囲（設定と履歴） | 5.2・12.1・13節。引き継がれないものが減る |
| M4-06 暗号化と署名 | 6.1・7節の運び方 |
| M4-07b 外から読み込んだマスタ | 6.2。先にマスタを入れる段 |
| M4-09 更新と戻し | 3節。元を更新する手順 |

## 18. なぞった記録

| 日付 | 場面 | 結果 |
| --- | --- | --- |
| 2027-01-02（#1633） | 1つの機械の上に、元・予行・先の3つの環境。コミット `d2128d5a8e2f`。架空の医療機関（患者39人、職員24人。うち管理者2人）で、CASE-01 を通した後に、4〜14節を書いたとおりに打った | 177ファイルのうち、違いは `access/user` と `audit/audit_entry` の2つだけ（利用者は資格情報の版のほかは同じ）。CASE-01 の患者の9つの画面（基本情報、過去の記録、受付一覧、診察とその5つの札）の文字が、読んだ時刻と待ち時間のほかは元と同じ |
| 2027-01-02（#1633） | 3.2・4・10節だけを、`scripts/release.sh build` で作ったイメージ（コミット `32354a8d5a07`）で打ち直した。上の回は、リリースの仕組みができる前の作り方のイメージだったため。データは取り込んでいない | `sha256sum` はすべて OK。`docker load` したイメージと、動いているアプリのコンテナの ID・コミットが、どちらも `release.json` と同じ。空の DB への移行とアプリの起動も通った。`docker load` を忘れると `pull access denied` で止まった |

わざと外して、止まること・見つかることも確かめた：予行の DB でアレルギーの文字を1つ変えた、1人の職種を変えた（どちらも9節の比べに出た）、無効のまま書き出した、同じ書き出しを2回取り込んだ（どちらも何も書かずに断られた）、予行の環境でアプリを起動した（起動しない）、元へ戻してログインした（`after_export` が 0 でなくなった）、先の台帳で1人の生年月日をずらした（「台帳の要確認」に1件出た）。

つまずいて直したところ：

- 片付けの `down` に `--profile app` がなく、止まったコンテナが残った（6.4）
- 予行の比べで作った `check-export` を消す手順がなかった（6.4）
- マスタの版の名前が種類どうしで重なり、どのファイルと照らすのか分からなかった（6.2）
- 継続管理の「台帳の要確認」は、抽出の条件を1つも使っていないと、いつも 0件と出る（連携元を読まないため）。0件だけを見て済ませるところだった（12.2）
- 引き継がれない設定を、画面から漏れなく書き留める方法がなかった。一覧が出る［安全設定の確かめ］は、一度確かめた後は差しか出さない。DB から出すことにした（5.2）
- 操作のたびに出る `libgssapi_krb5` の行が、失敗に見えた（2.1）

レビュー（PR #1654）の後に、手で送る段を使い始めた後（12.4）へ移し、消すコマンドを 6.4・9節・13節に足した。この順番と足したコマンドは、打ち直していない。

11.3（患者番号の確かめ。#1643）は後から足した。手順書としては打っていない。取り込んだ医療機関で同じコマンドを打つと登録できるようになることは、自動の試験（`tests/Zero.Api.Tests/Access/Issue1643ImportedClinicTests.cs`）が確かめている。

まだ確かめていないこと：`scripts/release.sh check`（3.2）をこの引っ越しの中で通すこと、別々の機械の間での引っ越し、複数の医療機関がいる環境、連携元が本体でない継続管理、終わっていない自動の送信があるときの9節と12.4、管理者が1人だけの医療機関、実際の量（数万人）でかかる時間、古い版の書き出し（15節）を使った場面。
