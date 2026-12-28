# 外から取り込めるUXの知識と評価方法の材料（#846 の調査分）

- 確認日：2026-12-16（出典はすべてこの日に参照した。ただし [O1][O2][I1][I2][J1] は本文を読めず、検索結果の要約だけで確かめた。6節の各出典に書き分けた）
- 書いた担当：調査担当（researcher）
- 関連：#846、ADR-0047、`docs/specs/experience-design.md`、`docs/process/design-and-verification.md`

この報告は「外から取り込めるもの」の材料だけを扱う。ZERO の課題が実在するか、改善の優先順位、何を採用するかは決めない（画面設計担当が同時に分析している）。

## 1. 問いと結論

### 問い

1. #846 の「参考候補」の外部 Skill 4件（Design Skills、Design Agent Skills、Designer Skills Pack、UX Skills）は、それぞれ何をするもので、#846 の課題1〜5のどれに効きうるか。ライセンスは何か。読み込む・動かすものに、任意のコードの実行、ネットワーク通信、権限の要求があるか。ZERO の担当の定義（`.claude/agents/`）とスキル（`.claude/skills/`）に取り込めるか、取り込むならどの形か。
2. 医療・電子カルテのユーザビリティの評価の公開資料（NISTIR 7804 とその続編、ONC の認証基準、IEC 62366-1 / JIS T 62366-1、日本の資料）のうち、実際の利用者なしで（架空データと AI による評価で）使える部分と、使えない部分はどこか。

### 結論（要点）

- **4件とも、中身は Markdown の指示文と参考文書が中心で、プラグインとして入れても、フック・MCP サーバー（外部の道具を呼ぶ口）・`bin/` のような自動で動くものは、確かめた範囲では登録していない（Designer Skills Pack が引き込む別の4リポジトリは含まない）。** ただし、Design Agent Skills は Python の検査スクリプト（`verify.py`・`manage.py`）を、UX Skills は Node の導入用 CLI・シェルスクリプト・圧縮済みの配布物（`.tgz`）を同梱している。ZERO が使うのは文書だけで足り、これらは動かす理由がない。
- **ライセンス：** Design Skills・Design Agent Skills・Designer Skills Pack は MIT、UX Skills は CC0-1.0 と表示している。ただし UX Skills のうち16の Skill は、ライセンスの表示がない元（`tommyjepsen/awesome-ux-skills`）から取り込んだと自ら書いており、その部分は**ライセンス不明として取り込めない**。Designer Skills Pack のマーケットプレイスは別の4つのリポジトリのプラグインも引き込むが、その4つのライセンスは確かめていない。
- **ZERO への取り込み：** ZERO は #77（OQ-22）で「他の OSS のコードは参考にするだけで取り込まない」と決めており、Issue #77 で採った選択肢の本文は「公開の前、他の OSS の部品を取り込む判断の前に改めて決める」と、取り込む前の再判断を予告している。ライセンスと公開はオーナーが決める事項（`docs/process/authority.md` の区分3「OSSライセンス」）である。Skill の本文は担当の振る舞いを決める開発の仕組みの部品として働くので、**外部の文書を選んで写す形（B）やフォルダごと写す形は、この予告の「取り込む判断」に当たる見込みが高く、選ぶなら区分3の判断待ちが先に要る【推定】。** **考え方だけを ZERO の言葉で書き直す形（C）と取り込まない形（D）は、区分3に当たらないと見立てる【推定】。** どの形を採るかはまだ決まっていない。プラグインとしてそのまま入れる形は、担当の権限・関門（フック）の外から指示文が入りうる、更新で中身が変わる、医療に合わない一般の原則（下の 2.1.2）がそのまま効く、という点で材料としては不利な点が多い。なお、取り込み先の `.claude/skills/`・`.claude/agents/`・`.claude/settings.json` は関門のファイルで、そこを変えるには `gate-change-approved` ラベルと独立レビューが要る（2.1.4）。
- **課題との対応：** 課題4（設計の主張と確かめたことのずれ）には Design Agent Skills の「確かめていない状態について適合を主張しない」「試験の手順が既知の欠陥を見分けられるかを別に確かめる」という考え方が最も近い。課題2（代替案の比較）には Design Agent Skills の explore-design-directions と Designer Skills Pack の parallel-concepts が近い。課題1・3（専門知識・設計そのものの評価）には Design Skills の design-critique・interaction-design と UX Skills の evaluate（ヒューリスティック評価と認知的ウォークスルー）が近い。課題5（自動試験で分からない負担）には、UX Skills の fortify（正常な流れ以外の状態の洗い出し）や認知的ウォークスルーが、利用者なしで行える評価として近い。
- **医療の公開資料：** NISTIR 7804（2012）の EHR ユーザビリティ手順（EUP）は「①アプリケーションの分析 ②専門家による画面の評価 ③代表的な利用者による検証試験」の3段で、①②は利用者なしでも形を借りられるが、③（総括的な検証）は代わりがない。米国の認証（45 CFR 170.315(g)(3)）は、検証試験に機能ごとに10人以上の参加者を求める【要確認：検索結果の要約で確認。本文は未確認】。IEC 62366-1 も形成的評価と総括的評価を分け、総括的評価は代表的な利用者によるものとされる【要確認：規格の本文は有料で読んでいない】。**架空データと AI による評価は「形成的評価・専門家評価に相当するもの」に限られ、「利用者で確かめた」と書いてはならない。** 日本では、電子カルテのユーザビリティの評価に特化した公的な指針は見つけられなかった（不在の断定はしない）。

## 2. 調べたこと

### 2.1 外部 Skill 4件

調べ方：GitHub の API でリポジトリの情報・ファイルの一覧・主な文書を読んだ。リポジトリを手元に取得・実行はしていない。各リポジトリの確かめた版（既定のブランチの先頭のコミット）を出典の一覧に書いた。

