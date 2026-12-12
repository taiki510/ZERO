# GitHub の REST の応答を、本物の gh の --json と同じ名前・形の項目にする（scripts/cloud/gh-path/gh。#675）。
# 入力は1件分の記録：REST の PR（pulls）か Issue（issues）のオブジェクトに、別に読んだものを足したもの
#   _comments（issues/N/comments）・_reviews（pulls/N/reviews）・_files（pulls/N/files）・_commits（pulls/N/commits）・
#   _runs（actions/runs?head_sha=…）
# 呼び出し側が $fields（項目名の配列）と $repo（owner/name）を渡す。

def upper_or_empty: if . == null then "" else ascii_upcase end;

# GraphQL の Bot の login には [bot] が付かない（REST には付く）
def plain_login: if . == null then "" else sub("\\[bot\\]$"; "") end;

# PR・Issue の作成者。gh は Bot を app/<名前> と書き、is_bot を付ける
def author_of:
  if . == null then null
  elif .type == "Bot" then {id: (.node_id // ""), is_bot: true, login: ("app/" + (.login | plain_login)), name: ""}
  else {id: (.node_id // ""), is_bot: false, login: .login, name: (.name // "")}
  end;

def labels_of: [(.labels // [])[] | {id: (.node_id // ""), name, description: (.description // ""), color: (.color // "")}];

def milestone_of:
  if .milestone == null then null
  else {number: .milestone.number, title: .milestone.title, description: (.milestone.description // ""), dueOn: .milestone.due_on}
  end;

def assignees_of: [(.assignees // [])[] | {id: (.node_id // ""), login, name: ""}];

def comment_of:
  {id: (.node_id // ""), author: {login: (.user.login | plain_login)}, authorAssociation: (.author_association // "NONE"),
   body: (.body // ""), createdAt: .created_at, includesCreatedEdit: (.updated_at != .created_at),
   isMinimized: false, minimizedReason: "", reactionGroups: [], url: (.html_url // ""), viewerDidAuthor: false};

def review_of:
  {id: (.node_id // ""), author: {login: (.user.login | plain_login)}, authorAssociation: (.author_association // "NONE"),
   body: (.body // ""), submittedAt: .submitted_at, includesCreatedEdit: false, reactionGroups: [], state: .state,
   commit: {oid: .commit_id}};

def commit_of:
  (.commit.message // "") as $m
  | ($m | split("\n")) as $lines
  | {oid: .sha, messageHeadline: $lines[0],
     messageBody: ($lines[1:] | join("\n") | sub("^\n+"; "")),
     committedDate: .commit.committer.date, authoredDate: .commit.author.date,
     authors: [{email: (.commit.author.email // ""), id: (.author.node_id // ""), login: (.author.login // ""), name: (.commit.author.name // "")}]};

# PR の本文の「Closes #N」などから、取り込むと閉じる Issue を作る。REST には closingIssuesReferences がないため。
# GitHub と同じ言葉（close・closes・closed・fix・fixes・fixed・resolve・resolves・resolved。大文字小文字を問わず、
# 後ろに : を置いてもよい）と、#N・owner/repo#N・https://github.com/owner/repo/issues/N の書き方を拾う。
# GitHub と同じく、コードの囲み（```…```）と `…` の中は見ない。拾うのはこのリポジトリの番号だけで、そのうち Issue で
# あるもの（gh pr の pr_extras が読んで ._closing_ok に入れる。PR の番号やない番号を拾わない）。
# 違い：GitHub の画面で手で結びつけたもの（本文にない結びつき）は拾えない。
def closing_candidates($repo):
  [ (.body // "")
      | gsub("```[\\s\\S]*?```"; "") | gsub("`[^`\n]*`"; "")
      | scan("(?i)(?<![A-Za-z0-9_])(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?):?[ \\t]*(?:#([0-9]+)|([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)#([0-9]+)|https://github\\.com/([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)/issues/([0-9]+))")
      | if .[0] != null then {r: $repo, n: .[0]}
        elif .[1] != null then {r: .[1], n: .[2]}
        else {r: .[3], n: .[4]} end
      | select((.r | ascii_downcase) == ($repo | ascii_downcase))
      | .n | tonumber ]
  | unique;
def closing_refs($repo):
  ($repo | split("/")) as $rp
  | (._closing_ok // []) as $ok
  | closing_candidates($repo)
  | map(. as $n | select($ok | index($n)))
  | map({id: "", number: ., url: "https://github.com/\($repo)/issues/\(.)",
         repository: {id: "", name: $rp[1], owner: {id: "", login: $rp[0]}}});

# ワークフローの実行（REST）を、statusCheckRollup の CheckRun の形にする。エージェントのトークンでは検査（check run）を
# 読めないので、ワークフローごとの最新の実行を1件として並べる（本物の gh はジョブごと）。
def rollup_of:
  [(._runs // []) | group_by(.name)[] | max_by([.created_at, .id])
   | {__typename: "CheckRun", name: .name, workflowName: .name, status: (.status | upper_or_empty),
      conclusion: (.conclusion | upper_or_empty), startedAt: (.run_started_at // .created_at),
      completedAt: (if .status == "completed" then .updated_at else "0001-01-01T00:00:00Z" end), detailsUrl: .html_url}];

def pr_state: if .merged_at != null then "MERGED" elif .state == "open" then "OPEN" else "CLOSED" end;

# 1件の PR の記録から、指定の項目を作る
def pr_fields($fields; $repo):
  . as $r
  | reduce $fields[] as $f ({};
      . + {($f): (
        if $f == "number" then $r.number
        elif $f == "id" then ($r.node_id // "")
        elif $f == "title" then $r.title
        elif $f == "body" then ($r.body // "")
        elif $f == "url" then $r.html_url
        elif $f == "state" then ($r | pr_state)
        elif $f == "author" then ($r.user | author_of)
        elif $f == "labels" then ($r | labels_of)
        elif $f == "assignees" then ($r | assignees_of)
        elif $f == "milestone" then ($r | milestone_of)
        elif $f == "headRefName" then $r.head.ref
        elif $f == "headRefOid" then $r.head.sha
        elif $f == "baseRefName" then $r.base.ref
        elif $f == "isDraft" then ($r.draft // false)
        elif $f == "isCrossRepository" then (($r.head.repo.full_name // "") != ($r.base.repo.full_name // ""))
        elif $f == "createdAt" then $r.created_at
        elif $f == "updatedAt" then $r.updated_at
        elif $f == "closedAt" then $r.closed_at
        elif $f == "mergedAt" then $r.merged_at
        elif $f == "closed" then ($r.state == "closed")
        elif $f == "mergeable" then (if $r.mergeable == true then "MERGEABLE" elif $r.mergeable == false then "CONFLICTING" else "UNKNOWN" end)
        elif $f == "mergeStateStatus" then (($r.mergeable_state // "unknown") | ascii_upcase)
        elif $f == "changedFiles" then $r.changed_files
        elif $f == "additions" then $r.additions
        elif $f == "deletions" then $r.deletions
        elif $f == "comments" then [($r._comments // [])[] | comment_of]
        elif $f == "reviews" then [($r._reviews // [])[] | select(.state != "PENDING") | review_of]
        elif $f == "files" then [($r._files // [])[] | {path: .filename, additions, deletions,
            changeType: ({added: "ADDED", removed: "DELETED", modified: "MODIFIED", renamed: "RENAMED", copied: "COPIED", changed: "CHANGED"}[.status] // (.status // "" | ascii_upcase))}]
        elif $f == "commits" then [($r._commits // [])[] | commit_of]
        elif $f == "closingIssuesReferences" then ($r | closing_refs($repo))
        elif $f == "statusCheckRollup" then ($r | rollup_of)
        else error("Unknown JSON field: \"\($f)\"") end)});

def issue_fields($fields; $repo):
  . as $r
  | reduce $fields[] as $f ({};
      . + {($f): (
        if $f == "number" then $r.number
        elif $f == "id" then ($r.node_id // "")
        elif $f == "title" then $r.title
        elif $f == "body" then ($r.body // "")
        elif $f == "url" then $r.html_url
        elif $f == "state" then ($r.state | ascii_upcase)
        elif $f == "stateReason" then ($r.state_reason | upper_or_empty)
        elif $f == "author" then ($r.user | author_of)
        elif $f == "labels" then ($r | labels_of)
        elif $f == "assignees" then ($r | assignees_of)
        elif $f == "milestone" then ($r | milestone_of)
        elif $f == "createdAt" then $r.created_at
        elif $f == "updatedAt" then $r.updated_at
        elif $f == "closedAt" then $r.closed_at
        elif $f == "closed" then ($r.state == "closed")
        elif $f == "comments" then [($r._comments // [])[] | comment_of]
        elif $f == "isPinned" then false
        else error("Unknown JSON field: \"\($f)\"") end)});
