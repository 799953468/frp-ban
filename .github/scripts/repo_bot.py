#!/usr/bin/env python3
"""frp-ban Issue & Pull Request automation bot.

Designed for fork-safe GitHub Actions execution (pull_request_target / issues / issue_comment):
- Reads untrusted event data exclusively from GITHUB_EVENT_PATH JSON (never shell interpolation).
- Never checks out or executes untrusted PR code.
- Uses only Python standard library + GitHub REST API via GITHUB_TOKEN.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shlex
import sys
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

API_BASE = "https://api.github.com"
MAINTAINER_ASSOCIATIONS = frozenset({"OWNER", "MEMBER", "COLLABORATOR"})

ISSUE_TRIAGE_MARKER = "<!-- frp-ban-bot:issue-triage -->"
PR_SUMMARY_MARKER = "<!-- frp-ban-bot:pr-summary -->"
CI_STATUS_START = "<!-- frp-ban-bot:ci-status:start -->"
CI_STATUS_END = "<!-- frp-ban-bot:ci-status:end -->"
CI_SHA_PREFIX = "<!-- frp-ban-bot:ci-sha:"

TYPE_LABELS = frozenset({"bug", "enhancement", "security", "documentation", "question"})
SIZE_LABELS = ("size/XS", "size/S", "size/M", "size/L", "size/XL")

CONVENTIONAL_TITLE_RE = re.compile(
    r"^(?P<type>feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)"
    r"(?:\((?P<scope>[a-z0-9][a-z0-9._/-]*)\))?"
    r"(?P<breaking>!)?: (?P<subject>.+)$"
)

CLOSING_ISSUE_RE = re.compile(
    r"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?)\s+#(?P<num>\d+)\b",
    re.IGNORECASE,
)
ANY_ISSUE_REF_RE = re.compile(r"(?<![A-Za-z0-9_])#(?P<num>\d+)\b")

EMPTY_FORM_VALUES = frozenset(
    {
        "",
        "_no response_",
        "no response",
        "none",
        "n/a",
        "na",
        "null",
        "-",
        "无",
        "暂无",
        "没有",
    }
)

# Dropdown value substrings from .github/ISSUE_TEMPLATE/*.yml -> area/* label
DROPDOWN_AREA_MAP: tuple[tuple[str, str], ...] = (
    ("(Server)", "area/server"),
    ("(Client)", "area/client"),
    ("(Protocol)", "area/protocol"),
    ("(Web UI)", "area/webui"),
    ("(Rules)", "area/rules"),
    ("(Packaging)", "area/packaging"),
)

# Keyword rules for issue text -> area/* label
AREA_KEYWORD_RULES: tuple[tuple[str, tuple[str, ...]], ...] = (
    (
        "area/server",
        (
            r"服务端",
            r"\bfrps\b",
            r"\bPluginSettings\b",
            r"\bBanService\b",
            r"\bbans\.json(?:\.wal)?\b",
            r"\b/admin/api/",
            r"\b/handler\b",
            r"\bConnectedNodeRegistry\b",
            r"\bWalCompactionThreshold\b",
        ),
    ),
    (
        "area/client",
        (
            r"客户端",
            r"热重载",
            r"\bfrp-ban-client\b",
            r"\bClientSettings\b",
            r"\bClientWorker\b",
            r"\bClientBanTracker\b",
            r"\bban-history\.json\b",
            r"\bFileLogMonitor\b",
            r"\bJournalLogMonitor\b",
            r"\bjournalctl\b",
            r"\bSIGHUP\b",
        ),
    ),
    (
        "area/protocol",
        (
            r"协议",
            r"握手",
            r"证书",
            r"\bProtocol\s*2\.0\b",
            r"\bHelloMessage\b",
            r"\bBanRequest\b",
            r"\bBanResponse\b",
            r"\bSyncBans\b",
            r"\bban-sync\b",
            r"\bCertificateTrust\b",
            r"\bmTLS\b",
            r"\bTLS\b",
        ),
    ),
    (
        "area/webui",
        (
            r"网页",
            r"控制台",
            r"界面",
            r"深色模式",
            r"实时日志",
            r"\bWeb\s*UI\b",
            r"\bWebUi\b",
            r"\bHeroUI\b",
            r"\bTailwind\b",
            r"\bSSE\b",
            r"\bpnpm\b",
            r"\bVite\b",
        ),
    ),
    (
        "area/rules",
        (
            r"规则",
            r"正则",
            r"干跑",
            r"\brules\.d\b",
            r"\bRulesLoader\b",
            r"\bRuleMatchEngine\b",
            r"\bRuleTestService\b",
            r"\bCompiledRule\b",
            r"\bYamlDotNet\b",
            r"\bregex\b",
        ),
    ),
    (
        "area/packaging",
        (
            r"安装包",
            r"打包",
            r"服务单元",
            r"\bsystemd\b",
            r"\bopenrc\b",
            r"\bnfpm\b",
            r"\.deb\b",
            r"\.rpm\b",
            r"\.apk\b",
            r"\.pkg\.tar\.zst\b",
            r"\bSHA256SUMS\b",
        ),
    ),
    (
        "area/ci-build",
        (
            r"构建失败",
            r"编译失败",
            r"\bdotnet\s+(?:build|test|publish)\b",
            r"\bgithub\s*actions\b",
            r"\bworkflow\b",
            r"\bci\b",
        ),
    ),
)

# File path rules for PR diff -> label (checked in order; multiple labels allowed)
PR_PATH_RULES: tuple[tuple[re.Pattern[str], str], ...] = (
    (re.compile(r"^src/FrpBan/(?!WebUi/)"), "area/server"),
    (re.compile(r"^src/FrpBan\.Client/(?!WebUi/)"), "area/client"),
    (re.compile(r"^src/FrpBan\.Protocol/"), "area/protocol"),
    (re.compile(r"^web/|^src/FrpBan(?:\.Client)?/WebUi/"), "area/webui"),
    (
        re.compile(
            r"^src/FrpBan\.Client/(?:Matching/|rules\.d/|Services/(?:RulesLoader|RuleMatchEngine|RuleTestService|RulesYamlSerializer|RuleReloadCoordinator)\.cs$)"
        ),
        "area/rules",
    ),
    (re.compile(r"^packaging/|^scripts/release\.py$|^scripts/tests/|^frps\.toml\.example$"), "area/packaging"),
    (
        re.compile(
            r"^\.github/|^Directory\.Packages\.props$|^FrpBan\.slnx$|\.csproj$"
        ),
        "area/ci-build",
    ),
    (re.compile(r"(?:^|/)README(?:[._-][A-Za-z-]+)?\.md$|^docs/|^(?:CONTRIBUTING|SECURITY)\.md$|\.md$"), "documentation"),
)

SCOPE_TO_LABELS: dict[str, tuple[str, ...]] = {
    "server": ("area/server",),
    "ban": ("area/server",),
    "wal": ("area/server",),
    "plugin": ("area/server",),
    "client": ("area/client",),
    "monitor": ("area/client",),
    "sync": ("area/client", "area/protocol"),
    "protocol": ("area/protocol",),
    "tls": ("area/protocol",),
    "security": ("security",),
    "auth": ("security",),
    "webui": ("area/webui",),
    "ui": ("area/webui",),
    "web": ("area/webui",),
    "rules": ("area/rules",),
    "rule": ("area/rules",),
    "packaging": ("area/packaging",),
    "release": ("area/packaging", "area/ci-build"),
    "ci": ("area/ci-build",),
    "bot": ("area/ci-build",),
    "deps": ("area/ci-build",),
    "docs": ("documentation",),
}

NON_COUNTED_SIZE_SUFFIXES = (
    ".png",
    ".jpg",
    ".jpeg",
    ".webp",
    ".gif",
    ".ico",
    ".zip",
    ".gz",
    ".zst",
    ".pdf",
    ".lock",
)

NON_COUNTED_SIZE_PATTERNS: tuple[re.Pattern[str], ...] = (
    re.compile(r"(?:^|/)pnpm-lock\.yaml$"),
    re.compile(r"^src/FrpBan(?:\.Client)?/WebUi/app\.(?:js|css)$"),
)


class BotApiError(RuntimeError):
    pass


class GitHubClient:
    def __init__(self, repo: str, token: str, api_base: str = API_BASE) -> None:
        self.repo = repo
        self.token = token
        self.api_base = api_base.rstrip("/")
        self._repo_labels_cache: dict[str, str] | None = None

    def request(
        self,
        method: str,
        path: str,
        payload: dict[str, Any] | list[Any] | None = None,
        *,
        allow_statuses: tuple[int, ...] = (),
    ) -> tuple[int, Any]:
        url = f"{self.api_base}{path}" if path.startswith("/") else path
        headers = {
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {self.token}",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "frp-ban-Repo-Bot",
        }
        data: bytes | None = None
        if payload is not None:
            data = json.dumps(payload).encode("utf-8")
            headers["Content-Type"] = "application/json"

        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                raw = resp.read().decode("utf-8").strip()
                return resp.status, (json.loads(raw) if raw else None)
        except urllib.error.HTTPError as exc:
            err_body = exc.read().decode("utf-8", errors="replace").strip()
            if exc.code in allow_statuses:
                try:
                    parsed = json.loads(err_body) if err_body else None
                except json.JSONDecodeError:
                    parsed = err_body
                return exc.code, parsed
            raise BotApiError(f"GitHub API {method} {path} failed ({exc.code}): {err_body}") from exc

    def get_repo_labels_map(self) -> dict[str, str]:
        if self._repo_labels_cache is not None:
            return self._repo_labels_cache
        mapping: dict[str, str] = {}
        page = 1
        while True:
            _, batch = self.request("GET", f"/repos/{self.repo}/labels?per_page=100&page={page}")
            if not batch:
                break
            for item in batch:
                name = str(item["name"])
                mapping[name.casefold()] = name
            if len(batch) < 100:
                break
            page += 1
        self._repo_labels_cache = mapping
        return mapping

    def get_issue(self, number: int) -> dict[str, Any]:
        _, data = self.request("GET", f"/repos/{self.repo}/issues/{number}")
        return data

    def get_pull(self, number: int) -> dict[str, Any]:
        _, data = self.request("GET", f"/repos/{self.repo}/pulls/{number}")
        return data

    def list_open_pulls(self, *, head: str | None = None) -> list[dict[str, Any]]:
        query = "state=open&per_page=100"
        if head:
            query += f"&head={urllib.parse.quote(head, safe=':')}"
        _, data = self.request("GET", f"/repos/{self.repo}/pulls?{query}")
        return list(data or [])

    def list_workflow_run_artifacts(self, run_id: int) -> list[dict[str, Any]]:
        _, data = self.request("GET", f"/repos/{self.repo}/actions/runs/{run_id}/artifacts?per_page=100")
        if isinstance(data, dict):
            return list(data.get("artifacts") or [])
        return []

    def list_pr_files(self, pr_number: int) -> list[dict[str, Any]]:
        files: list[dict[str, Any]] = []
        page = 1
        while True:
            _, batch = self.request(
                "GET",
                f"/repos/{self.repo}/pulls/{pr_number}/files?per_page=100&page={page}",
            )
            if not batch:
                break
            files.extend(batch)
            if len(batch) < 100:
                break
            page += 1
        return files

    def add_labels(self, number: int, labels: list[str]) -> list[str]:
        unique = [lbl for lbl in dict.fromkeys(labels) if lbl]
        if not unique:
            return []
        self.request("POST", f"/repos/{self.repo}/issues/{number}/labels", {"labels": unique})
        return unique

    def remove_label(self, number: int, label: str) -> None:
        encoded = urllib.parse.quote(label, safe="")
        self.request(
            "DELETE",
            f"/repos/{self.repo}/issues/{number}/labels/{encoded}",
            allow_statuses=(404,),
        )

    def list_comments(self, number: int) -> list[dict[str, Any]]:
        comments: list[dict[str, Any]] = []
        page = 1
        while True:
            _, batch = self.request(
                "GET",
                f"/repos/{self.repo}/issues/{number}/comments?per_page=100&page={page}",
            )
            if not batch:
                break
            comments.extend(batch)
            if len(batch) < 100:
                break
            page += 1
        return comments

    def create_comment(self, number: int, body: str) -> dict[str, Any]:
        _, data = self.request("POST", f"/repos/{self.repo}/issues/{number}/comments", {"body": body})
        return data

    def update_comment(self, comment_id: int, body: str) -> dict[str, Any]:
        _, data = self.request("PATCH", f"/repos/{self.repo}/issues/comments/{comment_id}", {"body": body})
        return data

    def upsert_marked_comment(self, number: int, marker: str, body: str) -> str:
        full_body = body if body.startswith(marker) else f"{marker}\n{body}"
        for comment in self.list_comments(number):
            existing_body = str(comment.get("body") or "")
            if marker in existing_body:
                if existing_body.strip() == full_body.strip():
                    return "unchanged"
                self.update_comment(int(comment["id"]), full_body)
                return "updated"
        self.create_comment(number, full_body)
        return "created"

    def add_comment_reaction(self, comment_id: int, reaction: str) -> None:
        self.request(
            "POST",
            f"/repos/{self.repo}/issues/comments/{comment_id}/reactions",
            {"content": reaction},
            allow_statuses=(404, 422),
        )

    def update_issue_state(
        self,
        number: int,
        state: str,
        state_reason: str | None = None,
    ) -> None:
        payload: dict[str, Any] = {"state": state}
        if state_reason:
            payload["state_reason"] = state_reason
        status, _ = self.request(
            "PATCH",
            f"/repos/{self.repo}/issues/{number}",
            payload,
            allow_statuses=(422,) if state_reason == "duplicate" else (),
        )
        if status == 422 and state_reason == "duplicate":
            self.request(
                "PATCH",
                f"/repos/{self.repo}/issues/{number}",
                {"state": state, "state_reason": "not_planned"},
            )

    def request_reviewers(self, pr_number: int, reviewers: list[str]) -> None:
        if not reviewers:
            return
        self.request(
            "POST",
            f"/repos/{self.repo}/pulls/{pr_number}/requested_reviewers",
            {"reviewers": reviewers},
            allow_statuses=(422,),
        )


def is_bot_user(user: dict[str, Any] | None) -> bool:
    if not user:
        return True
    login = str(user.get("login") or "")
    user_type = str(user.get("type") or "")
    return user_type == "Bot" or login.endswith("[bot]")


def is_maintainer(author_association: str | None) -> bool:
    return str(author_association or "").upper() in MAINTAINER_ASSOCIATIONS


FORM_TEMPLATE_CONTROL_HEADINGS = (
    "涉及模块",
    "Affected Area",
    "所属模块",
    "Related Area",
    "提交前确认",
    "Pre-submission Checklist",
    "确认项",
    "Checklist",
)


def _is_template_control_heading(heading: str) -> bool:
    low = heading.casefold()
    return any(needle.casefold() in low for needle in FORM_TEMPLATE_CONTROL_HEADINGS)


def _extract_user_prose(body: str) -> str:
    """Return user-written text from either an Issue Form or free-form markdown."""
    sections = parse_issue_form(body or "")
    if sections:
        parts = [
            value
            for heading, value in sections.items()
            if value and not _is_template_control_heading(heading)
        ]
        return "\n".join(parts)
    return _strip_empty_sections_text(body or "")


def strip_boilerplate_for_lang(text: str) -> str:
    prose = _extract_user_prose(text or "")
    cleaned = re.sub(r"<!--.*?-->", " ", prose, flags=re.DOTALL)
    cleaned = re.sub(r"```.*?```", " ", cleaned, flags=re.DOTALL)
    cleaned = re.sub(r"https?://\S+", " ", cleaned)
    lines: list[str] = []
    for line in cleaned.splitlines():
        stripped = line.strip()
        if not stripped:
            continue
        if stripped.startswith("#"):
            continue
        if re.match(r"^- \[[ xX]\] .*/.+", stripped):
            continue
        if stripped.casefold() in EMPTY_FORM_VALUES:
            continue
        lines.append(stripped)
    return "\n".join(lines)


def detect_language(title: str, body: str) -> str:
    sample = f"{title or ''}\n{strip_boilerplate_for_lang(body or '')}"
    cjk_count = len(re.findall(r"[\u4e00-\u9fff]", sample))
    if cjk_count >= 2:
        return "zh"
    return "en"


def parse_issue_form(body: str) -> dict[str, str]:
    """Parse GitHub Issue Form markdown (`### Heading\\n\\nValue`) into a dict."""
    sections: dict[str, str] = {}
    if not body:
        return sections

    current_heading: str | None = None
    buf: list[str] = []

    def flush() -> None:
        if current_heading is not None:
            value = "\n".join(buf).strip()
            sections[current_heading] = "" if value.casefold() in EMPTY_FORM_VALUES else value

    for line in body.splitlines():
        m = re.match(r"^###\s+(.+?)\s*$", line)
        if m:
            flush()
            current_heading = m.group(1)
            buf = []
        elif current_heading is not None:
            buf.append(line)
    flush()
    return sections


def _find_section(sections: dict[str, str], *needles: str) -> str | None:
    for heading, value in sections.items():
        low = heading.casefold()
        if any(needle.casefold() in low for needle in needles):
            return value
    return None


def _strip_empty_sections_text(body: str) -> str:
    """Extract user-authored text without form headings or boilerplate checkboxes."""
    cleaned = re.sub(r"<!--.*?-->", " ", body or "", flags=re.DOTALL)
    lines: list[str] = []
    for line in cleaned.splitlines():
        stripped = line.strip()
        if stripped.startswith("### "):
            continue
        if stripped.casefold() in EMPTY_FORM_VALUES:
            continue
        if re.match(r"^- \[[ xX]\] ", stripped):
            continue
        lines.append(line)
    return "\n".join(lines).strip()


def infer_issue_type(title: str, body: str, existing_labels: set[str]) -> str | None:
    if existing_labels & TYPE_LABELS:
        return None

    low_title = (title or "").strip().lower()
    if re.match(r"^(?:fix|bug)(?:\([^)]+\))?!?:", low_title) or low_title.startswith("[bug]"):
        return "bug"
    if re.match(r"^(?:feat|feature)(?:\([^)]+\))?!?:", low_title) or low_title.startswith(
        ("[feat]", "[feature]")
    ):
        return "enhancement"
    if re.match(r"^docs?(?:\([^)]+\))?!?:", low_title) or low_title.startswith("[doc"):
        return "documentation"
    if re.match(r"^sec(?:urity)?(?:\([^)]+\))?!?:", low_title) or low_title.startswith("[security]"):
        return "security"

    combined = f"{title or ''}\n{_strip_empty_sections_text(body or '')}"
    if re.search(
        r"(?:崩溃|报错|失效|失败|异常|无法|未生效|bug|crash|not\s+working|broken|exception|error)",
        combined,
        re.IGNORECASE,
    ):
        return "bug"
    if re.search(
        r"(?:功能建议|建议|希望增加|希望添加|新增|支持|feature\s*request|enhancement|proposal)",
        combined,
        re.IGNORECASE,
    ):
        return "enhancement"
    if re.search(r"(?:请问|如何|怎么用|怎么配|使用咨询|how\s+to|question)", combined, re.IGNORECASE):
        return "question"
    return None


def infer_issue_areas(title: str, body: str) -> list[str]:
    sections = parse_issue_form(body)
    found: list[str] = []

    area_field = _find_section(sections, "涉及模块", "所属模块", "Affected Area", "Related Area")
    if area_field:
        for token, label in DROPDOWN_AREA_MAP:
            if token.casefold() in area_field.casefold() and label not in found:
                found.append(label)

    # Also inspect conventional scope in title if present
    title_match = CONVENTIONAL_TITLE_RE.match((title or "").strip())
    if title_match and title_match.group("scope"):
        for lbl in SCOPE_TO_LABELS.get(title_match.group("scope").lower(), ()):
            if lbl.startswith("area/") and lbl not in found:
                found.append(lbl)

    user_text = f"{title or ''}\n{_extract_user_prose(body or '')}"
    for label, patterns in AREA_KEYWORD_RULES:
        if label in found:
            continue
        if any(re.search(pat, user_text, re.IGNORECASE) for pat in patterns):
            found.append(label)

    return found[:3]


@dataclass
class BugCompletenessResult:
    applicable: bool
    missing: list[str] = field(default_factory=list)


def evaluate_bug_completeness(
    title: str,
    body: str,
    effective_labels: set[str],
    author_association: str | None,
) -> BugCompletenessResult:
    if "bug" not in effective_labels or is_maintainer(author_association):
        return BugCompletenessResult(applicable=False)

    sections = parse_issue_form(body or "")
    missing: list[str] = []

    if sections:
        version = _find_section(sections, "frp-ban 版本", "frp-ban Version")
        env = _find_section(sections, "操作系统与部署环境", "OS & Deployment Environment")
        desc = _find_section(sections, "问题描述", "Description")
        logs = _find_section(sections, "日志与相关配置", "Logs & Redacted Config")

        if not version or not env:
            missing.append("env")
        if not desc or len(re.sub(r"\s+", "", desc)) < 12:
            missing.append("description")
        has_logs = bool(logs and len(re.sub(r"\s+", "", logs)) >= 12)
        if not has_logs and not _body_has_diagnostic_evidence(body or ""):
            missing.append("logs")
    else:
        raw_text = _strip_empty_sections_text(body or "")
        compact_len = len(re.sub(r"\s+", "", raw_text))
        if compact_len < 15:
            missing.append("description")
        has_version = bool(re.search(r"\bv?\d+\.\d+(?:\.\d+)?(?:-[A-Za-z0-9.]+)?\b", f"{title}\n{raw_text}"))
        has_env = bool(
            re.search(
                r"(?:debian|ubuntu|arch|cachyos|alpine|centos|rocky|fedora|linux|windows|macos|docker|systemd|openrc|frps)",
                f"{title}\n{raw_text}",
                re.IGNORECASE,
            )
        )
        if not (has_version and has_env):
            missing.append("env")
        if not _body_has_diagnostic_evidence(body or ""):
            missing.append("logs")

    return BugCompletenessResult(applicable=True, missing=missing)


def _body_has_diagnostic_evidence(body: str) -> bool:
    code_blocks = re.findall(r"```[^\n]*\n(.*?)```", body, flags=re.DOTALL)
    if any(len(block.strip()) >= 20 for block in code_blocks):
        return True
    if re.search(
        r"(?:\[\d{2}:\d{2}:\d{2}\s+(?:INF|WRN|ERR|FTL|DBG)\]|Exception:|Error:|System\.|"
        r"at\s+FrpBan\.|journalctl|github\.com/user-attachments|!\[[^\]]*\]\([^)]+\)|"
        r"\b(?:stack\s*trace|HTTP/\d\.\d\s+[45]\d\d)\b)",
        body,
        re.IGNORECASE,
    ):
        return True
    return False


def render_issue_triage_comment(
    *,
    lang: str,
    author: str,
    added_labels: list[str],
    completeness: BugCompletenessResult,
) -> str:
    label_badges = ", ".join(f"`{lbl}`" for lbl in added_labels) if added_labels else None
    if lang == "zh":
        lines = [
            f"👋 你好 @{author}，感谢提交反馈！frp-ban 自动分诊机器人已完成初步检查：",
            "",
        ]
        if label_badges:
            lines.append(f"- **已自动添加标签**：{label_badges}")
        if completeness.applicable:
            if completeness.missing:
                lines.append("- **信息完整性**：⚠️ 缺少以下关键排查信息，已暂时标记 `needs-more-info`：")
                if "env" in completeness.missing:
                    lines.append("  - **环境信息**：`frp-ban` 版本号、操作系统/部署方式及 `frps` 版本")
                if "description" in completeness.missing:
                    lines.append("  - **复现说明**：更详细的异常现象与复现步骤")
                if "logs" in completeness.missing:
                    lines.append(
                        "  - **脱敏日志或配置**：请附上 `journalctl -u frp-ban` / `journalctl -u frp-ban-client` 日志"
                        "或相关规则 YAML（**切勿包含真实 `Token` / `WebUi.Token` 或私钥**）"
                    )
                lines.append("")
                lines.append(
                    "> 编辑主楼或直接回复补充信息后，机器人会自动移除 `needs-more-info` 标签并通知维护者。"
                )
            else:
                lines.append("- **信息完整性**：✅ 版本环境与诊断日志已提供，等待维护者排查。")
        else:
            lines.append("- **下一步**：维护者会尽快查看；如有补充日志或脱敏配置，欢迎直接回复本 Issue。")
        return "\n".join(lines)

    lines = [
        f"👋 Hi @{author}, thanks for opening this issue! The frp-ban triage bot ran an initial check:",
        "",
    ]
    if label_badges:
        lines.append(f"- **Auto-applied labels**: {label_badges}")
    if completeness.applicable:
        if completeness.missing:
            lines.append(
                "- **Report completeness**: ⚠️ Missing key details below — temporarily labeled `needs-more-info`:"
            )
            if "env" in completeness.missing:
                lines.append("  - **Environment**: `frp-ban` version, OS / deployment method, and `frps` version")
            if "description" in completeness.missing:
                lines.append("  - **Reproduction details**: clearer description and steps to reproduce")
            if "logs" in completeness.missing:
                lines.append(
                    "  - **Redacted logs / config**: attach `journalctl -u frp-ban` / `frp-ban-client` logs "
                    "or rule YAML (**never post real `Token`, `WebUi.Token`, or private keys**)"
                )
            lines.append("")
            lines.append(
                "> Edit the issue or reply with the missing details and the bot will automatically remove `needs-more-info`."
            )
        else:
            lines.append("- **Report completeness**: ✅ Environment details and diagnostic logs look present.")
    else:
        lines.append("- **Next steps**: A maintainer will review this soon. Feel free to reply with extra logs or context.")
    return "\n".join(lines)


def check_conventional_title(title: str) -> tuple[bool, str | None, str | None]:
    stripped = (title or "").strip()
    m = CONVENTIONAL_TITLE_RE.match(stripped)
    if not m:
        return False, None, None
    subject = m.group("subject").strip()
    if len(subject) < 3:
        return False, None, None
    return True, m.group("type"), m.group("scope")


def is_non_counted_size_file(filename: str) -> bool:
    low = filename.lower()
    if low.endswith(NON_COUNTED_SIZE_SUFFIXES):
        return True
    return any(pattern.search(filename) for pattern in NON_COUNTED_SIZE_PATTERNS)


def compute_pr_size_label(files: list[dict[str, Any]]) -> tuple[str, int]:
    total = 0
    for f in files:
        filename = str(f.get("filename") or "")
        if is_non_counted_size_file(filename):
            continue
        additions = int(f.get("additions") or 0)
        deletions = int(f.get("deletions") or 0)
        total += additions + deletions

    if total < 20:
        return "size/XS", total
    if total < 100:
        return "size/S", total
    if total < 400:
        return "size/M", total
    if total < 1000:
        return "size/L", total
    return "size/XL", total


def infer_pr_labels(
    title: str,
    files: list[dict[str, Any]],
) -> tuple[list[str], str, int]:
    labels: list[str] = []

    def add(lbl: str) -> None:
        if lbl not in labels:
            labels.append(lbl)

    valid_title, cc_type, cc_scope = check_conventional_title(title)
    if valid_title:
        if cc_type == "feat":
            add("enhancement")
        elif cc_type == "fix":
            add("bug")
        elif cc_type == "docs":
            add("documentation")
        elif cc_type in {"ci", "build"}:
            add("area/ci-build")
        if cc_scope:
            for lbl in SCOPE_TO_LABELS.get(cc_scope.lower(), ()):
                add(lbl)

    for f in files:
        filename = str(f.get("filename") or "")
        for pattern, label in PR_PATH_RULES:
            if pattern.search(filename):
                add(label)

    size_label, changed_lines = compute_pr_size_label(files)
    add(size_label)
    return labels, size_label, changed_lines


def extract_linked_issues(pr_number: int, title: str, body: str) -> tuple[list[int], list[int]]:
    combined = f"{title or ''}\n{body or ''}"
    closing = sorted({int(m.group("num")) for m in CLOSING_ISSUE_RE.finditer(combined) if int(m.group("num")) != pr_number})
    mentioned = sorted({int(m.group("num")) for m in ANY_ISSUE_REF_RE.finditer(combined) if int(m.group("num")) != pr_number})
    return closing, mentioned


def render_pr_summary_comment(
    *,
    lang: str,
    author: str,
    pr_number: int,
    title: str,
    draft: bool,
    title_valid: bool,
    size_label: str,
    changed_lines: int,
    file_count: int,
    area_labels: list[str],
    closing_issues: list[int],
    mentioned_issues: list[int],
    files: list[dict[str, Any]],
) -> str:
    filenames = [str(f.get("filename") or "") for f in files]
    touched_src_cs = any(f.startswith("src/") and f.endswith(".cs") for f in filenames)
    touched_tests = any(f.startswith("tests/") for f in filenames)
    touched_web_src = any(f.startswith("web/") and not f.endswith("package.json") for f in filenames)
    touched_embedded_webui = any(
        f.startswith("src/FrpBan/WebUi/") or f.startswith("src/FrpBan.Client/WebUi/")
        for f in filenames
    )
    touched_protocol = any(f.startswith("src/FrpBan.Protocol/") for f in filenames)
    touched_ci_or_release = any(
        f.startswith(".github/workflows/") or f == "scripts/release.py"
        for f in filenames
    )

    issue_refs = closing_issues or mentioned_issues
    issue_str = ", ".join(f"#{n}" for n in issue_refs) if issue_refs else None
    areas_str = ", ".join(f"`{a}`" for a in area_labels) if area_labels else None

    if lang == "zh":
        title_cell = (
            "✅ 符合 Conventional Commits"
            if title_valid
            else "⚠️ 建议修改为 `type(scope): summary`（如 `fix(client): ...` / `feat(webui): ...`）"
        )
        linked_cell = (
            f"✅ {issue_str}"
            if closing_issues
            else (f"ℹ️ 提及 {issue_str}（如需合并后自动关闭可使用 `Fixes #N`）" if mentioned_issues else "ℹ️ 未关联 Issue")
        )
        draft_note = "（当前为 **Draft** 草稿状态）" if draft else ""
        lines = [
            f"👋 感谢 @{author} 提交 PR #{pr_number}！{draft_note}",
            "",
            "| 检查项 | 结果 |",
            "|---|---|",
            f"| **标题规范** | {title_cell} |",
            f"| **变更规模** | `{size_label}`（{file_count} 个文件，约 {changed_lines} 行源码变更） |",
            f"| **涉及模块** | {areas_str or '—'} |",
            f"| **关联 Issue** | {linked_cell} |",
        ]
        hints: list[str] = []
        if touched_src_cs and not touched_tests:
            hints.append("本次修改了 `src/` C# 源码但未包含 `tests/` 单测变更，请确认 `dotnet test FrpBan.slnx -c Release` 通过并按需补充测试。")
        if touched_web_src and not touched_embedded_webui:
            hints.append("检测到 `web/` 前端源码变更但未同步 `src/FrpBan*/WebUi/` 嵌入式产物，请运行 `cd web && pnpm build` 并提交生成文件（CI 会校验零漂移）。")
        if touched_protocol:
            hints.append("检测到 `src/FrpBan.Protocol/` 变更，请确认保持 Protocol 2.0 向后兼容且 `ProtocolJsonCompatibilityTests` 通过。")
        if touched_ci_or_release:
            hints.append("本次涉及 CI 工作流或发布脚本，合并前请维护者重点审查。")
        if size_label == "size/XL":
            hints.append("本次 PR 改动较大（1000+ 行），建议在描述中拆分关键改动点方便 Review。")
        if hints:
            lines.append("")
            lines.append("**提示**：")
            for h in hints:
                lines.append(f"- {h}")
        lines.extend(
            [
                "",
                "<details>",
                "<summary>维护者快捷指令 / Maintainer Commands</summary>",
                "",
                "`/triage` · `/label <name>` · `/unlabel <name>` · `/needs-info [reason]` · `/close [reason]` · `/reopen` · `/pin` · `/help`",
                "</details>",
            ]
        )
        return "\n".join(lines)

    title_cell = (
        "✅ Matches Conventional Commits"
        if title_valid
        else "⚠️ Please use `type(scope): summary` (e.g. `fix(client): ...` / `feat(webui): ...`)"
    )
    linked_cell = (
        f"✅ {issue_str}"
        if closing_issues
        else (f"ℹ️ Mentions {issue_str} (use `Fixes #N` to auto-close on merge)" if mentioned_issues else "ℹ️ No linked issue")
    )
    draft_note = " (currently **Draft**)" if draft else ""
    lines = [
        f"👋 Thanks @{author} for opening PR #{pr_number}!{draft_note}",
        "",
        "| Check | Status |",
        "|---|---|",
        f"| **Title format** | {title_cell} |",
        f"| **Change size** | `{size_label}` ({file_count} files, ~{changed_lines} source lines changed) |",
        f"| **Areas** | {areas_str or '—'} |",
        f"| **Linked issue** | {linked_cell} |",
    ]
    hints = []
    if touched_src_cs and not touched_tests:
        hints.append("C# source files under `src/` changed without `tests/` updates — please verify `dotnet test FrpBan.slnx -c Release` and add tests if applicable.")
    if touched_web_src and not touched_embedded_webui:
        hints.append("Files under `web/` changed without updating embedded `src/FrpBan*/WebUi/` bundles — run `cd web && pnpm build` and commit the output so the CI drift check passes.")
    if touched_protocol:
        hints.append("Detected changes in `src/FrpBan.Protocol/` — verify Protocol 2.0 wire compatibility and `ProtocolJsonCompatibilityTests`.")
    if touched_ci_or_release:
        hints.append("CI workflow or release packaging script changed — maintainer review required.")
    if size_label == "size/XL":
        hints.append("Large PR (1000+ lines) — a concise walkthrough in the PR description helps reviewers.")
    if hints:
        lines.append("")
        lines.append("**Notes**:")
        for h in hints:
            lines.append(f"- {h}")
    lines.extend(
        [
            "",
            "<details>",
            "<summary>Maintainer Commands</summary>",
            "",
            "`/triage` · `/label <name>` · `/unlabel <name>` · `/needs-info [reason]` · `/close [reason]` · `/reopen` · `/pin` · `/help`",
            "</details>",
        ]
    )
    return "\n".join(lines)


@dataclass(frozen=True)
class SlashCommand:
    name: str
    args: str


SUPPORTED_COMMANDS = frozenset(
    {
        "needs-info",
        "need-info",
        "more-info",
        "duplicate",
        "dup",
        "wontfix",
        "invalid",
        "close",
        "reopen",
        "label",
        "unlabel",
        "remove-label",
        "pin",
        "unpin",
        "triage",
        "help",
        "bot-help",
    }
)


def parse_slash_commands(body: str) -> list[SlashCommand]:
    """Extract top-level slash commands from a comment, ignoring code blocks and quotes."""
    if not body:
        return []
    commands: list[SlashCommand] = []
    in_fence = False
    for raw_line in body.splitlines():
        stripped = raw_line.strip()
        if stripped.startswith("```"):
            in_fence = not in_fence
            continue
        if in_fence or not stripped or stripped.startswith(">"):
            continue
        m = re.match(r"^/([a-zA-Z][a-zA-Z0-9_-]*)(?:\s+(.*))?$", stripped)
        if not m:
            continue
        cmd = m.group(1).lower()
        if cmd in SUPPORTED_COMMANDS:
            commands.append(SlashCommand(name=cmd, args=(m.group(2) or "").strip()))
    return commands


def parse_label_args(raw_args: str) -> list[str]:
    if not raw_args:
        return []
    try:
        tokens = shlex.split(raw_args)
    except ValueError:
        tokens = raw_args.split()
    labels: list[str] = []
    for tok in tokens:
        for part in tok.split(","):
            cleaned = part.strip()
            if cleaned and cleaned not in labels:
                labels.append(cleaned)
    return labels


def handle_issue_triage(
    client: GitHubClient,
    issue: dict[str, Any],
    *,
    action: str,
    force_comment: bool = False,
) -> None:
    if is_bot_user(issue.get("user")):
        return

    number = int(issue["number"])
    title = str(issue.get("title") or "")
    body = str(issue.get("body") or "")
    author = str(issue["user"]["login"])
    author_assoc = str(issue.get("author_association") or "")
    existing_labels = {str(lbl["name"]) for lbl in (issue.get("labels") or [])}

    labels_to_add: list[str] = []
    inferred_type = infer_issue_type(title, body, existing_labels)
    if inferred_type and inferred_type not in existing_labels:
        labels_to_add.append(inferred_type)

    for area in infer_issue_areas(title, body):
        if area not in existing_labels and area not in labels_to_add:
            labels_to_add.append(area)

    if action == "opened" and not is_maintainer(author_assoc) and "needs-triage" not in existing_labels:
        labels_to_add.append("needs-triage")

    effective_labels = existing_labels | set(labels_to_add)
    completeness = evaluate_bug_completeness(title, body, effective_labels, author_assoc)

    if completeness.applicable and completeness.missing:
        if "needs-more-info" not in existing_labels and "needs-more-info" not in labels_to_add:
            labels_to_add.append("needs-more-info")
    elif completeness.applicable and not completeness.missing and "needs-more-info" in existing_labels:
        client.remove_label(number, "needs-more-info")

    if labels_to_add:
        client.add_labels(number, labels_to_add)

    if action in {"opened", "reopened"} or force_comment or (action == "edited" and completeness.applicable):
        lang = detect_language(title, body)
        comment_body = render_issue_triage_comment(
            lang=lang,
            author=author,
            added_labels=[lbl for lbl in labels_to_add if lbl != "needs-triage"],
            completeness=completeness,
        )
        client.upsert_marked_comment(number, ISSUE_TRIAGE_MARKER, comment_body)


def format_bytes(num_bytes: int) -> str:
    size = max(0, int(num_bytes))
    if size >= 1024 * 1024:
        return f"{size / (1024 * 1024):.1f} MB"
    if size >= 1024:
        return f"{size / 1024:.1f} KB"
    return f"{size} B"


def render_ci_status_block(
    *,
    lang: str,
    repo: str,
    head_sha: str,
    conclusion: str,
    run_id: int,
    run_url: str,
    artifacts: list[dict[str, Any]],
) -> str:
    short_sha = (head_sha or "")[:7]
    active = [a for a in artifacts if not a.get("expired")]
    build_artifact = next(
        (a for a in active if str(a.get("name") or "").startswith("self-contained-")),
        None,
    )

    def artifact_url(artifact: dict[str, Any]) -> str:
        return f"https://github.com/{repo}/actions/runs/{run_id}/artifacts/{artifact['id']}"

    if conclusion == "success":
        if build_artifact:
            art_name = str(build_artifact["name"])
            art_size = format_bytes(int(build_artifact.get("size_in_bytes") or 0))
            art_link = artifact_url(build_artifact)
            line = (
                f"**CI 构建与产物**（`{short_sha}`）：✅ 通过 · "
                f"📦 [下载自包含二进制包 (`{art_name}`, {art_size})]({art_link}) · "
                f"[查看构建日志]({run_url}) *(需登录 GitHub 下载)*"
                if lang == "zh"
                else f"**CI & Artifacts** (`{short_sha}`): ✅ Passed · "
                f"📦 [Download self-contained binaries (`{art_name}`, {art_size})]({art_link}) · "
                f"[View run]({run_url}) *(GitHub login required)*"
            )
        else:
            line = (
                f"**CI 构建与测试**（`{short_sha}`）：✅ 通过 · [查看构建日志]({run_url})"
                if lang == "zh"
                else f"**CI & Tests** (`{short_sha}`): ✅ Passed · [View run]({run_url})"
            )
    elif conclusion in {"failure", "timed_out", "action_required"}:
        line = (
            f"**CI 构建与测试**（`{short_sha}`）：❌ 失败（`{conclusion}`）· [查看失败日志]({run_url})"
            if lang == "zh"
            else f"**CI & Tests** (`{short_sha}`): ❌ Failed (`{conclusion}`) · [View failure logs]({run_url})"
        )
    else:
        line = (
            f"**CI 构建与测试**（`{short_sha}`）：ℹ️ 状态 `{conclusion}` · [查看构建日志]({run_url})"
            if lang == "zh"
            else f"**CI & Tests** (`{short_sha}`): ℹ️ Status `{conclusion}` · [View run]({run_url})"
        )

    return "\n".join(
        [
            CI_STATUS_START,
            f"{CI_SHA_PREFIX}{head_sha} -->",
            line,
            CI_STATUS_END,
        ]
    )


def extract_matching_ci_status_block(comment_body: str, expected_head_sha: str) -> str | None:
    if not expected_head_sha:
        return None
    m = re.search(
        rf"{re.escape(CI_STATUS_START)}.*?{re.escape(CI_STATUS_END)}",
        comment_body or "",
        flags=re.DOTALL,
    )
    if not m:
        return None
    block = m.group(0)
    if f"{CI_SHA_PREFIX}{expected_head_sha} -->" not in block:
        return None
    return block


def inject_ci_status_block(summary_body: str, ci_block: str) -> str:
    pattern = re.compile(
        rf"{re.escape(CI_STATUS_START)}.*?{re.escape(CI_STATUS_END)}",
        flags=re.DOTALL,
    )
    if pattern.search(summary_body):
        return pattern.sub(lambda _: ci_block, summary_body, count=1)
    if "\n<details>" in summary_body:
        return summary_body.replace("\n<details>", f"\n\n{ci_block}\n\n<details>", 1)
    return f"{summary_body.rstrip()}\n\n{ci_block}"


def resolve_prs_for_workflow_run(client: GitHubClient, workflow_run: dict[str, Any]) -> list[dict[str, Any]]:
    head_sha = str(workflow_run.get("head_sha") or "")
    direct_prs = workflow_run.get("pull_requests") or []
    resolved: list[dict[str, Any]] = []
    seen_numbers: set[int] = set()

    for ref in direct_prs:
        num = int(ref["number"])
        if num in seen_numbers:
            continue
        pr_obj = client.get_pull(num)
        if str(pr_obj.get("state") or "") == "open" and (
            not head_sha or str((pr_obj.get("head") or {}).get("sha") or "") == head_sha
        ):
            resolved.append(pr_obj)
            seen_numbers.add(num)

    if resolved or not head_sha:
        return resolved

    # Fork PRs leave workflow_run.pull_requests empty on GitHub; resolve via head owner:branch + SHA
    head_branch = str(workflow_run.get("head_branch") or "")
    head_owner = str(((workflow_run.get("head_repository") or {}).get("owner") or {}).get("login") or "")
    candidates: list[dict[str, Any]] = []
    if head_owner and head_branch:
        candidates = client.list_open_pulls(head=f"{head_owner}:{head_branch}")
    if not candidates:
        candidates = client.list_open_pulls()

    for pr_obj in candidates:
        num = int(pr_obj["number"])
        if num in seen_numbers:
            continue
        if str((pr_obj.get("head") or {}).get("sha") or "") == head_sha:
            resolved.append(pr_obj)
            seen_numbers.add(num)

    return resolved


def handle_pr_triage(
    client: GitHubClient,
    pr: dict[str, Any],
    *,
    action: str,
    ci_status_block: str | None = None,
) -> None:
    if is_bot_user(pr.get("user")):
        return

    number = int(pr["number"])
    title = str(pr.get("title") or "")
    body = str(pr.get("body") or "")
    author = str(pr["user"]["login"])
    draft = bool(pr.get("draft"))
    head_sha = str((pr.get("head") or {}).get("sha") or "")
    existing_labels = {str(lbl["name"]) for lbl in (pr.get("labels") or [])}

    files = client.list_pr_files(number)
    inferred_labels, size_label, changed_lines = infer_pr_labels(title, files)

    for stale_size in SIZE_LABELS:
        if stale_size != size_label and stale_size in existing_labels:
            client.remove_label(number, stale_size)

    to_add = [lbl for lbl in inferred_labels if lbl not in existing_labels]
    if to_add:
        client.add_labels(number, to_add)

    repo_owner = client.repo.split("/", 1)[0]
    requested = {str(u.get("login") or "").casefold() for u in (pr.get("requested_reviewers") or [])}
    if (
        action in {"opened", "ready_for_review"}
        and not draft
        and author.casefold() != repo_owner.casefold()
        and repo_owner.casefold() not in requested
    ):
        client.request_reviewers(number, [repo_owner])

    title_valid, _, _ = check_conventional_title(title)
    closing_issues, mentioned_issues = extract_linked_issues(number, title, body)
    area_labels = sorted(
        lbl for lbl in (existing_labels | set(inferred_labels))
        if lbl.startswith("area/")
    )
    lang = detect_language(title, body)
    summary_body = render_pr_summary_comment(
        lang=lang,
        author=author,
        pr_number=number,
        title=title,
        draft=draft,
        title_valid=title_valid,
        size_label=size_label,
        changed_lines=changed_lines,
        file_count=len(files),
        area_labels=area_labels,
        closing_issues=closing_issues,
        mentioned_issues=mentioned_issues,
        files=files,
    )

    effective_ci_block = ci_status_block
    if effective_ci_block is None and head_sha:
        for comment in client.list_comments(number):
            existing_body = str(comment.get("body") or "")
            if PR_SUMMARY_MARKER in existing_body:
                effective_ci_block = extract_matching_ci_status_block(existing_body, head_sha)
                break
    if effective_ci_block:
        summary_body = inject_ci_status_block(summary_body, effective_ci_block)

    client.upsert_marked_comment(number, PR_SUMMARY_MARKER, summary_body)


def handle_workflow_run(client: GitHubClient, event: dict[str, Any]) -> None:
    if str(event.get("action") or "") != "completed":
        return
    workflow_run = event.get("workflow_run") or {}
    if str(workflow_run.get("event") or "") != "pull_request":
        return

    conclusion = str(workflow_run.get("conclusion") or "")
    if conclusion in {"", "cancelled", "skipped", "neutral"}:
        return

    run_id = int(workflow_run["id"])
    run_url = str(workflow_run.get("html_url") or f"https://github.com/{client.repo}/actions/runs/{run_id}")
    head_sha = str(workflow_run.get("head_sha") or "")

    prs = resolve_prs_for_workflow_run(client, workflow_run)
    if not prs:
        return

    artifacts = client.list_workflow_run_artifacts(run_id)
    for pr_obj in prs:
        if is_bot_user(pr_obj.get("user")):
            continue
        number = int(pr_obj["number"])
        lang = detect_language(str(pr_obj.get("title") or ""), str(pr_obj.get("body") or ""))
        ci_block = render_ci_status_block(
            lang=lang,
            repo=client.repo,
            head_sha=head_sha,
            conclusion=conclusion,
            run_id=run_id,
            run_url=run_url,
            artifacts=artifacts,
        )

        existing_comment = next(
            (c for c in client.list_comments(number) if PR_SUMMARY_MARKER in str(c.get("body") or "")),
            None,
        )
        if existing_comment is not None:
            updated = inject_ci_status_block(str(existing_comment.get("body") or ""), ci_block)
            if updated.strip() != str(existing_comment.get("body") or "").strip():
                client.update_comment(int(existing_comment["id"]), updated)
        else:
            handle_pr_triage(client, pr_obj, action="synchronize", ci_status_block=ci_block)


def handle_issue_comment(client: GitHubClient, event: dict[str, Any]) -> None:
    comment = event.get("comment") or {}
    issue = event.get("issue") or {}
    if is_bot_user(comment.get("user")):
        return

    number = int(issue["number"])
    comment_id = int(comment["id"])
    comment_body = str(comment.get("body") or "")
    comment_author = str(comment["user"]["login"])
    comment_assoc = str(comment.get("author_association") or "")
    issue_author = str((issue.get("user") or {}).get("login") or "")
    existing_labels = {str(lbl["name"]) for lbl in (issue.get("labels") or [])}
    is_pr = "pull_request" in issue
    lang = detect_language(str(issue.get("title") or ""), f"{issue.get('body') or ''}\n{comment_body}")

    # 1. If issue author replies while labeled needs-more-info, clear needs-more-info automatically
    if (
        not is_pr
        and "needs-more-info" in existing_labels
        and comment_author.casefold() == issue_author.casefold()
        and not parse_slash_commands(comment_body)
    ):
        meaningful = re.sub(r"\s+", "", comment_body)
        if len(meaningful) >= 12 or _body_has_diagnostic_evidence(comment_body):
            client.remove_label(number, "needs-more-info")
            if "needs-triage" not in existing_labels:
                client.add_labels(number, ["needs-triage"])
            client.add_comment_reaction(comment_id, "eyes")

    # 2. Maintainer slash commands
    commands = parse_slash_commands(comment_body)
    if not commands or not is_maintainer(comment_assoc):
        return

    any_ok = False
    any_err = False
    for cmd in commands:
        ok = _execute_slash_command(
            client=client,
            cmd=cmd,
            number=number,
            issue=issue,
            is_pr=is_pr,
            lang=lang,
        )
        if ok:
            any_ok = True
        else:
            any_err = True

    if any_err and not any_ok:
        client.add_comment_reaction(comment_id, "confused")
    elif any_ok:
        client.add_comment_reaction(comment_id, "rocket")


def _execute_slash_command(
    *,
    client: GitHubClient,
    cmd: SlashCommand,
    number: int,
    issue: dict[str, Any],
    is_pr: bool,
    lang: str,
) -> bool:
    name = cmd.name
    args = cmd.args

    if name in {"needs-info", "need-info", "more-info"}:
        client.add_labels(number, ["needs-more-info"])
        client.remove_label(number, "needs-triage")
        if lang == "zh":
            msg = (
                f"需要补充更多信息以便继续排查：{args}\n\n"
                if args
                else "请补充完整系统环境、`frp-ban` 版本及脱敏后的日志/配置以便继续排查。\n\n"
            )
            msg += "> 回复补充信息后，机器人会自动移除 `needs-more-info` 标签。"
        else:
            msg = (
                f"Additional information is needed to continue investigating: {args}\n\n"
                if args
                else "Please provide your OS/environment, `frp-ban` version, and redacted logs/config so we can investigate.\n\n"
            )
            msg += "> Once you reply with the requested details, the bot will automatically remove `needs-more-info`."
        client.create_comment(number, msg)
        return True

    if name in {"duplicate", "dup"}:
        m = re.search(r"#?(\d+)", args)
        if not m:
            hint = "用法：`/duplicate #123`" if lang == "zh" else "Usage: `/duplicate #123`"
            client.create_comment(number, hint)
            return False
        target = int(m.group(1))
        client.add_labels(number, ["duplicate"])
        client.remove_label(number, "needs-triage")
        msg = (
            f"此问题与 #{target} 重复，后续进展请移步 #{target} 跟进。"
            if lang == "zh"
            else f"Closing as a duplicate of #{target}. Please follow further updates there."
        )
        client.create_comment(number, msg)
        client.update_issue_state(number, "closed", None if is_pr else "duplicate")
        return True

    if name == "wontfix":
        client.add_labels(number, ["wontfix"])
        client.remove_label(number, "needs-triage")
        if args:
            msg = (
                f"标记为 `wontfix` 并关闭：{args}"
                if lang == "zh"
                else f"Closing as `wontfix`: {args}"
            )
            client.create_comment(number, msg)
        client.update_issue_state(number, "closed", None if is_pr else "not_planned")
        return True

    if name == "invalid":
        client.add_labels(number, ["invalid"])
        client.remove_label(number, "needs-triage")
        if args:
            msg = (
                f"标记为 `invalid` 并关闭：{args}"
                if lang == "zh"
                else f"Closing as `invalid`: {args}"
            )
            client.create_comment(number, msg)
        client.update_issue_state(number, "closed", None if is_pr else "not_planned")
        return True

    if name == "close":
        reason: str | None = None if is_pr else "completed"
        note = args
        if not is_pr and args:
            first, _, rest = args.partition(" ")
            if first.lower() in {"completed", "not_planned", "not-planned"}:
                reason = "not_planned" if first.lower().startswith("not") else "completed"
                note = rest.strip()
        if note:
            client.create_comment(number, note)
        client.remove_label(number, "needs-triage")
        client.update_issue_state(number, "closed", reason)
        return True

    if name == "reopen":
        client.update_issue_state(number, "open")
        client.remove_label(number, "stale")
        return True

    if name == "label":
        requested = parse_label_args(args)
        if not requested:
            hint = "用法：`/label bug area/client`" if lang == "zh" else "Usage: `/label bug area/client`"
            client.create_comment(number, hint)
            return False
        repo_labels = client.get_repo_labels_map()
        valid: list[str] = []
        unknown: list[str] = []
        for item in requested:
            canonical = repo_labels.get(item.casefold())
            if canonical:
                valid.append(canonical)
            else:
                unknown.append(item)
        if valid:
            client.add_labels(number, valid)
            if any(lbl in TYPE_LABELS for lbl in valid):
                client.remove_label(number, "needs-triage")
        if unknown:
            bad_str = ", ".join(f"`{u}`" for u in unknown)
            msg = (
                f"⚠️ 未找到仓库标签：{bad_str}（请先确认 `.github/labels.json` 中是否存在）。"
                if lang == "zh"
                else f"⚠️ Unknown repository label(s): {bad_str} (check `.github/labels.json`)."
            )
            client.create_comment(number, msg)
        return bool(valid)

    if name in {"unlabel", "remove-label"}:
        requested = parse_label_args(args)
        if not requested:
            hint = "用法：`/unlabel needs-more-info`" if lang == "zh" else "Usage: `/unlabel needs-more-info`"
            client.create_comment(number, hint)
            return False
        repo_labels = client.get_repo_labels_map()
        for item in requested:
            canonical = repo_labels.get(item.casefold(), item)
            client.remove_label(number, canonical)
        return True

    if name == "pin":
        client.add_labels(number, ["pinned"])
        client.remove_label(number, "stale")
        return True

    if name == "unpin":
        client.remove_label(number, "pinned")
        return True

    if name == "triage":
        if is_pr:
            pr_obj = client.get_pull(number)
            handle_pr_triage(client, pr_obj, action="synchronize")
        else:
            issue_obj = client.get_issue(number)
            handle_issue_triage(client, issue_obj, action="edited", force_comment=True)
        return True

    if name in {"help", "bot-help"}:
        help_text = (
            "### 🤖 frp-ban 维护者机器人指令\n\n"
            "| 指令 | 作用 |\n"
            "|---|---|\n"
            "| `/needs-info [说明]` | 标记 `needs-more-info` 并提醒作者补充日志/环境信息 |\n"
            "| `/duplicate #N` | 标记 `duplicate`、关联原 Issue 并关闭 |\n"
            "| `/wontfix [原因]` | 标记 `wontfix` 并以 `not_planned` 关闭 |\n"
            "| `/invalid [原因]` | 标记 `invalid` 并以 `not_planned` 关闭 |\n"
            "| `/close [completed\\|not_planned] [说明]` | 关闭当前 Issue / PR |\n"
            "| `/reopen` | 重新打开并移除 `stale` 标签 |\n"
            "| `/label <标签...>` / `/unlabel <标签...>` | 添加或移除已有仓库标签（含空格请加引号） |\n"
            "| `/pin` / `/unpin` | 添加或移除 `pinned`（免于 Stale 自动关闭） |\n"
            "| `/triage` | 重新执行自动打标与机器人摘要刷新 |"
            if lang == "zh"
            else "### 🤖 frp-ban Maintainer Bot Commands\n\n"
            "| Command | Action |\n"
            "|---|---|\n"
            "| `/needs-info [reason]` | Add `needs-more-info` and ask author for redacted logs/environment |\n"
            "| `/duplicate #N` | Mark as duplicate of `#N` and close |\n"
            "| `/wontfix [reason]` | Label `wontfix` and close as `not_planned` |\n"
            "| `/invalid [reason]` | Label `invalid` and close as `not_planned` |\n"
            "| `/close [completed\\|not_planned] [reason]` | Close the issue or PR |\n"
            "| `/reopen` | Reopen and remove `stale` |\n"
            "| `/label <labels...>` / `/unlabel <labels...>` | Add or remove repository labels |\n"
            "| `/pin` / `/unpin` | Toggle `pinned` (exempt from stale auto-close) |\n"
            "| `/triage` | Re-run auto-labeling and refresh the bot summary comment |"
        )
        client.create_comment(number, help_text)
        return True

    return False


def run_pr_title_check(event: dict[str, Any]) -> int:
    pr = event.get("pull_request") or {}
    title = str(pr.get("title") or "")
    draft = bool(pr.get("draft"))
    valid, cc_type, cc_scope = check_conventional_title(title)

    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if valid:
        scope_part = f"({cc_scope})" if cc_scope else ""
        msg = f"PR title matches Conventional Commits: `{cc_type}{scope_part}` — `{title}`"
        print(msg)
        if summary_path:
            with open(summary_path, "a", encoding="utf-8") as fh:
                fh.write(f"### PR Title Check\n- ✅ {msg}\n")
        return 0

    guidance = (
        f"PR title '{title}' does not follow Conventional Commits "
        "(expected: `feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert(optional-scope): description`, "
        "e.g. `fix(client): persist ban history across restarts`)."
    )
    if draft:
        print(f"::warning::{guidance} (allowed while PR is Draft)")
        if summary_path:
            with open(summary_path, "a", encoding="utf-8") as fh:
                fh.write(f"### PR Title Check\n- ⚠️ {guidance}\n- Allowed while PR is in **Draft** status.\n")
        return 0

    print(f"::error::{guidance}")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write(f"### PR Title Check\n- ❌ {guidance}\n")
    return 1


def dispatch_event(client: GitHubClient, event_name: str, event: dict[str, Any]) -> None:
    action = str(event.get("action") or "")
    if event_name == "issues":
        if action in {"opened", "edited", "reopened"}:
            handle_issue_triage(client, event["issue"], action=action)
    elif event_name in {"pull_request_target", "pull_request"}:
        if action in {"opened", "edited", "reopened", "synchronize", "ready_for_review"}:
            handle_pr_triage(client, event["pull_request"], action=action)
    elif event_name == "issue_comment":
        if action == "created":
            handle_issue_comment(client, event)
    elif event_name == "workflow_run":
        handle_workflow_run(client, event)
    else:
        print(f"Ignoring unsupported event: {event_name} ({action})")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="frp-ban Issue/PR automation bot")
    parser.add_argument(
        "--check-pr-title",
        action="store_true",
        help="Validate pull_request.title against Conventional Commits and exit non-zero on non-draft violation",
    )
    parser.add_argument(
        "--event-name",
        default=os.environ.get("GITHUB_EVENT_NAME", ""),
        help="GitHub Actions event name",
    )
    parser.add_argument(
        "--event-path",
        default=os.environ.get("GITHUB_EVENT_PATH", ""),
        help="Path to GitHub Actions event JSON payload",
    )
    parser.add_argument(
        "--repo",
        default=os.environ.get("GITHUB_REPOSITORY", ""),
        help="owner/repo",
    )
    args = parser.parse_args(argv)

    if not args.event_path:
        raise BotApiError("Missing --event-path or GITHUB_EVENT_PATH.")
    event = json.loads(Path(args.event_path).read_text(encoding="utf-8"))

    if args.check_pr_title:
        return run_pr_title_check(event)

    if not args.repo:
        raise BotApiError("Missing --repo or GITHUB_REPOSITORY.")
    token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN") or ""
    if not token:
        raise BotApiError("Missing GITHUB_TOKEN or GH_TOKEN environment variable.")

    client = GitHubClient(repo=args.repo, token=token)
    dispatch_event(client, args.event_name, event)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except BotApiError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        raise SystemExit(1)
