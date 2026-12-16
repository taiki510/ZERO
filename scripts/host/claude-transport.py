#!/usr/bin/env python3
"""Carry a Claude invocation or shell command over a dedicated SSH connection."""

import json
import os
from pathlib import Path
import re
import signal
import stat
import struct
import subprocess
import sys
import tempfile
import threading
import time


MAX_INPUT = 64 * 1024 * 1024
MAX_HEADER = 256 * 1024
INPUT_CHUNK = 64 * 1024
MAX_SECONDS = 12 * 60 * 60
ALIAS = re.compile(r"[a-z][a-z0-9_-]{0,31}")
MODEL = re.compile(r"[a-zA-Z0-9][a-zA-Z0-9._-]{0,95}(?:\[1m\])?")
BUDGET = re.compile(r"[0-9]+(?:\.[0-9]+)?")
AUDIT_OPTIONS = ["--setting-sources", "", "--permission-mode", "dontAsk",
                 "--permission-prompts", "none", "--max-budget-usd"]
AUDIT_TOOLS = ["--output-format", "json", "--allowedTools", "Read(./**)", "Grep(./**)",
               "Glob(./**)", "Bash(scripts/host/audit-gh.sh *)", "--disallowedTools",
               "Edit", "Write", "NotebookEdit", "Read(~/.config/**)", "Read(~/.claude/**)",
               "Read(~/.claude.json)", "Read(~/.ssh/**)", "Read(~/.local/**)",
               "Read(~/.gitconfig)", "Read(~/ZERO/**)", "Read(./.git/**)"]
STANDING_DOCUMENTS = ("docs/process/authority.md", "docs/process/workflow.md",
                      "docs/process/lessons.md")
STANDING_HEADER = (
    "# 起動時に渡した固定の文書\n\n"
    "以下は、この周の作業コピーにある文書の写し（lessons.md は「全員」と「PM」の節だけ）。"
    "同じファイルを読み直さなくてよい。\n")
SESSION_ENV = ("ZERO_PM_CYCLE", "ZERO_AGENT_ROLE", "ZERO_AGENT_ID",
               "CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS")
SHELL_ENV = SESSION_ENV + ("CLAUDE_PROJECT_DIR", "CLAUDE_CODE_SESSION_ID",
                           "CLAUDE_ENV_FILE", "CLAUDE_EFFORT")


def read_exact(fd, size):
    data = bytearray()
    while len(data) < size:
        chunk = os.read(fd, size - len(data))
        if not chunk:
            raise EOFError("SSH input closed")
        data.extend(chunk)
    return data


def read_frame(fd, limit):
    size, = struct.unpack("!I", read_exact(fd, 4))
    if size > limit:
        raise ValueError("SSH frame too large")
    return read_exact(fd, size)


def write_all(fd, data):
    remaining = memoryview(data)
    while remaining:
        remaining = remaining[os.write(fd, remaining):]


def write_frame(fd, data):
    write_all(fd, struct.pack("!I", len(data)))
    write_all(fd, data)


def send_input(ssh_input):
    try:
        while True:
            data = os.read(sys.stdin.fileno(), INPUT_CHUNK)
            write_frame(ssh_input, data)
            if not data:
                return
    except OSError:
        return
    finally:
        os.close(ssh_input)


def receive_input(stream, child_input, disconnected):
    total = 0
    try:
        while data := read_frame(stream, INPUT_CHUNK):
            total += len(data)
            if total > MAX_INPUT:
                raise ValueError("SSH input too large")
            if child_input is not None:
                try:
                    write_all(child_input, data)
                except BrokenPipeError:
                    os.close(child_input)
                    child_input = None
        if child_input is not None:
            os.close(child_input)
            child_input = None
        # The empty frame is the child's EOF. The SSH channel stays open so
        # the receiver can distinguish it from the caller disconnecting.
        os.read(stream, 1)
    except (EOFError, OSError, ValueError):
        pass
    finally:
        if child_input is not None:
            os.close(child_input)
        disconnected.set()


