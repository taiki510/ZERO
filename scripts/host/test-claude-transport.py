#!/usr/bin/env python3
"""Exercise the framed SSH transport without Claude credentials or network."""

import importlib.util
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import time
import unittest


TRANSPORT = Path(__file__).with_name("claude-transport.py").resolve()


class TransportTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.work = self.root / "work"
        self.work.mkdir()
        (self.work / ".zero-shared").touch()
        token = self.root / "token"
        token.write_text("dummy")
        fake = self.root / "claude"
        fake.write_text(
            f"#!{sys.executable}\n"
            "import json, os, sys\n"
            'with os.fdopen(int(os.environ["CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR"])) as fd:\n'
            "    token = fd.read()\n"
            'print(json.dumps([sys.argv[1:], sys.stdin.read(), token, os.environ.get("ZERO_AGENT_ID")]))\n'
        )
        fake.chmod(0o700)
        self.config = self.root / "config.json"
        self.config.write_text(json.dumps({
            "roots": [str(self.work)], "shared": str(self.work), "claude": str(fake),
            "token": str(token), "shell_prefix": "/usr/local/libexec/zero/claude-shell.sh"
        }))
        receiver = self.root / "receive-launch.py"
        receiver.write_text(
            "import importlib.util, sys\n"
            "from pathlib import Path\n"
            f"spec = importlib.util.spec_from_file_location('transport', {str(TRANSPORT)!r})\n"
            "transport = importlib.util.module_from_spec(spec)\n"
            "spec.loader.exec_module(transport)\n"
            "# The CLI stub does not use a system-mounted configuration profile.\n"
            "transport.trusted_profile = lambda config, cwd: Path.home()\n"
            "try:\n"
            "    sys.exit(transport.main())\n"
            "except (ValueError, TypeError, KeyError):\n"
            "    sys.exit(125)\n"
        )
        openssh = self.root / "ssh"
        openssh.write_text(
            '#!/bin/bash\ncase "${!#}" in\n'
            f'workspace) exec "{sys.executable}" "{TRANSPORT}" receive-shell "{self.config}" ;;\n'
            f'runtime) exec "{sys.executable}" -B "{receiver}" receive-launch "{self.config}" ;;\n'
            '*) exit 255 ;;\nesac\n'
        )
        openssh.chmod(0o700)
        self.env = {**os.environ, "HOME": str(self.root),
                    "PATH": f"{self.root}:{os.environ['PATH']}"}

    def run_transport(self, *args, data=b"", cwd=None):
        return subprocess.run([sys.executable, TRANSPORT, *args], input=data,
                              capture_output=True, env=self.env, cwd=cwd or self.work, timeout=10)

    def test_launch_keeps_arguments_and_stdin(self):
        self.env["ZERO_AGENT_ID"] = "agent-id"
        out = self.run_transport(
            "launch", "runtime", "5s", "-p", "quote ' and $(echo no)", "--model",
            "opus", "--effort", "high", data="試験\n".encode(),
        )
        self.assertEqual(out.returncode, 0, out.stderr)
        args, data, token, agent_id = json.loads(out.stdout)
        self.assertEqual(args[1], "quote ' and $(echo no)")
        self.assertIn("high", args)
        self.assertEqual(args[-2:], ["--setting-sources", "user"])
        self.assertEqual((data, token, agent_id), ("試験\n", "dummy", "agent-id"))

    def test_pm_cycle_receives_standing_documents(self):
        fake = self.root / "claude"
        fake.write_text(
            f"#!{sys.executable}\n"
            "import json, sys\n"
            "from pathlib import Path\n"
            "flag = '--append-system-prompt-file'\n"
            "given = Path(sys.argv[sys.argv.index(flag) + 1]).read_text() if flag in sys.argv else None\n"
            "print(json.dumps(given))\n"
        )
        docs = self.work / "docs/process"
        docs.mkdir(parents=True)
        (docs / "authority.md").write_text("決裁\n")
        (docs / "workflow.md").write_text("流れ\n")
        lessons = docs / "lessons.md"
        lessons.write_text("# 記録\n\n## 全員\n\n共通\n\n## PM\n\n### 小見出し\n\n進行\n\n## 画面\n\n表示\n")
        command = ("launch", "runtime", "5s", "-p", "/pm-cycle 実行方法=試験", "--model", "sonnet",
                   "--effort", "high")

        def given(*arguments):
            out = self.run_transport(*arguments)
            self.assertEqual(out.returncode, 0, out.stderr)
            return json.loads(out.stdout)

        self.assertIsNone(given(*command))
        self.env["ZERO_PM_CYCLE"] = "1"
        standing = given(*command)
        for text in ("決裁", "流れ", "共通", "進行"):
            self.assertIn(text, standing)
        self.assertNotIn("表示", standing)
        self.assertEqual(standing, given(*command))
        self.assertIsNone(given("launch", "runtime", "5s", "-p", "担当の指示"))
        # A document that cannot be trusted or read leaves the PM to read it itself.
        outside = self.root / "outside.md"
        outside.write_text("## PM\n外\n")
        lessons.unlink()
        self.assertIsNone(given(*command))
        lessons.symlink_to(outside)
        self.assertIsNone(given(*command))
        lessons.unlink()
        os.mkfifo(lessons)
        self.assertIsNone(given(*command))
        lessons.unlink()
        lessons.write_text("## 全員\n共通\n\n## PM\n進行\n")
        self.assertIn("進行", given(*command))
        docs.rename(self.root / "process")
        docs.symlink_to(self.root / "process")
        self.assertIsNone(given(*command))

    def test_worker_receives_the_documents_of_its_role(self):
        fake = self.root / "claude"
        fake.write_text(
            f"#!{sys.executable}\n"
            "import json, sys\n"
            "from pathlib import Path\n"
            "flag = '--append-system-prompt-file'\n"
            "print(json.dumps(Path(sys.argv[sys.argv.index(flag) + 1]).read_text() if flag in sys.argv else None))\n"
        )
        process = self.work / "docs/process"
        process.mkdir(parents=True)
        (process / "definition-of-done.md").write_text("完了の定義\n")
        (process / "design-and-verification.md").write_text("確かめの目安\n")
        workflow = process / "workflow.md"
        workflow.write_text("## チケット\n\n前置き\n\n### リスク区分\n\n区分の中身\n\n#### 例\n\n当てはめ\n\n"
                            "### ラベル\n\n札\n\n### 推奨と本番前の扱い（2026年12月）\n\n振り分け\n\n## 記録\n\n別の節\n")
        (process / "lessons.md").write_text(
            "## 全員\n共通\n\n## PM\n進行\n\n## バックエンドとDB\n表\n\n## 試験\n### 受入テスト\n細部\n\n## 画面\n表示\n")

        def given(role):
            out = self.run_transport("launch", "runtime", "5s", "-p", "--agent", role, "--effort", "high",
                                     data="指示".encode())
            self.assertEqual(out.returncode, 0, out.stderr)
            return json.loads(out.stdout)

        standing = given("code-reviewer")
        for text in ("完了の定義", "確かめの目安", "区分の中身", "当てはめ", "振り分け", "共通", "細部", "表示"):
            self.assertIn(text, standing)
        for text in ("前置き", "札", "別の節", "進行"):
            self.assertNotIn(text, standing)
        self.assertEqual(standing, given("code-reviewer"))
        self.assertIsNone(given("researcher"))
        self.env["ZERO_AGENT_RECHECK"] = "1"
        self.assertIsNone(given("code-reviewer"))
        del self.env["ZERO_AGENT_RECHECK"]
        # A renamed section leaves the worker to read the documents itself.
        workflow.write_text("### リスクの区分\n\n区分の中身\n")
        self.assertIsNone(given("code-reviewer"))

    def test_standing_documents_exist_in_this_repository(self):
        spec = importlib.util.spec_from_file_location("transport", TRANSPORT)
        transport = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(transport)
        repo = TRANSPORT.parents[2]
        for role, documents in {"pm": transport.PM_DOCUMENTS, **transport.ROLE_DOCUMENTS}.items():
            if role != "pm":
                self.assertTrue((repo / f".claude/agents/{role}.md").is_file(), role)
            self.assertIsNotNone(transport.standing_documents(repo, documents), role)
            for name, *headings in documents:
                text = (repo / name).read_text(encoding="utf-8")
                for heading in headings:
                    self.assertIsNotNone(transport.pick_sections(text, [heading]), f"{role}: {name} {heading}")

    def test_shell_carries_stdin_stdout_and_exit_status(self):
        out = self.run_transport("shell", 'cat; printf "%s" "$ZERO_PM_CYCLE"; exit 2', data=b"x")
        self.assertEqual((out.returncode, out.stdout), (2, b"x"))
        self.assertEqual(self.run_transport("shell", "true", cwd=self.root).returncode, 125)

    def test_git_wrapper_keeps_a_temporary_index_apart_from_the_real_one(self):
        # A caller that stages into a scratch index must never touch the real one (#1534).
        prefix = self.root / "claude-shell.sh"
        prefix.write_text(f'#!/bin/bash\nexec "{sys.executable}" "{TRANSPORT}" shell "$@"\n')
        prefix.chmod(0o700)
        text = TRANSPORT.with_name("claude-git.sh").read_text(encoding="utf-8")
        installed = "/usr/local/libexec/zero/claude-shell.sh"
        self.assertEqual(text.count(installed), 1)
        wrapper = self.root / "claude-git"
        wrapper.write_text(text.replace(installed, str(prefix)), encoding="utf-8")
        wrapper.chmod(0o700)

        def git(*args, **variables):
            env = {name: value for name, value in self.env.items() if not name.startswith("GIT_")}
            out = subprocess.run([wrapper, *args], cwd=self.work, env={**env, **variables},
                                 stdin=subprocess.DEVNULL, capture_output=True, timeout=10)
            self.assertEqual(out.returncode, 0, out.stderr)
            return out.stdout.decode()

        git("init", "-q")
        (self.work / "a.txt").write_text("a\n")
        scratch = str(self.root / "scratch 'index")
        git("add", "a.txt", GIT_INDEX_FILE=scratch)
        self.assertEqual(git("ls-files"), "")
        self.assertEqual(git("ls-files", GIT_INDEX_FILE=scratch), "a.txt\n")
        git("add", "a.txt")
        self.assertEqual(git("ls-files"), "a.txt\n")

    def test_shell_can_finish_with_caller_stdin_still_open(self):
        with subprocess.Popen(
            [sys.executable, TRANSPORT, "shell", 'printf "ready\n"'],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, cwd=self.work, env=self.env,
        ) as sender:
            try:
                self.assertEqual(sender.wait(timeout=5), 0)
                self.assertEqual(sender.stdout.read(), b"ready\n")
            finally:
                if sender.poll() is None:
                    sender.stdin.close()
                    sender.kill()

    def flaky_ssh(self, failures, before_exit=""):
        """Put an ssh in front of the working one that fails the first connections."""
        attempts = self.root / "attempts"
        (self.root / "ssh").rename(self.root / "ssh-ok")
        openssh = self.root / "ssh"
        openssh.write_text(
            f'#!/bin/bash\necho x >>"{attempts}"\n'
            f'if (( $(wc -l <"{attempts}") <= {failures} )); then\n'
            f'  {before_exit}\n  echo "Connection closed by 192.0.2.1 port 22" >&2\n  exit 255\nfi\n'
            f'exec "{self.root / "ssh-ok"}" "$@"\n')
        openssh.chmod(0o700)
        return lambda: len(attempts.read_text().splitlines())

    def test_refused_connection_is_retried_and_the_command_runs_once_with_its_stdin(self):
        attempts = self.flaky_ssh(1)
        out = self.run_transport("shell", "echo ran >>runs; cat; exit 2", data=b"hook input")
        self.assertEqual((out.returncode, out.stdout), (2, b"hook input"), out.stderr)
        self.assertEqual(attempts(), 2)
        self.assertEqual((self.work / "runs").read_text(), "ran\n")
        self.assertEqual(out.stderr.count(b"retrying"), 1)

    def test_connection_that_keeps_failing_still_fails(self):
        attempts = self.flaky_ssh(1000)
        out = self.run_transport("shell", "echo ran >>runs", data=b"hook input")
        self.assertEqual((out.returncode, out.stdout), (255, b""))
        self.assertGreater(attempts(), 1)
        self.assertFalse((self.work / "runs").exists())

    def test_request_that_may_have_been_delivered_is_not_retried(self):
        # One byte is enough: the sender cannot tell how far the request went.
        attempts = self.flaky_ssh(1000, before_exit="head -c 1 >/dev/null")
        self.assertEqual(self.run_transport("shell", "echo ran >>runs").returncode, 255)
        self.assertEqual(attempts(), 1)

    def test_command_exiting_255_runs_once(self):
        attempts = self.flaky_ssh(0)
        self.assertEqual(self.run_transport("shell", "echo ran >>runs; exit 255").returncode, 255)
        self.assertEqual(attempts(), 1)
        self.assertEqual((self.work / "runs").read_text(), "ran\n")

    def test_request_larger_than_the_pipe_is_delivered(self):
        out = self.run_transport("shell", f"cat; : {'x' * 100_000}", data=b"y")
        self.assertEqual((out.returncode, out.stdout), (0, b"y"), out.stderr)

    def test_launch_rejects_new_settings_sources(self):
        out = self.run_transport("launch", "runtime", "5s", "-p", "hello", "--settings", "{}")
        self.assertEqual(out.returncode, 125)

    def test_audit_requires_exact_tool_policy_and_settings_source(self):
        audit = self.work / "audit"
        audit.mkdir()
        config = json.loads(self.config.read_text())
        config["audit_root"] = str(audit)
        self.config.write_text(json.dumps(config))
        flags = ["--setting-sources", "", "--permission-mode", "dontAsk", "--permission-prompts",
                 "none", "--max-budget-usd", "15", "--output-format", "json", "--allowedTools",
                 "Read(./**)", "Grep(./**)", "Glob(./**)", "Bash(scripts/host/audit-gh.sh *)",
                 "--disallowedTools", "Edit", "Write", "NotebookEdit", "Read(~/.config/**)",
                 "Read(~/.claude/**)", "Read(~/.claude.json)", "Read(~/.ssh/**)", "Read(~/.local/**)",
                 "Read(~/.gitconfig)", "Read(~/ZERO/**)", "Read(./.git/**)"]
        command = ("launch", "runtime", "5s", "-p", "audit")
        self.assertEqual(self.run_transport(*command, *flags, cwd=audit).returncode, 0)
        self.assertEqual(self.run_transport(*command, *flags[2:], cwd=audit).returncode, 125)
        self.assertEqual(self.run_transport(*command, *flags[:-1], cwd=audit).returncode, 125)
        # The launcher names the model (#138). Nothing else may ride along with it.
        model = ("--model", "opus")
        self.assertEqual(self.run_transport(*command, *model, *flags, cwd=audit).returncode, 0)
        for bad in (("--model",), ("--model", "--verbose"), (*model, *model), (*model, "--verbose"),
                    ("--settings", "{}"), (*model, "--settings", "{}")):
            with self.subTest(bad=bad):
                self.assertEqual(self.run_transport(*command, *bad, *flags, cwd=audit).returncode, 125)
        self.assertEqual(self.run_transport(*command, *model, *flags[2:], cwd=audit).returncode, 125)
        self.assertEqual(self.run_transport(*command, *model, *flags[:-1], cwd=audit).returncode, 125)
        self.assertEqual(self.run_transport(*command, *flags, *model, cwd=audit).returncode, 125)
        # audit-cycle.sh retries without the model on exactly this line. The stub receiver hides it.
        (self.root / "ssh").write_text(
            f'#!/bin/bash\nexec "{sys.executable}" "{TRANSPORT}" receive-launch "{self.config}"\n')
        refused = self.run_transport(*command, "--model", "--verbose", *flags, cwd=audit)
        self.assertEqual(refused.returncode, 125)
        self.assertRegex(refused.stderr, rb"(?m)^Claude transport failed \(ValueError\) "
                                         rb"in receive-launch at claude_args:[0-9]+\.$")

    def test_usage_routing_prefers_available_runtime_and_keeps_reset(self):
        config = self.root / ".config/zero"
        config.mkdir(parents=True)
        state = self.root / ".local/state/zero"
        state.mkdir(parents=True)
        (config / "claude-runtimes").write_text("preferred\nstandby\n")
        probe = self.root / "probe"
        probe.write_text(
            '#!/bin/bash\n'
            'if [[ "$MODE" == reverse ]]; then\n'
            '  if [[ "$ZERO_CLAUDE_RUNTIME" == preferred ]]; then printf "stage=ok\\n"; exit 0; fi\n'
            '  printf "stage=stop\\nresume_at=210\\n"; exit 3\n'
            'fi\n'
            'if [[ "$ZERO_CLAUDE_RUNTIME" == standby && "$MODE" != exhausted ]]; then\n'
            '  printf "stage=ok\\n"; exit 0\n'
            'fi\n'
            'if [[ "$ZERO_CLAUDE_RUNTIME" == preferred && "$MODE" == capped ]]; then\n'
            '  printf "stage=stop\\nresume_at=310\\n"; exit 3\n'
            'fi\n'
            'if [[ "$ZERO_CLAUDE_RUNTIME" == standby ]]; then reset=210; else reset=310; fi\n'
            'printf "stage=wrapup\\nresume_at=%s\\n" "$reset"; exit 3\n'
        )
        probe.chmod(0o700)
        runtime_functions = TRANSPORT.with_name("claude-runtimes.sh")
        command = ['bash', '-c',
                   '. "$1"; zero_runtime_select "$2"; rc=$?; '
                   'printf "%s\\n%s\\n" "${ZERO_CLAUDE_RUNTIME:-}" "$zero_selected_usage"; exit "$rc"',
                   '_', runtime_functions, probe]
        available = subprocess.run(command, env={**self.env, "MODE": "available"},
                                   capture_output=True, check=True)
        self.assertEqual(available.stdout, b"standby\nstage=ok\n")
        self.assertEqual((state / "usage-check-preferred.kv").read_text(),
                         "stage=wrapup\nresume_at=310\n")
        exhausted = subprocess.run(command, env={**self.env, "MODE": "exhausted"},
                                   capture_output=True, check=False)
        self.assertEqual((exhausted.returncode, exhausted.stdout),
                         (3, b"\nstage=wrapup\nresume_at=210\n"))
        worker = state / "agents/20261215T000000Z-developer-123"
        worker.mkdir(parents=True)
        (worker / "meta").write_text(f"runtime=preferred\nstarted={int(time.time())}\n")
        command[2] = ('. "$1"; . "$3"; '
                      'zero_runtime_select "$2" zero_runtime_has_pending_action; rc=$?; '
                      'printf "%s\\n" "${ZERO_CLAUDE_RUNTIME:-}"; exit "$rc"')
        command.append(TRANSPORT.with_name("agent-status.sh"))
        deferred = subprocess.run(command, env={**self.env, "MODE": "capped"},
                                  capture_output=True, check=False)
        self.assertEqual((deferred.returncode, deferred.stdout), (5, b"\n"))
        (worker / "exit").write_text("0\n")
        selected = subprocess.run(command, env={**self.env, "MODE": "capped"},
                                  capture_output=True, check=True)
        self.assertEqual(selected.stdout, b"standby\n")
        (worker / "exit").unlink()
        (worker / "meta").write_text(f"runtime=standby\nstarted={int(time.time())}\n")
        failback = subprocess.run(command, env={**self.env, "MODE": "reverse"},
                                  capture_output=True, check=False)
        self.assertEqual((failback.returncode, failback.stdout), (5, b"\n"))
        self.assertEqual((state / "usage-check-standby.kv").read_text(),
                         "stage=stop\nresume_at=210\n")

    def test_account_settings_control_launch_and_both_usage_windows(self):
        config = self.root / ".config/zero"
        config.mkdir(parents=True)
        accounts = config / "claude-runtimes"
        accounts.write_bytes(b"# Accounts in priority order\r\n\r\n"
                             b"fixture-alpha on 5h=80/85 weekly=90/95\r\n"
                             b"fixture-beta on 5h=90/95 weekly=80/90 # standby\r\nlegacy")
        (config / "pm.env").write_text("ZERO_USAGE_LIMIT_5H=83\nZERO_USAGE_LIMIT_7D=92\n")
        calls = self.root / "calls"
        response = self.root / "usage"
        openssh = self.root / "ssh"
        openssh.write_text(f'#!/bin/bash\necho "${{!#}}" >>"{calls}"\ncat "{response}"\n')
        usage_check = TRANSPORT.parents[1] / "usage-check.sh"

        def usage(name, *args):
            env = {**self.env, "ZERO_CLAUDE_RUNTIME": name}
            return subprocess.run(["bash", usage_check, *args], env=env, capture_output=True, text=True)

        def probe(five, weekly):
            reset = int(time.time()) + 3600
            response.write_text(json.dumps({
                "type": "rate_limit_event", "rate_limit_info": {"unifiedWindows": {
                    "five_hour": {"utilization": five, "resetsAt": reset},
                    "seven_day": {"utilization": weekly, "resetsAt": reset},
                }},
            }) + "\n")

        summary = usage("", "--accounts")
        self.assertEqual(summary.returncode, 0, summary.stderr)
        self.assertEqual([line.split() for line in summary.stdout.splitlines()[1:]], [
            ["fixture-alpha", "on", "80/85%", "90/95%"], ["fixture-beta", "on", "90/95%", "80/90%"],
            ["legacy", "on", "83/98%", "92/98%"],
        ])
        self.assertFalse(calls.exists())

        probe(0.85, 0.70)
        first = usage("fixture-alpha", "--kv")
        self.assertEqual(first.returncode, 3, first.stderr)
        self.assertIn("stopped_by=five_hour\n", first.stdout)
        self.assertEqual(usage("fixture-beta", "--kv").returncode, 0)
        self.assertEqual(usage("fixture-beta", "--audit").returncode, 3)
        probe(0.70, 0.80)
        second = usage("fixture-beta", "--kv")
        self.assertEqual(second.returncode, 3, second.stderr)
        self.assertIn("stage=wrapup\n", second.stdout)
        self.assertIn("paused_by=seven_day\n", second.stdout)
        self.assertEqual(usage("fixture-alpha", "--kv").returncode, 0)

        accounts.write_text("fixture-alpha off 5h=80/85 weekly=90/95\nfixture-beta off weekly=80/90\n")
        calls.unlink()
        self.assertEqual(usage("fixture-alpha", "--kv").returncode, 6)
        self.assertEqual(usage("fixture-beta", "--audit").returncode, 6)
        attempted_launch = subprocess.run([
            "bash", "-c", '. "$1"; zero_claude timeout 5s claude -p hello',
            "_", TRANSPORT.with_name("load-env.sh"),
        ], env={**self.env, "ZERO_CLAUDE_RUNTIME": "fixture-alpha"}, capture_output=True)
        self.assertEqual(attempted_launch.returncode, 125)
        self.assertFalse(calls.exists())

        for bad_row in ("fixture-beta of", "fixture-beta on 5h=90/80", "fixture-beta on weekly=090/95", "fixture-beta on 5h=1/101",
                        "fixture-beta on weekly=70/80 weekly=80/90", "fixture-alpha"):
            with self.subTest(row=bad_row):
                accounts.write_text(f"fixture-alpha on\n{bad_row}\n")
                invalid = usage("", "--accounts")
                self.assertEqual(invalid.returncode, 4)
                self.assertIn("claude-runtimes:2", invalid.stderr)
                self.assertEqual(usage("fixture-alpha", "--kv").returncode, 4)
                self.assertFalse(calls.exists())

    def test_usage_check_names_the_missing_file_without_its_path(self):
        config = self.root / ".config/zero"
        config.mkdir(parents=True)
        (config / "claude-runtimes").write_text("runtime\n")
        openssh = self.root / "ssh"
        openssh.write_text(f'#!/bin/bash\nexec "{sys.executable}" "{TRANSPORT}" receive-launch "{self.config}"\n')
        settings = json.loads(self.config.read_text())
        usage_check = TRANSPORT.parents[1] / "usage-check.sh"

        def usage():
            out = subprocess.run(["bash", usage_check, "--kv"], capture_output=True, text=True,
                                 env={**self.env, "ZERO_CLAUDE_RUNTIME": "runtime"})
            self.assertEqual(out.returncode, 4, out.stderr)
            self.assertNotIn(str(self.root), out.stdout + out.stderr)
            self.assertNotIn("private-name", out.stdout + out.stderr)
            return out

        # The fake CLI runs but prints no usage: the transport itself is healthy.
        self.assertIn("rate_limit_event", usage().stdout)
        for name, function in (("token", "receive"), ("claude", "run_child")):
            with self.subTest(missing=name):
                missing = {**settings, name: str(self.root / "private-name")}
                self.config.write_text(json.dumps(missing))
                out = usage()
                pattern = (rf"Claude transport failed \(FileNotFoundError\) in receive-launch "
                           rf"at {function}:[0-9]+, file: {name}\.")
                self.assertRegex(out.stderr, pattern)
                self.assertRegex(out.stdout, rf"(?m)^reason=.*{pattern}")
        self.config.unlink()
        self.assertIn("file: receiver config.", usage().stdout)

    def test_failure_place_never_prints_an_unknown_path(self):
        spec = importlib.util.spec_from_file_location("transport", TRANSPORT)
        transport = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(transport)
        transport.FILE_NAMES["/known/profile"] = "profile"
        for error, place in (
                (FileNotFoundError(2, "secret text", "/private/name"), ", file: other"),
                (PermissionError(13, "secret text", "/known/profile/bin/git"), ", file: profile"),
                (FileNotFoundError(2, "No usable temporary directory in ['/private']"), ", file: not named"),
                (ValueError("secret text"), "")):
            with self.subTest(error=type(error).__name__, place=place):
                self.assertEqual(transport.failure_place(error), place)

    def test_disconnect_cancels_receiver(self):
        pid_path = self.work / "pid"
        request = {"cwd": str(self.work), "env": {},
                   "command": "echo $$ > pid; exec sleep 60"}
        with subprocess.Popen(
            [sys.executable, TRANSPORT, "receive-shell", self.config],
            stdin=subprocess.PIPE, stdout=subprocess.DEVNULL,
        ) as receiver:
            header = json.dumps(request).encode()
            receiver.stdin.write(struct.pack("!I", len(header)) + header)
            receiver.stdin.flush()
            until = time.monotonic() + 5
            while not (pid_path.exists() and pid_path.stat().st_size) and time.monotonic() < until:
                time.sleep(0.02)
            self.assertTrue(pid_path.exists())
            pid = int(pid_path.read_text())
            receiver.stdin.close()
            self.assertEqual(receiver.wait(timeout=5), 255)
            with self.assertRaises(ProcessLookupError):
                os.kill(pid, 0)


if __name__ == "__main__":
    unittest.main()