#### 2.1.1 一覧

| 項目 | Design Skills | Design Agent Skills（DAS） | Designer Skills Pack | UX Skills |
| --- | --- | --- | --- | --- |
| リポジトリ | `cuellarfr/design-skills` [S1] | `vdigitaldesign/design-agent-skills` [S2] | `Owl-Listener/designer-skills` [S3] | `opentoolsorg/ux-skills` [S4] |
| ライセンスの表示 | MIT（LICENSE、plugin.json） | MIT（LICENSE、plugin.json） | MIT（LICENSE、各 plugin.json） | CC0-1.0（LICENSE、plugin.json）。ただし一部は出所のライセンス不明（下） |
| 規模 | 10 の Skill。各 Skill に本体と参考・ひな形・例 | 16 の Skill。Claude 用と Codex 用の版。参考文書を各 Skill に複製 | このリポジトリで 9 プラグイン・111 Skill・34 コマンド。全体で 273 Skill（他のリポジトリから引き込む） | 1 つの Skill に 33 のコマンド文書と、7 つのサブエージェントの定義 |
| 作成・最終更新（GitHub の表示） | 2026-03-19 作成、2026-09-30 更新 | 2026-10-28 作成、2026-12-10 更新（版 0.1.8） | 2026-03-07 作成、2026-11-30 更新 | 2026-07-17 作成、2026-10-30 更新 |
| 自動で動くもの（フック、MCP、`bin/`） | 見当たらない | 見当たらない（plugin.json に該当の欄なし） | 見当たらない（確かめたプラグインの plugin.json に該当の欄なし） | `hooks/banner.sh` はあるが、自動で読み込まれる `hooks/hooks.json` はない（推定：登録されない） |
| 同梱の実行物 | なし（`index.html` は紹介ページで、エージェントは読まない） | `verify.py`（各 Skill に複製）、`manage.py`。Python の標準ライブラリだけで、読んだ範囲ではネットワークの通信なし。パッケージの検査・組み立て用 | `scripts/` の Python（作者側の CI 用）。リポジトリへの投稿の安全検査（外部リンク・導入コマンド・MCP 設定・隠し文字・隠しコメントの検出）を持つ | Node の導入 CLI（`~/.claude` などに書き込む）、`build.sh`、`release.sh`、`ux-skills-1.2.0.tgz`（圧縮された配布物） |
| サブエージェントの定義 | なし | なし | なし | 7 件。例：`vigil` は `tools: … WebSearch, WebFetch, Skill` を持つ |

出典：[S1]〜[S4] の README、LICENSE、`.claude-plugin/plugin.json`、ファイルの一覧。

#### 2.1.2 中身と、課題1〜5への効き方（推定）

課題の番号は #846 の「背景と課題」の1〜5（1 専門知識と設計判断、2 上流の設計への関与、3 設計そのものの評価、4 設計目標と実際の検証のずれ、5 評価の範囲）。効き方は文書を読んだうえでの**推定**で、効果は確かめていない。

**Design Skills [S1]**

- 中身：UX 調査、デザイン批評（ニールセンの10のヒューリスティック、UX の法則、情報設計、文言の評価を9段で行う枠組み）、アクセシビリティ監査（WCAG 2.2）、ジャーニーマップ、デザインシステム、UX 戦略、インタラクション設計（状態の一覧、誤りの防止の6段階、取り消しの型）、デザインの運用と受け渡し、UX ライティング、見た目の仕上げ。本体は単独で読め、参考文書は必要なときに読む作り（README の「Skill Architecture」）。
- 効きうる課題：1（専門知識を名前の付いた原則で参照する）、3（ヒューリスティック評価の型）、5の一部（状態の一覧で、失敗・復旧の状態を洗う）。
- 注意：「確認のダイアログより取り消しがほぼ常に良い。すぐ削除して10秒間の取り消しを出す」という指示がある（`skills/interaction-design/references/error-prevention.md`「Undo Instead of Confirmation」）。ZERO の安全の決まりは、取り返しのつかない重い操作（記録・指示の確定、訂正、取消、会計連携の送信など）では、確かめの画面で対象の患者と確定・送信される内容の全体を出してから実行するとし、取消は理由つきで記録に残す（`docs/specs/ui-guidelines.md` 5節、UI-2-6、UI-5-7）。ただし同じ文書は「When Confirmation IS Appropriate」の節で、取り消せない操作や影響が大きい操作には確認を認めており、確認そのものを否定してはいない。食い違いは「既定で取り消しに寄せる」という傾きと、何を「取り消せる」と分類するかにある。たとえば ZERO では、検査結果を「確認済み」にすると一覧から消えて見落としにつながるので、確かめの画面で患者と結果の中身を出す（UI-5-1、UI-5-9）。この操作を、一般の文脈の「すぐ取り消せる軽い操作」と分類して、取り消しの表示で確かめを代える傾きをそのまま当てると、こうした操作の確かめを省く方向に働き、#846 の課題1で懸念されている「医療安全を損なう適用」になりうる【推定】。元の文書は医療の記録の扱いには触れていない。
- 注意：README は「既存の書籍と枠組みから作った」と書く。参考文書には他社のデザインシステム（IBM Carbon、Shopify Polaris など）の値の表がある。それぞれの元の権利は確かめていない【要確認】。

**Design Agent Skills（DAS）[S2]**