def forward(host, ssh_config, request, names):
    if not ALIAS.fullmatch(host):
        raise ValueError("invalid SSH alias")
    request.update(cwd=os.getcwd(),
                   env={name: os.environ[name] for name in names if name in os.environ})
    header = json.dumps(request).encode()
    if len(header) >= MAX_HEADER:
        raise ValueError("request too large")
    with subprocess.Popen(
        ["ssh", "-T", "-F", str(ssh_config), "-o", "BatchMode=yes",
         "-o", "StrictHostKeyChecking=yes", "-o", "ClearAllForwardings=yes",
         "-o", "ConnectTimeout=5", "-o", "ServerAliveInterval=10",
         "-o", "ServerAliveCountMax=2", host],
        stdin=subprocess.PIPE,
    ) as connection:
        ssh_input = connection.stdin.fileno()
        try:
            write_frame(ssh_input, header)
            threading.Thread(target=send_input, args=(os.dup(ssh_input),), daemon=True).start()
        except BrokenPipeError:
            pass
        # Keep the original write descriptor open after sending the empty frame.
        return connection.wait()


def bounded_seconds(value):
    match = re.fullmatch(r"([0-9]+(?:\.[0-9]+)?)([smhd]?)", value)
    if not match:
        raise ValueError("invalid timeout")
    unit = {"": 1, "s": 1, "m": 60, "h": 3600, "d": 86400}
    seconds = float(match[1]) * unit[match[2]]
    if not 0 < seconds <= MAX_SECONDS:
        raise ValueError("timeout outside allowed range")
    return seconds


def workspace(path, config):
    cwd = Path(path).resolve(strict=True)
    if not cwd.is_dir() or not any(cwd.is_relative_to(Path(root).resolve(strict=True))
                                   for root in config["roots"]):
        raise ValueError("directory outside the shared workspace")
    return cwd


def trusted_profile(config, cwd):
    if cwd.stat().st_uid == os.getuid():
        raise ValueError("workspace files must have a distinct owner on the runtime VM")
    profile = Path(config["profile"]).resolve(strict=True)
    mounted = Path.home() / ".claude"
    if mounted.is_symlink() or not profile.samefile(mounted):
        raise ValueError("Claude profile is not mounted in the runtime home")
    subprocess.run(["/usr/bin/mountpoint", "-q", "--", str(mounted)], check=True)
    # Both the source and its control files are installed by the administrator.
    for path in (profile, profile / "settings.json", profile / "agents", profile / "skills",
                 profile / "bin", profile / "bin/git"):
        if path.is_symlink():
            raise ValueError("invalid Claude profile path")
        mode = path.stat()
        if mode.st_uid != 0 or mode.st_mode & 0o022:
            raise PermissionError("Claude profile is writable outside the administrator")
    return profile


def check_warp(env):
    guard = Path("/etc/zero/wake-egress.nft")
    if not re.search(rf"^add rule inet zero_wake output meta skuid {os.getuid()} reject$",
                     guard.read_text(encoding="utf-8"), re.M):
        raise ValueError("WARP egress guard missing for this runtime user")
    subprocess.run(
        ["/usr/bin/systemctl", "is-active", "--quiet", "zero-wake-egress.service"],
        env=env, check=True,
    )
    trace = subprocess.run(
        ["/usr/bin/curl", "-fsS", "--max-time", "8",
         "https://www.cloudflare.com/cdn-cgi/trace"],
        env=env, capture_output=True, check=True,
    )
    if b"warp=on" not in trace.stdout.splitlines():
        raise ValueError("WARP is not active")


