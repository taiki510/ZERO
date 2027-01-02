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
| 12 | 引き継がれない設定を入れ、画面で比べて、使い始める | **先で再開** |
| 13 | 片付ける | 先で続けている |

守ること：

1. **元を無効にしてから書き出す。** 書き出しの後に元で書いた記録は、先にない（HZ-305）。両方が動いていると、同じ受付をレセコンへ2回送りうる（HZ-306、#490）。
2. **元と先を、同時に使える状態にしない。**
3. **どの段でも、書いてあるとおりの結果にならなければ、次へ進まない。** 段12で使い始めるまでは、14節のとおり元へ戻せる。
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
ZERO_IMAGE=zero:<コミットの先頭12桁>
ZERO_PORT=8081
ZERO_ADMIN_PASSWORD=<openssl rand -hex 24 の出力>
ZERO_OWNER_PASSWORD=<別の値>
ZERO_APP_PASSWORD=<別の値>
```

- `try.env` と `new.env`：`ZERO_PROJECT` を `zero-try`・`zero-new` のように別の名前にする。パスワードは6つとも別の値にする。`deploy/compose.yaml` にある開発用の値は使わない。
- `old.env`：新しく作らず、**今動いている元の値**を書く。`ZERO_PROJECT` は `docker compose ls`、`ZERO_IMAGE` は 3.1 で調べる。
- 元と先が別の機械なら、`old.env` は元に、`try.env`・`new.env` は先に置く。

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

使うコミットは、main にあり、CI がすべて通ったものにする。

```sh
git fetch origin
git checkout <コミット>
git status --porcelain
git rev-parse HEAD
docker build -f deploy/Dockerfile --label org.opencontainers.image.revision=<コミットの40桁> -t zero:<コミットの先頭12桁> .
docker image inspect --format '{{.Id}} {{index .Config.Labels "org.opencontainers.image.revision"}}' zero:<コミットの先頭12桁>
```

- `git status --porcelain` は何も出ないこと。出たら、コミットにない変更がイメージに混ざる。
- 最後の行の `sha256:…` とコミットを、引っ越しの記録に書く。段10で、動いているものと照らす。

## 4. 先の環境を作る

```sh
docker volume ls --filter name=<先のプロジェクト名>
~/zero-move/z new config --quiet
~/zero-move/z new run --rm app-migrate
```

1. 1行目で何も出ないこと。出たら、前に作った DB が残っている。別のプロジェクト名にする。
2. 最後に「移行しました。」と出ること。DB の利用者と表ができた。

**アプリはまだ起動しない。** 医療機関も作らない（取り込みが作る。`--create-tenant` で作ると、取り込みが拒まれる）。

## 5. 元で確かめて書き留める

### 5.1 止まっている仕事を片付ける

| 見る所 | 片付けること | 残すとどうなるか |
| --- | --- | --- |
| 受付一覧と会計連携の画面（医事職員） | 未送信・送信の結果が不明のものを、送るか照会して終わらせる | 先では自動で送らない。手で送る（12.2） |
| ［全職員の記録の下書き］（管理者） | 書きかけの記録を、書いた人が確定するか破棄する | 下書きのまま移る。書いた本人が先で続けられる |
| 申請（管理者） | 承認待ちの申請を、承認・却下・取り下げのどれかにする | 先では承認できない。出し直す |

### 5.2 引き継がれない設定を書き留める

10節の下の表ではなく、**12.1 の表**の項目を、元の画面から書き留める。元を止めた後は画面で見られない。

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
jq -c '[.kind, .source, .version, .publishedOn, .isCurrent]' ~/zero-move/data/try-export/orders/master_reference.ndjson
grep -n '"version"\|"source"' src/Modules/Zero.Modules.Orders/Masters/*.json
```

- マスタ（医薬品・用法・病名・検査）の中身は、書き出しに入らない。出典と版の名前だけが入り、先の ZERO が同じ版を持っていなければ、取り込みは拒まれる（ADR-0039、HZ-310）。
- 2行目に出た出典と版が、**すべて** 3行目に出ること。なければ、その版を持つ ZERO のコミットで 3.2 からやり直す。版の名前を書き換えて通さない（確定した処方の読み方が変わる。HZ-309）。

### 6.3 取り込む

```sh
~/zero-move/z try run --rm app-migrate
~/zero-move/z try run --rm --no-deps operator --import-tenant /move/try-export
```

- 「取り込みました。」と出れば、8節の表で知らせを読む。9節の比べも、`new` を `try`、`move-export` を `try-export` に読み替えて行い、手順に慣れておく。
- 「拒みました」と出たら、ファイル・行・規則の符号が出る。**元はまだ止めない。** `tenant-export.md` で符号を引き、原因を直して 6.1 からやり直す。

予行の環境では、アプリを起動しない。自動の送信はアプリの中で動くので、起動しなければ何も送られない。`try.yaml` は、誤って起動しようとしても動かず、外へも出られないようにする二重の守りである。

### 6.4 消す

```sh
~/zero-move/z try down --volumes
rm -r ~/zero-move/data/try-export
docker volume ls --filter name=<予行のプロジェクト名>
```

最後の行で、何も出ないこと。拒まれてやり直すときも、ここから始める（今の取り込みは、途中で失敗すると無効の医療機関が残り、同じ DB ではやり直せない。#1634 の後は、同じ DB でやり直せる）。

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

`0` であること。0 でなければ、書き出しに入っていない操作がある。書き出しをやり直す。使い始める直前（12.4）にも、もう一度打つ。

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
| `care.source_identity_not_verified` | 継続管理を使っていれば必ず出る。12.3 で比べる |
| `reception.appointment_encounter_cancelled` | 「受診済み」の予約の受付が取り消されている。元のとおりなので、そのままでよい |
| `…_not_in_export` で終わるもの | 書き出しが古い版。**引っ越しでは止める**（15節） |
| `billing_link.submitted_without_ledger` | 同上 |

うまくいかないとき：

| 出たもの | 先の DB | すること |
| --- | --- | --- |
| 「何も書いていません」 | 変わっていない | 原因を直して、同じコマンドを打つ |
| 「取り消しました」「取り込み先の DB を作り直して」 | 無効の医療機関が残る | `~/zero-move/z new down --volumes` で消し、4節からやり直す（先にほかの医療機関がいるときは、消さない。作業を止め、14節で元へ戻す） |
| 「コミットの結果が分かりません」 | 分からない | 同上 |
| 「有効にできませんでした」 | 入っている | 出た案内のとおり `--activate-tenant` |

> この表は #1634（`docs/specs/tenant-import-retry.md`）の実装で変わる。その後は、失敗しても同じ DB で同じコマンドを打ち直せる。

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

（なぞった結果で埋める）

**ほかのファイルが1つでも出たら、使い始めない。** 14節で元へ戻し、原因を調べる。

職種を、人ごとに比べる：

（なぞった結果で埋める）

`old.tsv`・`new.tsv`・`diff` の出力を、引っ越しの記録に付ける（件数と要約値だけで、患者の情報は入らない）。