- 中身：課題の枠付け（frame-design-task）、既存の資料から前提を復元（reconstruct-design-context）、画面の監査（audit-design-surface）、既存の部品の再利用の判断、代替案の比較（explore-design-directions：見た目だけの違いでなく、操作の構造・情報の階層・状態と復旧の型・密度などで違う2〜3案を作り、各案の失敗・権限・復旧の状態を書く）、人の決定の記録、設計の契約（design contract）の作成と事前の検証、実装の適合の確認（verify-design-implementation）、知識の保守。入口の design-router が、変更の重さに応じて経路を選ぶ（既存の決まりで答えが決まる小さな直しは短い受け渡しで済ませ、重い手順を課さない）。
- 効きうる課題：
  - 4：verify-design-implementation は「観察していない状態について適合を主張しない」「確かめた要求ごとに、要求の参照・観察結果・証拠の場所・環境・方法・限界を残す」と書く。参考文書 `executable-acceptance.md` は、試験の手順が「許される違いを通し、既知の欠陥を落とせるか」を、実装の適合とは別の結論として確かめるよう求め、「実行していないものは合格ではない」と書く。#779 の V-03（求めたのは見出しと最初の2行、試験は見出しだけ）のような、主張と確かめの範囲のずれを見つける考え方に最も近い。
  - 2：explore-design-directions（代替案の比較）。重さに比例させる設計（router）は、#846 の「工程を増やすこと自体を目的としない」に合う。
  - 3：「観察・提案・承認・実装・確認済み」を区別する考え方（`references/authority-and-status.md`、`docs/how-das-works.md`）。
- 注意：DAS は「重要な設計の選択は人が決める」ことを前提にしている（`how-das-works.md`「Preserve authority」）。ZERO は、オーナーに日常の設計判断を求めない（CLAUDE.md、`docs/process/authority.md`）。取り込むなら、「人の決定」を ZERO の決裁（区分1・2の担当の判断と独立レビュー）に読み替える必要がある。そのまま使うと、オーナーへの確認を増やす方向に働きうる。
- 注意：作者の SECURITY.md は「DAS の指示は実行時の安全の境界にならない。使う道具の権限を見直すこと」と書く。
- 注意：文書は抽象度が高く、独自の用語（Design Work Packet、canon、effectivity など）が多い。そのまま読み込ませると、担当の文脈の量を増やす【推定】。

**Designer Skills Pack [S3]**

- 中身：1つの Skill が1〜5KB 程度の短い文書で、数が多い。調査（ペルソナ、インタビュー、ユーザビリティ試験の計画）、インタラクション（誤りの扱い、フォーム、状態機械、認知の法則：ヒックの法則、ミラーの法則など）、UI、試作と試験（ヒューリスティック評価、並行案 parallel-concepts、案の選択 concept-selection）、視覚の批評（情報の密度、視覚の階層）、設計の理由の書き方（design-rationale）。
- 効きうる課題：1（原則の短い要約が多い）、2（parallel-concepts は「見た目でなく、利用者のすることが違う案」を求め、取り返しがつかなくなる点（commitment point）の違いを案の軸に挙げる）、3（ヒューリスティック評価、重さの段階 0〜4）。
- 注意：critique-information-density は、情報が多すぎる画面を問題とし、段階的に見せる（progressive disclosure）ことを勧める。#846 の課題1が懸念する「業務上必要な情報密度を損なう」方向に働きうる。
- 注意：ヒューリスティック評価の Skill 自身が「評価者は3〜5人が理想」「実際の利用者の試験と組み合わせる」と書く。AI 1体の評価で代えられるとは書いていない。
- 注意：マーケットプレイスの定義（`.claude-plugin/marketplace.json`）は、同じ作者の別の4つのリポジトリ（`ux-pgm-skills`、`design-leadership-skills` など）からもプラグインを引き込む。その4つのライセンスと中身は確かめていない【要確認】。
- 良い点：作者側の CI に、投稿の安全検査（外部リンクの許可制、導入コマンド、MCP 設定、隠し文字、隠しコメント、利用者に隠れて動く指示の検出）がある（`scripts/check-contribution-safety.py` の説明文。作者自身が「判定ではなく仕掛け線」と書いている）。

**UX Skills [S4]**

- 中身：問題の枠付け（strategize、intent）、調査（investigate）、ジャーニー、情報設計（organize）、文言（articulate）、評価（evaluate：ヒューリスティック評価、認知的ウォークスルー、問題のある型の検出、作業の成否の分析、優先度 P0〜P3）、正常な流れ以外の状態の洗い出し（fortify：空・読み込み中・失敗・初回・中断など）、アクセシビリティ（include）、指標（measure）、実装への受け渡し（specify）、AI 製品の設計（ai-* の6件）。7つのサブエージェントの定義を同梱。
- 効きうる課題：3・5（evaluate の認知的ウォークスルーは、手順を知らない利用者が各段階で次の操作に気づけるかを問う方法で、手順を知った自動試験では分からない「発見しやすさ」を、利用者なしで部分的に見る手段になりうる）、5（fortify：中断と再開、失敗からの復旧の状態を洗う）。
- 注意（ライセンス）：CREDITS.md によると、33のうち16は `ghaida/intent`（CC0-1.0。GitHub の表示でも CC0-1.0）、16は `tommyjepsen/awesome-ux-skills` から「適応して」入れた。後者のリポジトリには GitHub のライセンスの表示がなく、ファイルの一覧にもライセンスのファイルがない。CREDITS.md は「再配布するときは帰属を示して」と書いており、全体を CC0 とする表示と食い違う。**後者の16件（ai-* の6件、craft、cognitive-load-conversion、double-diamond、empathy-mapping、feature-prioritization、general-design-review、like-wish-what-if、persuasive-ux、ux-personas、ux-storyboard）は、ライセンス不明として取り込めない。** 前者の16件（evaluate、fortify、include、journey、organize、articulate など）は、元の `ghaida/intent` が CC0-1.0 と表示している。
- 注意（出所）：README と plugin.json は `princepal9120/ux-skills` を指す。API で `princepal9120/ux-skills` を引くと `opentoolsorg/ux-skills` が返る（名前の変更か移管と推定）。package.json の版（2.0.0）と plugin.json の版（1.2.0）が食い違う。スター数は0。
- 注意（実行物）：導入 CLI（`npx ux-skills install`）は `~/.claude` などに書き込む。圧縮済みの配布物（`.tgz`）は中身を読んでいない。サブエージェント `vigil` などは WebSearch・WebFetch を持つ。
- 注意：「persuasive-ux」（説得の UX）は、医療の記録の画面の目的とは合わない【推定】。

