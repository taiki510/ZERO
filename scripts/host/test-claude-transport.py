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
                      'zero_runtime_select "$2" zero_runtime_has_pending_quota_action; rc=$?; '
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