def terminate(child):
    # The group can still have children after its leader exits.
    try:
        os.killpg(child.pid, signal.SIGTERM)
    except ProcessLookupError:
        return
    try:
        child.wait(timeout=2)
    except subprocess.TimeoutExpired:
        pass
    try:
        os.killpg(child.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    child.wait()


def run_child(command, cwd, env, seconds, stream, pass_fds=()):
    deadline = time.monotonic() + seconds
    with subprocess.Popen(command, cwd=cwd, env=env, stdin=subprocess.PIPE,
                          start_new_session=True, pass_fds=pass_fds) as child:
        try:
            child_input = os.dup(child.stdin.fileno())
            child.stdin.close()
            disconnected = threading.Event()
            threading.Thread(target=receive_input, args=(stream, child_input, disconnected),
                             daemon=True).start()
            while child.poll() is None:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return 124
                if disconnected.wait(min(0.25, remaining)):
                    return 255
            return child.returncode if child.returncode >= 0 else 128 - child.returncode
        finally:
            terminate(child)


def claude_args(args, probe, audit):
    if not isinstance(args, list) or not args or args[0] != "-p":
        raise ValueError("expected a headless Claude invocation")
    if probe:
        expected_tail = ["--tools", "", "--setting-sources", "", "--strict-mcp-config",
                         "--no-session-persistence", "--system-prompt", "Reply with one word.",
                         "--output-format", "stream-json", "--verbose"]
        if (args[1:3] != ["OK", "--model"] or args[4:] != expected_tail
                or not MODEL.fullmatch(args[3])):
            raise ValueError("invalid usage probe")
        return args
    if audit:
        if (len(args) < 10 or args[1].startswith("-") or args[2:9] != AUDIT_OPTIONS
                or not BUDGET.fullmatch(args[9]) or args[10:] != AUDIT_TOOLS):
            raise ValueError("invalid audit invocation")
        return args
    options = iter(args[2:] if len(args) > 1 and not args[1].startswith("-") else args[1:])
    fixed = {"--permission-mode": ("auto",), "--permission-prompts": ("none",),
             "--output-format": ("json", "stream-json"), "--effort": ("medium", "high")}
    for option in options:
        if option in ("--verbose", "--strict-mcp-config", "--no-session-persistence"):
            continue
        value = next(options, None)
        if option in fixed and value in fixed[option]:
            continue
        if option == "--model" and value and MODEL.fullmatch(value):
            continue
        if option == "--agent" and value and ALIAS.fullmatch(value):
            continue
        if option == "--max-budget-usd" and value and BUDGET.fullmatch(value):
            continue
        raise ValueError("unrecognized Claude option")
    return args


def lesson_sections(text):
    """Keep the lessons the PM reads each cycle (everyone, PM)."""
    sections = re.split(r"(?m)^(?=## )", text)
    return "".join(part for part in sections if part.split("\n", 1)[0] in ("## 全員", "## PM"))


def read_workspace_file(cwd, name):
    """Read a regular file below cwd without following any link.

    Workers can write the workspace while this account can read the credential, so the path
    is never checked and then reopened: each step is opened relative to the previous one.
    """
    *folders, leaf = name.split("/")
    parent = os.open(cwd, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        for folder in folders:
            child = os.open(folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
            os.close(parent)
            parent = child
        document = os.open(leaf, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(document, "rb") as stream:
        if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
            raise OSError("not a regular file")
        data = stream.read(MAX_HEADER + 1)
    if len(data) > MAX_HEADER:
        raise OSError("document too large")
    return data.decode("utf-8")


def standing_documents(cwd):
    """Join the PM's fixed documents so their prompt prefix stays cached across cycles.

    Returns None when any is unavailable; the PM then reads them itself. Documents that
    change most often come last, because a change invalidates the cache from there on.
    """
    parts = [STANDING_HEADER]
    for name in STANDING_DOCUMENTS:
        try:
            text = read_workspace_file(cwd, name)
        except (OSError, UnicodeDecodeError):
            return None
        if name.endswith("lessons.md"):
            text = lesson_sections(text)
        if not text.strip():
            return None
        parts.append(f"===== {name} =====\n{text.strip()}\n")
    return "\n".join(parts)


def receive(mode, config):
    stream = sys.stdin.fileno()
    request = json.loads(read_frame(stream, MAX_HEADER))
    names = SESSION_ENV if mode == "receive-launch" else SHELL_ENV
    env = {name: value for name, value in os.environ.items()
           if name in ("HOME", "PATH", "LANG", "LC_ALL", "TZ", "USER", "LOGNAME")}
    env.update({name: value for name, value in request["env"].items() if name in names})

    if mode == "receive-shell":
        command = ["/bin/bash", "-c", request["command"]]
        return run_child(command, workspace(request["cwd"], config), env, MAX_SECONDS, stream)

    with tempfile.TemporaryDirectory() as empty:
        probe = request.get("probe") is True
        cwd = empty if probe else workspace(request["cwd"], config)
        audit_root = config.get("audit_root")
        audit = not probe and audit_root and cwd.is_relative_to(Path(audit_root).resolve(strict=True))
        args = claude_args(request["args"], probe, audit)
        env.update(DISABLE_AUTOUPDATER="1", ANTHROPIC_BASE_URL="https://api.anthropic.com",
                   CLAUDE_CODE_PROVIDER_MANAGED_BY_HOST="1",
                   CLAUDE_CODE_DISABLE_AUTO_MEMORY="1", ENABLE_CLAUDEAI_MCP_SERVERS="false")
        if config.get("require_warp"):
            check_warp(env)
        if not probe:
            profile = trusted_profile(config, cwd)
            shared = Path(config["shared"]).resolve(strict=True)
            if not (shared / ".zero-shared").is_file():
                raise ValueError("shared Claude scratch directory unavailable")
            env.update(CLAUDE_CODE_TMPDIR=str(shared), TMPDIR=str(shared),
                       CLAUDE_CODE_SHELL_PREFIX=config["shell_prefix"],
                       PATH=f"{profile}/bin:/usr/local/bin:/usr/bin:/bin")
            args += ["--strict-mcp-config"]
            if not audit:
                args += ["--setting-sources", "user"]
                if env.get("ZERO_PM_CYCLE") == "1" and args[1].startswith("/pm-cycle "):
                    standing = standing_documents(cwd)
                    if standing:
                        document = Path(empty) / "standing.md"
                        document.write_text(standing, encoding="utf-8")
                        args += ["--append-system-prompt-file", str(document)]

        # The receiver's private home contains the credential. Only the FD reaches Claude.
        secret = Path(config["token"]).read_bytes().strip()
        if not 0 < len(secret) < 4096:
            raise ValueError("invalid credential file")
        token_fd, writer = os.pipe()
        try:
            with os.fdopen(writer, "wb") as pipe:
                pipe.write(secret)
            env["CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR"] = str(token_fd)
            return run_child([config["claude"], *args], cwd, env,
                             bounded_seconds(request["timeout"]), stream, (token_fd,))
        finally:
            os.close(token_fd)


def main():
    mode, *args = sys.argv[1:]
    if mode.startswith("receive-") and mode in ("receive-launch", "receive-shell"):
        # sshd can signal a forced command when its session closes.
        def disconnected(_signal, _frame):
            raise InterruptedError("SSH connection closed")

        signal.signal(signal.SIGHUP, disconnected)
        signal.signal(signal.SIGTERM, disconnected)
        with open(args[0], encoding="utf-8") as config:
            return receive(mode, json.load(config))
    if mode == "launch":
        host, timeout_arg, *claude = args
        bounded_seconds(timeout_arg)
        return forward(host, Path.home() / ".config/zero/claude-runtime.ssh",
                       {"args": claude, "timeout": timeout_arg,
                        "probe": os.environ.get("ZERO_CLAUDE_PROBE") == "1"}, SESSION_ENV)
    if mode == "shell" and len(args) == 1:
        return forward("workspace", Path.home() / ".config/zero/claude-workspace.ssh",
                       {"command": args[0]}, SHELL_ENV)
    raise ValueError("invalid transport invocation")


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (EOFError, OSError, ValueError, TypeError, IndexError, KeyError, subprocess.SubprocessError) as error:
        # Error values can contain private paths or the request itself.
        print(f"Claude transport failed ({type(error).__name__}).", file=sys.stderr)
        sys.exit(125)