#### 2.1.3 安全性（任意コードの実行、ネットワーク、権限）

Claude Code の仕組みとして、次のことが公式文書で確かめられる。

- Skill はフォルダの中にスクリプトを同梱でき、`allowed-tools` の欄で「呼ばれた間、許可を求めずに使える道具」を広げられる。公式文書は「リポジトリに入っている Skill の `allowed-tools` を、そこで Claude Code を動かす前に見直すこと」と警告している [C1]。
- Skill の本文に `` !`コマンド` `` を書くと、Skill を読み込む前にシェルのコマンドが動く（許可の規則の確かめは受ける）[C1]。
- プラグインは、Skill・コマンド・サブエージェントのほか、フック、MCP サーバー、LSP サーバー、常駐の監視（monitors）、`bin/` の実行ファイルを持てる。`bin/` は Bash の道具の PATH に入る [C2]。
- サブエージェントの定義に `skills` の欄を書くと、その Skill の全文が起動時に読み込まれる [C1]。

4件について確かめたこと：

- 読んだ SKILL.md（Design Skills の design-critique・accessibility-audit、DAS の design-router・explore-design-directions・verify-design-implementation、Designer Skills Pack の critique-information-density・heuristic-evaluation・parallel-concepts、UX Skills の evaluate・fortify）の冒頭の欄には、`allowed-tools`、`hooks`、`` !` `` の記述はなかった。全ファイルは読んでいない（GitHub のコード検索で `allowed-tools` を探したが0件で、索引の有無は確かめていない）。
- 4件とも、確かめた plugin.json にフック・MCP・LSP・監視の欄はなく、既定の場所（`hooks/hooks.json`、`.mcp.json`、`bin/`）のファイルもファイルの一覧になかった。この「4件」は4つのリポジトリそのものだけで、Designer Skills Pack のマーケットプレイスが `git-subdir` で引き込む別の4つのリポジトリは含まない（中身を確かめていない【要確認】）。marketplace.json の記述からは、引き込み元のコミットを固定していないように見える【推定】。
- 確かめていない項目：plugin.json の `commands` に付けられる許可の欄（コマンドごとの `allowedTools` など）の有無は、各プラグインについて見ていない【要確認】。取り込む前に確かめる項目に加える。
- Design Skills のアクセシビリティの参考文書は、`npm install --save-dev eslint-plugin-jsx-a11y` と `npx playwright test` の手順を例に挙げる（`references/testing-tools-and-techniques.md`）。担当がこれに従うと依存部品を足すことになり、ZERO の決まり（依存部品の追加は理由をPRに書く、版を固定する）に当たる。
- ZERO の作業の仕組みから見た危うさ（推定）：
  - プラグインとして入れると、指示文の本体はリポジトリの外（Claude Code のプラグインの置き場）にある。入れ方で関門との関係が変わる。
    - リポジトリの `.claude/settings.json`（`enabledPlugins` などの欄）で有効にする場合：`.claude/settings.json` は関門のファイル（`scripts/protected-paths.regex`）なので、有効にする時点の変更は `gate-guard` に検知され、`gate-change-approved` と独立レビューを通る。ただし版を固定しなければ、その後のプラグインの更新は ZERO のPRに差分が出ず、レビューを通らずに担当の振る舞いを変える。
    - 端末の利用者の設定の範囲で入れる場合：最初から ZERO の関門とレビューの外になる。
  - 外部の指示が ZERO の決まりと食い違うとき（上の「取り消しで確認を代える」、DAS の「人が決める」など）、どちらに従うかが担当の解釈に任される。
  - 文書を `.claude/skills/` に写す形なら、ZERO のPRとレビューを通るので、上の2点は避けられる。ただし `.claude/skills/` は関門のファイルなので、置くたび・直すたびに `gate-change-approved` と独立レビューが要る（CLAUDE.md「必ず守ること」3）。また写すことはライセンスと #77 の扱い（下の 2.1.4）に触れる。

#### 2.1.4 ZERO の仕組みに取り込めるか、取り込む形の比較

ZERO の仕組み（確かめた事実）：

- 担当は `.claude/agents/<役割>.md` で定義し、冒頭の欄に道具（`tools`）、使わない道具（`disallowedTools`）、モデル、作業コピーの分離（`isolation: worktree`）、担当ごとのフック（例：`qa.md` の `hooks`）を書いている。今は `skills` の欄を使う担当はない。
- スキルは `.claude/skills/<名前>/SKILL.md`（audit-cycle、browser、dev-app、maintenance-cycle、pm-cycle）。担当の定義が「道具」として読む場所を指している（例：ux-designer は dev-app と browser）。
- `.claude/settings.json` の WebFetch は許可したドメインだけに限られ、フック（`guard-webfetch.sh` など）が守る。
- #77（OQ-22）の決定：「非公開のまま進める。他の OSS のコードは参考にするだけで取り込まない。公開・ライセンスは公開の前に改めて決める」（`docs/status/decisions.md`、Issue #77 のオーナーの回答）。Issue #77 で採った選択肢Aの本文は「非公開のまま進める。他の OSS のコードは参考にするだけで取り込まない。公開の前、他の OSS の部品を取り込む判断の前に改めて決める」で、「決まらないと止まる作業」の欄にも「公開の前、他の OSS の部品を取り込む判断の前に答えがほしい」とある [Z1]。リポジトリにライセンスのファイルはまだない。
- 関門のファイル：`scripts/protected-paths.regex` は `.claude/settings.json`、`.claude/hooks/`、`.claude/agents/`、`.claude/skills/` を関門のファイルにしている。ここを変えるPRは CI の `gate-guard` に検知され、`gate-change-approved` ラベルと独立レビューが要る（CLAUDE.md「必ず守ること」3）。`docs/` の文書は関門の外である。

| 形 | 中身 | ライセンス・#77 との関係 | 安全・関門との関係 | 手間と保守 |
| --- | --- | --- | --- | --- |
| A. そのまま（プラグインとして入れる、またはフォルダごと写す） | 外部の全文が効く | フォルダごと写す形は、#77 で予告された「他の OSS の部品を取り込む判断の前に改めて決める」に当たる見込みが高く、区分3（OSSライセンス）の判断待ちが先に要る【推定】。写すなら MIT の著作権表示を残す義務がある。プラグインとして入れる形はリポジトリに本文が入らないが、外部の OSS の部品を開発の仕組みに組み込む判断なので、#77 の予告に当たりうる【推定】。UX Skills の一部は出所のライセンス不明で不可 | フォルダごと `.claude/skills/` に写すなら関門のファイル（`gate-change-approved` と独立レビュー）。プラグインは、リポジトリの `.claude/settings.json` で有効にするなら有効にする時点は関門を通るが、版を固定しなければその後の更新は ZERO のPRに出ない。端末の利用者の設定で入れるなら最初から関門の外。どちらでも医療に合わない原則がそのまま効く | 入れるのは楽。食い違いの解消が毎回の担当の解釈になる |
| B. 選んで写す（必要な文書だけ `.claude/skills/` に写し、ZERO 向けに直す） | 一部の文書の本文 | MIT・CC0 の部分ならライセンス上は可能（MIT は著作権表示と許諾文を残す）。ただし #77 で予告された「他の OSS の部品を取り込む判断の前に改めて決める」に当たる見込みが高く、選ぶなら区分3（OSSライセンス）の判断待ちが先に要る【推定】。MIT の表示をリポジトリに入れることは、公開の前に決めるライセンス（#77）の条件を先に作ることにもなる | `.claude/skills/` は関門のファイルで、置くたび・直すたびに `gate-change-approved` と独立レビューが要る。`docs/` に置く知識の文書なら関門の外 | 写した元の更新を追うかを決める必要がある。関門のレビューの手間がかかる |
| C. 考え方だけ写す（方法の名前と出典を挙げ、ZERO の言葉と ZERO の決まりで書き直す） | ZERO が自分で書いた文書 | 写さないので、ライセンスにも #77 の予告にも当たらず、区分3に当たらない【推定。書き直しが元の表現に近すぎないことが条件】 | `.claude/skills/` や担当の定義（`.claude/agents/`）に置く・`skills` の欄を足すなら関門のファイルで、`gate-change-approved` と独立レビューが要る（区分3ではない）。`docs/` に置く知識の文書なら関門の外。医療の安全の決まりと合わせて書ける | 書く手間がかかる。外部の更新には追従しない |
| D. 取り込まない（既存の指示の改善で足りるとする） | なし | 当たらない（区分3に当たらない） | 既存の担当の定義・スキルを直すなら、C と同じく関門のレビューが要る | なし |

材料として言えること（採用は決めない）：

- ライセンス不明の部分（UX Skills の awesome-ux-skills 由来の16件、Designer Skills Pack が引き込む他の4リポジトリ）は、どの形でも本文を写せない。
- A のうちプラグインとして入れる形は、ZERO の「関門を弱めない」「担当の権限と関門を迂回しない」と最も相性が悪い【推定】。
- A（フォルダごと写す・プラグインとして入れる）と B を選ぶなら、その段で PM が区分3（OSSライセンス）の判断待ちに積むのが安全な側である。C・D は区分1・2で進められる見込みだが、`.claude/` に置くなら関門の変更として独立レビューを受ける。採用はまだ決まっていないので、いま判断待ちを積む必要はない【推定】。
- C は、外部の方法の名前（ヒューリスティック評価、認知的ウォークスルー、状態の一覧、並行案、主張と証拠の対応づけ）自体は誰でも使える一般の知識であり、どの Skill からも材料を取れる。

### 2.2 医療・電子カルテのユーザビリティの評価の公開資料

#### 2.2.1 NISTIR 7804（2012）

- 題名：Technical Evaluation, Testing and Validation of the Usability of Electronic Health Records。2012-02-21 公開。DOI 10.6028/NIST.IR.7804 [N1]。
- 中身：EHR ユーザビリティ手順（EUP）。NIST の公表の記事では、3段の手順：アプリケーションがどう動くかの分析、専門家による評価（臨床の観点と人間工学の観点）、「代表的な利用者の集団が現実的な作業を行う」検証試験（総括的なユーザビリティ試験）[N1][N3]。目的は、利用者の操作の重大な誤り（critical errors）を、使い始める前に測って手当てすること [N3]。
- 付録の書式と試験の場面は、開発の現場が自分の医療の状況に合わせて変えて使える手引きとされている [N1]。
- 調べた範囲の限界：PDF の本文はこの環境でテキストを取り出せず、読めていない。専門家の評価の項目の一覧、参加者の人数の目安、誤りの分類（取り違え、モードの誤りなど）は【要確認】。検索結果の要約では、「誤ったモード（別のモードのつもりの操作）」の定義が NISTIR 7804 にあるとされたが、本文で確かめていない。

#### 2.2.2 NISTIR 7804-1（2015）

- 題名：Technical Evaluation, Testing, and Validation of the Usability of Electronic Health Records: Empirically Based Use Cases for Validating Safety-Enhanced Usability and Guidelines for Standardization。2015-10-07 公開。DOI 10.6028/NIST.IR.7804-1 [N2]。
- 要旨：患者安全に関わるユーザビリティの指針の実証の根拠と、検証試験の要件を示す。設計・評価・利用者の試験で使える現実的な利用場面（use case）を作った。5つの方法で人の作業のデータを集めた。指針は現場のデータから作り、3つの「重大な使用のリスク領域」を対象にする。「設計の悪い EHR で安全上重要な作業をすると患者安全が損なわれる」「システムを信頼できない利用者は危ない回避策に頼りやすい」と結論する [N2]。
- 3つのリスク領域の名前は、NIST の目録のページには書かれていない。検索結果の要約では「患者の識別情報を決まった場所に常に出す（取り違えの防止）」「誤った患者のカルテへの記入・指示を防ぐ手がかり」「一覧の中の不正確・古い・不適切な項目を見つけやすくする」とされた。**本文は読めておらず【要確認】**。ZERO の `docs/specs/ui-guidelines.md`（UI-3-1 の患者の帯、UI-3-7 の画面ごとの患者の表示）と重なる領域だと推定する。

#### 2.2.3 ONC の認証基準（米国）

- 45 CFR 170.315(g)(3)（安全性を高めた設計、safety-enhanced design）は、認証を受ける機能ごとに利用者中心の設計の過程を適用し、総括的なユーザビリティ試験を行って結果を出すことを求める。ONC の手引き（Certification Companion Guide）は、利用者中心の設計の過程を選ぶ参考として NISTIR 7742 と NISTIR 7804 を挙げ、試験の報告の書式として NISTIR 7742（EHR ユーザビリティ試験の報告書の書式）を挙げる。総括的な試験は、機能ごとに10人以上の参加者で行い、試験機関は参加者が想定の利用者を代表していることを確かめる（検索結果の要約による）[O1][O2]。
- 限界：eCFR と healthit.gov は、この環境の WebFetch の許可の一覧にないため、本文を直接読んでいない。上の人数の要件は**検索結果の要約によるもので【要確認】**。

#### 2.2.4 IEC 62366-1 と JIS T 62366-1、日本の行政の文書

- IEC 62366-1:2015（追補1:2020）は、製造業者が医療機器のユーザビリティを安全に関わる範囲で分析・仕様化・開発・評価する過程を定める [I1]。目次には、形成的評価の計画（5.7.2）、総括的評価の計画（5.7.3）、ユーザーインターフェースの設計中の形成的評価（5.8）、総括的評価（5.9）がある（VDE の試し読みの PDF による。検索結果の要約）[I2]。規格の本文は有料で読んでいない。定義と、総括的評価の参加者の要件は【要確認】。
- 日本では JIS T 62366-1 として取り込まれている。PMDA の「医療機器のユーザビリティについて」のページは、2022-09-30 の通知（薬生機審発0930第1号・薬生監麻発0930第1号「医療機器のユーザビリティエンジニアリングに係る要求事項に関する日本産業規格の改正の取扱いについて」）と、2023-08-10 の事務連絡（基本要件基準の適用に関する質疑応答集）を挙げる [P1]。通知の本文は PDF で、この環境では読めなかった。検索結果の要約では、基本要件第9条・第16条などに改正後の JIS を当て、経過措置は 2024-03-31 までとされる【要確認】。
- ZERO との関係：これらは医療機器（医療機器プログラムを含む）の製造販売の規制である。ZERO の電子カルテ本体は ADR-0007 と `docs/research/samd-feature-classification.md` で医療機器プログラムに当たらない形で作る方針なので、**電子カルテ本体には適合の義務はない【推定】**。一方、ADR-0007 は治療判断に踏み込む機能（目標未達の抽出、投与量の調整案、推奨治療の提示など）を「別の部品に分けて」架空のデータで作ることを認め、その公開・配布はオーナーが決める（区分3）としている（`docs/adr/0007-clinical-support-layer-and-samd-boundary.md`。2026-12-28 注記、#1353：このリポジトリは公開なので、コードを入れる前にオーナーの判断を受ける。ADR-0061）。分けた部品を公開・配布する場合は、医療機器プログラムとして基本要件基準を通して JIS T 62366-1 が当たりうるので、その判断（区分3）の時点で改めて確かめる。いまの時点では、考え方（形成的評価と総括的評価を分ける、使用に関わるリスクから評価の対象を選ぶ）を借りる材料である。
- 電子カルテのユーザビリティの評価に特化した日本の公的な指針は、今回の検索では見つけられなかった。2005年の厚生労働省の標準的電子カルテ推進委員会の資料に、安全な画面のための人間工学的な指針の検討が出てくる（検索結果の要約による。本文未確認）[J1]。JAHIS（保健医療福祉情報システム工業会）・日本医療情報学会の指針の有無は【要確認】。

#### 2.2.5 実際の利用者なしで使える部分と使えない部分

公開資料の考え方を、ZERO の制約（架空データ、AI の担当、実際の利用者による検証はできない）に当てた整理。どこまで当てはまるかは**推定**。

| 資料の要素 | 利用者なしで使えるか | 使える形・理由 |
| --- | --- | --- |
| アプリケーションの分析（EUP の第1段）：利用者・作業・環境・使用に関わるリスクの洗い出し | 使える | 公開資料と業務の一般知識で書ける。ZERO の `experience-design.md`（職種ごとの1日の流れ）と要求の利用場面がこれに当たる【推定】。【推測】の前提が混ざることは明記が要る |
| 専門家による評価（EUP の第2段）：ヒューリスティック評価、臨床と人間工学の観点の点検 | 一部使える | AI の担当が観点の一覧に沿って点検することはできる。ただし評価者は人間の専門家でなく AI で、複数の独立した評価者の効果（Designer Skills Pack の heuristic-evaluation も「3〜5人」と書く）は AI の複数の担当で同じだけ得られるかは分からない【未検証】 |
| 認知的ウォークスルー（手順を知らない利用者を想定し、各段階で次の操作に気づけるかを問う） | 一部使える | 架空データの画面で行える。「手順を知った自動試験では分からない発見しやすさ」を部分的に見る。ただし想定の利用者像は AI が作ったもので、実際の職員の知識や癖は反映されない |
| 状態の洗い出し（空・読み込み中・失敗・権限なし・中断と再開・誤りからの復旧） | 使える | 設計と実装の照合として行える。ZERO の画面の設計の「状態ごとの表示」と重なる |
| 設計の主張と確かめたことの対応づけ（DAS の「観察していない状態について適合を主張しない」など） | 使える | 利用者を必要としない。試験が主張の範囲を確かめているかは、文書と試験の照合で分かる |
| 重大な誤りのリスク領域の指針（NISTIR 7804-1 の3領域） | 使える（照合の観点として） | 指針と画面の照合は利用者なしで行える。指針の根拠は現場のデータで、ZERO が新たに現場のデータを得るわけではない |
| 代表的な利用者による総括的な検証試験（EUP の第3段、ONC の10人以上、IEC 62366-1 の総括的評価） | 使えない | 実際の利用者でなければ意味がない。AI による評価で代えたと書けない。将来の検証のための計画（作業の場面、合格の基準）だけは先に書ける |
| 試験の報告の書式（NISTIR 7742） | 一部使える | 報告の項目（方法・参加者・結果）の形は借りられる。参加者の欄は「AI の担当」と明記し、利用者の試験と混同しない |
| 主観の尺度（SUS など）、作業時間・誤りの率の測定 | 使えない（そのままでは） | 人の主観・実際の作業の測定。ZERO の caseMeter の手数・待ち時間の計測は、手順を知った自動の操作の測定であり、利用者の作業時間ではない |

## 3. 本プロジェクトへの影響

- #846 の受入条件2（UX の知識と方法を補う選択肢の比較）の材料：2.1.4 の表と、各 Skill の注意点。採用の判断は、課題の分析（画面設計担当）と合わせて行う。
- #846 の受入条件6（AI による評価と実際の利用者による検証を区別する）の材料：2.2.5 の表。担当の評価の記録に「利用者で確かめた」と書かない決まりを置くなら、根拠に使える。
- 安全の決まりとの食い違いの例（2.1.2 の Design Skills の取り消しの指示、Designer Skills Pack の情報の密度）は、外部の知識を取り込むときに「ZERO の安全の決まり（`ui-guidelines.md`）が外部の一般の原則より優先する」ことを、どこかに明記する必要を示す【推定】。
- 外部 Skill の本文を写す形（B、A のフォルダごと写す形）やプラグインとして入れる形を選ぶ場合は、#77（OQ-22）で予告された再判断に当たる見込みが高く、区分3の判断待ちが先に要る（下の4）。
- どの形でも、`.claude/skills/`・`.claude/agents/`・`.claude/settings.json` に置く変更は関門の変更になり、`gate-change-approved` と独立レビューが要る。手間の比較ではこれを含めて見積もる。
- 分けた診療支援の部品を将来公開・配布するときは、JIS T 62366-1 の当てはまりを改めて確かめる（2.2.4）。
- WebFetch の許可の一覧に、ONC（`healthit.gov`）、eCFR（`ecfr.gov`）、FDA（`fda.gov`）、ISO・IEC、W3C（`w3.org`、WCAG）はない。この分野をさらに一次資料で調べるなら、基盤担当のPRで追加する必要がある。

## 4. オーナーへの確認事項

- **（区分3「OSSライセンス」に当たる見込みが高い）外部の Skill の文書を MIT・CC0 の条件に従ってリポジトリに写す形（2.1.4 の B、A のフォルダごと写す形）や、プラグインとして開発の仕組みに組み込む形を選ぶか。** Issue #77 で採った選択肢は「他の OSS の部品を取り込む判断の前に改めて決める」と予告しており [Z1]、これらの形はその「取り込む判断」に当たると読むのが安全な側である【推定】。いまは採用が決まっていないので、判断待ちは積まない。B か A を選ぶ段になったら、PM が区分3として判断待ちに積む。考え方だけを ZERO の言葉で書き直す形（C）と取り込まない形（D）なら、この確認は要らない【推定】。
- 将来、ADR-0007 で別の部品に分けた機能を公開・配布する判断（区分3）のときに、JIS T 62366-1 などのユーザビリティの規制の当てはまりも合わせて確かめる（2.2.4）。今すぐの確認は要らない。

## 5. 未確認のまま残したこと

- NISTIR 7804・7804-1・7742 の本文（PDF のテキストをこの環境で取り出せなかった）：専門家評価の観点の一覧、参加者の人数の目安、誤りの分類、3つのリスク領域の正確な名前と指針の中身。
- 45 CFR 170.315(g)(3) と ONC の手引きの本文（許可の一覧の外）：参加者10人以上の要件は検索結果の要約による。
- IEC 62366-1 の本文（有料）：形成的評価・総括的評価の定義。FDA の人間工学の手引き（2016）の参加者の目安。
- PMDA の 2022-09-30 の通知の本文（PDF を読めなかった）：適用の条と経過措置。
- 日本の電子カルテのユーザビリティの評価の指針の有無（JAHIS、日本医療情報学会）。
- 外部 Skill の全ファイル：読んだのは各リポジトリの README・LICENSE・plugin.json と、上に名前を挙げた文書だけ。UX Skills の `.tgz` の中身、Designer Skills Pack が引き込む他の4リポジトリ、Design Skills の参考文書にある他社のデザインシステムの値の権利。
- 各プラグインの plugin.json の `commands` に付く許可の欄（`allowedTools` など）の有無と、Designer Skills Pack の引き込み元の版の固定の有無。
- 外部 Skill を実際に担当に読ませたときの効果（このリポジトリでは試していない。プラグインの導入もしていない）。
- WCAG 2.2 の自動で確かめられる部分と人の判断が要る部分の区別（W3C が許可の一覧の外）。

## 6. 出典の一覧（参照日はすべて 2026-12-16。検索結果の要約だけで確かめたものは各行に書いた）

外部 Skill（GitHub の API で読んだ。カッコ内は確かめたコミット）：

- [S1] Design Skills：https://github.com/cuellarfr/design-skills （`7e25e66e87f64f9d3dea22198f9e29937e7c48f5`）。README.md、CLAUDE.md、LICENSE、`.claude-plugin/plugin.json`、`skills/design-critique/SKILL.md`、`skills/interaction-design/references/error-prevention.md`、`skills/accessibility-audit/SKILL.md`、`skills/accessibility-audit/references/testing-tools-and-techniques.md`
- [S2] Design Agent Skills：https://github.com/vdigitaldesign/design-agent-skills （`865280056d22cc55d56337f8b8601240576f7d6b`）。README.md、SECURITY.md、`packages/claude/.claude-plugin/plugin.json`、`packages/claude/docs/how-das-works.md`、`packages/claude/skills/design-router/SKILL.md`、`packages/claude/skills/explore-design-directions/SKILL.md`、`packages/claude/skills/verify-design-implementation/SKILL.md`、`packages/claude/references/executable-acceptance.md`、`packages/claude/references/product-profile-and-tools.md`、`packages/claude/skills/design-router/verify.py`、`packages/claude/scripts/manage.py`
- [S3] Designer Skills Pack：https://github.com/Owl-Listener/designer-skills （`42241ae6e1f74a536a731923b4ea3ec24a3a6a43`）。README.md、LICENSE、`.claude-plugin/marketplace.json`、`interaction-design/.claude-plugin/plugin.json`、`visual-critique/skills/critique-information-density/SKILL.md`、`prototyping-testing/skills/heuristic-evaluation/SKILL.md`、`prototyping-testing/skills/parallel-concepts/SKILL.md`、`.github/safety-allowlist.txt`、`scripts/check-contribution-safety.py`
- [S4] UX Skills：https://github.com/opentoolsorg/ux-skills （`458cb849e75a99505f181ae1e57ee8dd8046a9d2`）。README.md、CREDITS.md、LICENSE、package.json、`.claude-plugin/plugin.json`、`hooks/banner.sh`、`skills/ux-skills/commands/evaluate.md`、`skills/ux-skills/commands/fortify.md`、`agents/vigil.md`
- [S5] UX Skills の出所：https://github.com/ghaida/intent （GitHub のライセンス表示 CC0-1.0）、https://github.com/tommyjepsen/awesome-ux-skills （ライセンスの表示なし、ファイルの一覧にライセンスのファイルなし）

Claude Code の公式文書：

- [C1] Skills：https://code.claude.com/docs/en/skills
- [C2] Plugin manifest reference：https://code.claude.com/docs/en/plugins-reference

医療・ユーザビリティの資料：

- [N1] NIST, NISTIR 7804：https://www.nist.gov/publications/nistir-7804-technical-evaluation-testing-and-validation-usability-electronic-health （DOI https://doi.org/10.6028/NIST.IR.7804）
- [N2] NIST, NISTIR 7804-1：https://www.nist.gov/node/764686 （DOI https://doi.org/10.6028/NIST.IR.7804-1）
- [N3] NIST の公表記事（2012-03）：https://www.nist.gov/news-events/news/2012/03/nist-releases-technical-guidance-evaluating-electronic-health-records
- [N4] NIST の著作権の案内：https://www.nist.gov/oism/copyrights （NIST のウェブの内容は、著作権の表示があるものを除き公の情報として配布・複写できるとし、出典の表示を求める。刊行物の著作権の扱いは書かれていない）
- [O1] ONC, Safety-enhanced design（試験の方法のページ）：https://healthit.gov/test-method/safety-enhanced-design （WebFetch の許可の一覧の外のため、検索結果の要約で確認）
- [O2] ONC, Certification Companion Guide §170.315(g)(3)（2018 年の版）：https://www.hhs.gov/guidance/sites/default/files/hhs-guidance-documents/2006094409-pm-g3ccg.pdf （同上、検索結果の要約で確認）
- [I1] ISO, IEC 62366-1:2015：https://www.iso.org/standard/63179.html （検索結果の要約で確認）
- [I2] IEC 62366-1:2015+AMD1:2020 の目次（VDE の試し読み）：https://www.vde-verlag.de/iec-normen/preview-pdf/info_iec62366-1{ed1.1}b.pdf （検索結果の要約で確認）
- [P1] PMDA「医療機器のユーザビリティについて」：https://www.pmda.go.jp/review-services/drug-reviews/about-reviews/devices/0050.html
- [J1] 厚生労働省 標準的電子カルテ推進委員会の資料（2005）：https://www.mhlw.go.jp/shingi/2005/03/dl/s0303-8b.pdf （検索結果の要約で確認。本文未確認）

ZERO の記録：

- [Z1] Issue #77（OQ-22）：https://github.com/taiki510/ZERO/issues/77 の本文（選択肢Aと「決まるまでの扱い」）と、オーナーの回答 https://github.com/taiki510/ZERO/issues/77#issuecomment-7331880317

ZERO の文書：`docs/status/decisions.md`（#77・OQ-22）、`docs/process/authority.md`、`docs/adr/0007-clinical-support-layer-and-samd-boundary.md`、`docs/specs/ui-guidelines.md`（5節、UI-5-1、UI-5-9 など）、`scripts/protected-paths.regex`、`.claude/agents/`、`.claude/skills/`、`.claude/settings.json`。
