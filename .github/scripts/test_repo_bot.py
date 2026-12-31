#!/usr/bin/env python3
"""Unit tests for .github/scripts/repo_bot.py and sync_labels.py."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path
from typing import Any

SCRIPTS_DIR = Path(__file__).resolve().parent
GITHUB_DIR = SCRIPTS_DIR.parent
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

import repo_bot  # noqa: E402
import sync_labels  # noqa: E402


class FakeGitHubClient:
    def __init__(self, repo: str = "799953468/frp-ban") -> None:
        self.repo = repo
        self.added_labels: list[tuple[int, list[str]]] = []
        self.removed_labels: list[tuple[int, str]] = []
        self.comments: dict[int, list[dict[str, Any]]] = {}
        self.created_comments: list[tuple[int, str]] = []
        self.updated_comments: list[tuple[int, str]] = []
        self.reactions: list[tuple[int, str]] = []
        self.state_updates: list[tuple[int, str, str | None]] = []
        self.requested_reviewers: list[tuple[int, list[str]]] = []
        self.pr_files: dict[int, list[dict[str, Any]]] = {}
        self.pulls: dict[int, dict[str, Any]] = {}
        self.issues: dict[int, dict[str, Any]] = {}
        self.artifacts: dict[int, list[dict[str, Any]]] = {}
        self.repo_labels: dict[str, str] = {
            spec.name.casefold(): spec.name
            for spec in sync_labels.load_label_specs(GITHUB_DIR / "labels.json")
        }
        self._next_comment_id = 100

    def get_repo_labels_map(self) -> dict[str, str]:
        return self.repo_labels

    def get_issue(self, number: int) -> dict[str, Any]:
        return self.issues[number]

    def get_pull(self, number: int) -> dict[str, Any]:
        return self.pulls[number]

    def list_open_pulls(self, *, head: str | None = None) -> list[dict[str, Any]]:
        result = [p for p in self.pulls.values() if p.get("state", "open") == "open"]
        if head:
            owner, _, branch = head.partition(":")
            result = [
                p for p in result
                if ((p.get("head") or {}).get("user") or {}).get("login") == owner
                and (p.get("head") or {}).get("ref") == branch
            ]
        return result

    def list_workflow_run_artifacts(self, run_id: int) -> list[dict[str, Any]]:
        return list(self.artifacts.get(run_id, []))

    def list_pr_files(self, pr_number: int) -> list[dict[str, Any]]:
        return list(self.pr_files.get(pr_number, []))

    def add_labels(self, number: int, labels: list[str]) -> list[str]:
        unique = [lbl for lbl in dict.fromkeys(labels) if lbl]
        self.added_labels.append((number, unique))
        return unique

    def remove_label(self, number: int, label: str) -> None:
        self.removed_labels.append((number, label))

    def list_comments(self, number: int) -> list[dict[str, Any]]:
        return list(self.comments.get(number, []))

    def create_comment(self, number: int, body: str) -> dict[str, Any]:
        cid = self._next_comment_id
        self._next_comment_id += 1
        record = {"id": cid, "body": body}
        self.comments.setdefault(number, []).append(record)
        self.created_comments.append((number, body))
        return record

    def update_comment(self, comment_id: int, body: str) -> dict[str, Any]:
        self.updated_comments.append((comment_id, body))
        for items in self.comments.values():
            for item in items:
                if item["id"] == comment_id:
                    item["body"] = body
                    return item
        return {"id": comment_id, "body": body}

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
        self.reactions.append((comment_id, reaction))

    def update_issue_state(self, number: int, state: str, state_reason: str | None = None) -> None:
        self.state_updates.append((number, state, state_reason))

    def request_reviewers(self, pr_number: int, reviewers: list[str]) -> None:
        self.requested_reviewers.append((pr_number, reviewers))


class LabelsSyncTests(unittest.TestCase):
    def test_repo_labels_json_is_valid_and_covers_all_bot_labels(self) -> None:
        specs = sync_labels.load_label_specs(GITHUB_DIR / "labels.json")
        names = {s.name for s in specs}

        for required in (
            *repo_bot.TYPE_LABELS,
            *repo_bot.SIZE_LABELS,
            "needs-triage",
            "needs-more-info",
            "stale",
            "pinned",
            "duplicate",
            "invalid",
            "wontfix",
            *(lbl for _, lbl in repo_bot.DROPDOWN_AREA_MAP),
            *(lbl for lbl, _ in repo_bot.AREA_KEYWORD_RULES),
            *(lbl for _, lbl in repo_bot.PR_PATH_RULES),
        ):
            self.assertIn(required, names, f"Bot label '{required}' missing from .github/labels.json")

        for labels in repo_bot.SCOPE_TO_LABELS.values():
            for lbl in labels:
                self.assertIn(lbl, names, f"Scope label '{lbl}' missing from .github/labels.json")

    def test_compute_sync_plan_upsert_and_prune(self) -> None:
        desired = [
            sync_labels.LabelSpec("bug", "d73a4a", "Bug desc"),
            sync_labels.LabelSpec("area/server", "1d76db", "Server desc"),
        ]
        existing = [
            {"name": "bug", "color": "d73a4a", "description": "Bug desc"},
            {"name": "area/server", "color": "000000", "description": "Old"},
            {"name": "legacy-label", "color": "ffffff", "description": "Unused"},
        ]
        plan = sync_labels.compute_sync_plan(desired, existing, prune=False)
        self.assertEqual(plan.to_create, [])
        self.assertEqual([c for c, _ in plan.to_update], ["area/server"])
        self.assertEqual(plan.unchanged, ["bug"])
        self.assertEqual(plan.to_delete, [])

        pruned = sync_labels.compute_sync_plan(desired, existing, prune=True)
        self.assertEqual(pruned.to_delete, ["legacy-label"])


class IssueTriageTests(unittest.TestCase):
    def test_detect_language_ignores_bilingual_form_boilerplate(self) -> None:
        english_form = (
            "### frp-ban 版本 / frp-ban Version\n\nv2.2.0\n\n"
            "### 涉及模块 / Affected Area\n\n客户端监听 / 投递 / 持久化与热重载 (Client)\n\n"
            "### 问题描述与复现步骤 / Description & Steps to Reproduce\n\n"
            "Client fails to reload rules when symlink target changes.\n"
        )
        self.assertEqual(repo_bot.detect_language("Rule hot reload fails on symlink", english_form), "en")

        zh_form = (
            "### 问题描述与复现步骤 / Description & Steps to Reproduce\n\n"
            "客户端热重载规则后，监控文件句柄没有正确切换。\n"
        )
        self.assertEqual(repo_bot.detect_language("热重载异常", zh_form), "zh")

    def test_incomplete_bug_report_adds_needs_more_info_and_clears_on_reply(self) -> None:
        client = FakeGitHubClient()
        issue = {
            "number": 42,
            "title": "客户端无法同步封禁",
            "body": (
                "### frp-ban 版本 / frp-ban Version\n\nv2.2.0\n\n"
                "### 操作系统与部署环境 / OS & Deployment Environment\n\nDebian 12\n\n"
                "### 涉及模块 / Affected Area\n\n客户端监听 / 投递 / 持久化与热重载 (Client)\n\n"
                "### 问题描述与复现步骤 / Description & Steps to Reproduce\n\n"
                "启动后点击同步服务端没有反应，怀疑是网络或配置问题。\n\n"
                "### 日志与相关配置（请务必脱敏 Token/私钥）/ Logs & Redacted Config\n\n_No response_\n"
            ),
            "user": {"login": "reporter", "type": "User"},
            "author_association": "NONE",
            "labels": [{"name": "bug"}],
        }
        repo_bot.handle_issue_triage(client, issue, action="opened")

        added = client.added_labels[-1][1]
        self.assertIn("area/client", added)
        self.assertIn("needs-triage", added)
        self.assertIn("needs-more-info", added)
        self.assertEqual(len(client.created_comments), 1)
        self.assertIn("needs-more-info", client.created_comments[0][1])

        # Author replies with logs -> needs-more-info removed automatically
        issue["labels"].append({"name": "needs-more-info"})
        repo_bot.handle_issue_comment(
            client,
            {
                "issue": issue,
                "comment": {
                    "id": 999,
                    "body": "补充日志：\n```\n[02:18:30 ERR] Ban sync exchange failed\n```",
                    "user": {"login": "reporter", "type": "User"},
                    "author_association": "NONE",
                },
            },
        )
        self.assertIn((42, "needs-more-info"), client.removed_labels)
        self.assertIn((999, "eyes"), client.reactions)


class PullRequestTests(unittest.TestCase):
    def test_pr_title_check_enforces_conventional_commits_when_ready(self) -> None:
        self.assertEqual(
            repo_bot.run_pr_title_check({"pull_request": {"title": "fix(client): flush ban history on stop", "draft": False}}),
            0,
        )
        self.assertEqual(
            repo_bot.run_pr_title_check({"pull_request": {"title": "WIP bad title", "draft": True}}),
            0,
        )
        self.assertEqual(
            repo_bot.run_pr_title_check({"pull_request": {"title": "Bad title without prefix", "draft": False}}),
            1,
        )

    def test_pr_size_ignores_lockfiles_and_embedded_webui_bundles(self) -> None:
        files = [
            {"filename": "web/pnpm-lock.yaml", "additions": 2500, "deletions": 100},
            {"filename": "src/FrpBan.Client/WebUi/app.js", "additions": 5000, "deletions": 4000},
            {"filename": "src/FrpBan/WebUi/app.css", "additions": 3000, "deletions": 3000},
            {"filename": "web/client/src/App.tsx", "additions": 15, "deletions": 2},
        ]
        size_label, changed = repo_bot.compute_pr_size_label(files)
        self.assertEqual(size_label, "size/XS")
        self.assertEqual(changed, 17)

    def test_pr_triage_labels_hints_and_ci_status_injection(self) -> None:
        client = FakeGitHubClient()
        head_sha = "abcdef1234567890"
        pr = {
            "number": 7,
            "state": "open",
            "title": "feat(webui): add dark mode toggle",
            "body": "Fixes #12\nAdds dark mode switcher to the console.",
            "draft": False,
            "user": {"login": "contributor", "type": "User"},
            "labels": [],
            "requested_reviewers": [],
            "head": {"sha": head_sha, "ref": "feat-dark", "user": {"login": "contributor"}},
        }
        client.pulls[7] = pr
        client.pr_files[7] = [
            {"filename": "web/client/src/App.tsx", "additions": 45, "deletions": 10},
            {"filename": "src/FrpBan.Protocol/Messages/HelloMessage.cs", "additions": 5, "deletions": 1},
        ]

        repo_bot.handle_pr_triage(client, pr, action="opened")
        added = client.added_labels[-1][1]
        self.assertIn("enhancement", added)
        self.assertIn("area/webui", added)
        self.assertIn("area/protocol", added)
        self.assertIn("size/S", added)
        self.assertEqual(client.requested_reviewers, [(7, ["799953468"])])

        summary = client.created_comments[0][1]
        self.assertIn("src/FrpBan*/WebUi/", summary)
        self.assertIn("Protocol 2.0", summary)
        self.assertIn("#12", summary)

        # Simulate fork workflow_run completion (empty pull_requests array in payload)
        client.artifacts[555] = [
            {"id": 888, "name": "self-contained-linux-x64", "size_in_bytes": 42_000_000, "expired": False}
        ]
        repo_bot.handle_workflow_run(
            client,
            {
                "action": "completed",
                "workflow_run": {
                    "id": 555,
                    "event": "pull_request",
                    "conclusion": "success",
                    "head_sha": head_sha,
                    "head_branch": "feat-dark",
                    "head_repository": {"owner": {"login": "contributor"}},
                    "html_url": "https://github.com/799953468/frp-ban/actions/runs/555",
                    "pull_requests": [],
                },
            },
        )
        self.assertEqual(len(client.updated_comments), 1)
        updated_body = client.updated_comments[0][1]
        self.assertIn("self-contained-linux-x64", updated_body)
        self.assertIn("abcdef1", updated_body)


class SlashCommandTests(unittest.TestCase):
    def test_maintainer_slash_commands_and_non_maintainer_ignored(self) -> None:
        client = FakeGitHubClient()
        issue = {
            "number": 15,
            "title": "TLS error",
            "body": "Handshake failed",
            "user": {"login": "someone", "type": "User"},
            "labels": [{"name": "needs-triage"}],
        }

        # Non-maintainer command must be ignored
        repo_bot.handle_issue_comment(
            client,
            {
                "issue": issue,
                "comment": {
                    "id": 1,
                    "body": "/duplicate #3",
                    "user": {"login": "someone", "type": "User"},
                    "author_association": "NONE",
                },
            },
        )
        self.assertEqual(client.state_updates, [])

        # Maintainer command executes cleanly
        repo_bot.handle_issue_comment(
            client,
            {
                "issue": issue,
                "comment": {
                    "id": 2,
                    "body": "/label area/protocol\n/duplicate #3",
                    "user": {"login": "799953468", "type": "User"},
                    "author_association": "OWNER",
                },
            },
        )
        self.assertIn((15, ["area/protocol"]), client.added_labels)
        self.assertIn((15, ["duplicate"]), client.added_labels)
        self.assertIn((15, "closed", "duplicate"), client.state_updates)
        self.assertIn((2, "rocket"), client.reactions)

    def test_cli_check_pr_title_entrypoint(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            event_file = Path(tmp) / "event.json"
            event_file.write_text(
                json.dumps({"pull_request": {"title": "feat(server): add WAL compaction", "draft": False}}),
                encoding="utf-8",
            )
            code = repo_bot.main(["--check-pr-title", "--event-path", str(event_file)])
            self.assertEqual(code, 0)


if __name__ == "__main__":
    unittest.main()
