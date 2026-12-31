#!/usr/bin/env python3
"""Synchronize declarative GitHub repository labels from .github/labels.json.

Uses only the Python standard library and GitHub REST API via GITHUB_TOKEN.
By default performs non-destructive upsert (create missing, update changed color/description).
Pass --prune to remove repository labels not declared in labels.json.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Any

HEX_COLOR_RE = re.compile(r"^[0-9a-fA-F]{6}$")
API_BASE = "https://api.github.com"


@dataclass(frozen=True)
class LabelSpec:
    name: str
    color: str
    description: str


class LabelSyncError(RuntimeError):
    pass


def load_label_specs(path: Path) -> list[LabelSpec]:
    raw = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(raw, list):
        raise LabelSyncError(f"{path} must contain a JSON array of label objects.")

    specs: list[LabelSpec] = []
    seen: set[str] = set()
    for idx, entry in enumerate(raw):
        if not isinstance(entry, dict):
            raise LabelSyncError(f"Entry #{idx} in {path} is not an object.")
        name = str(entry.get("name", "")).strip()
        color = str(entry.get("color", "")).strip().lstrip("#").lower()
        description = str(entry.get("description", "")).strip()
        if not name:
            raise LabelSyncError(f"Entry #{idx} has empty label name.")
        if not HEX_COLOR_RE.match(color):
            raise LabelSyncError(f"Label '{name}' has invalid 6-digit hex color '{color}'.")
        if len(description) > 100:
            raise LabelSyncError(
                f"Label '{name}' description exceeds GitHub's 100-char limit ({len(description)} chars)."
            )
        key = name.casefold()
        if key in seen:
            raise LabelSyncError(f"Duplicate label name (case-insensitive): '{name}'.")
        seen.add(key)
        specs.append(LabelSpec(name=name, color=color, description=description))
    return specs


class GitHubApiClient:
    def __init__(self, repo: str, token: str, api_base: str = API_BASE) -> None:
        self.repo = repo
        self.token = token
        self.api_base = api_base.rstrip("/")

    def request(
        self,
        method: str,
        path: str,
        payload: dict[str, Any] | None = None,
    ) -> tuple[Any, dict[str, str]]:
        url = f"{self.api_base}{path}" if path.startswith("/") else path
        headers = {
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {self.token}",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "frp-ban-Label-Sync",
        }
        data: bytes | None = None
        if payload is not None:
            data = json.dumps(payload).encode("utf-8")
            headers["Content-Type"] = "application/json"

        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                body = resp.read().decode("utf-8").strip()
                resp_headers = {k.lower(): v for k, v in resp.headers.items()}
                return (json.loads(body) if body else None), resp_headers
        except urllib.error.HTTPError as exc:
            err_body = exc.read().decode("utf-8", errors="replace").strip()
            raise LabelSyncError(f"GitHub API {method} {url} failed ({exc.code}): {err_body}") from exc

    def list_labels(self) -> list[dict[str, Any]]:
        labels: list[dict[str, Any]] = []
        page = 1
        while True:
            batch, _ = self.request(
                "GET",
                f"/repos/{self.repo}/labels?per_page=100&page={page}",
            )
            if not batch:
                break
            labels.extend(batch)
            if len(batch) < 100:
                break
            page += 1
        return labels

    def create_label(self, spec: LabelSpec) -> None:
        self.request(
            "POST",
            f"/repos/{self.repo}/labels",
            {
                "name": spec.name,
                "color": spec.color,
                "description": spec.description,
            },
        )

    def update_label(self, current_name: str, spec: LabelSpec) -> None:
        encoded = urllib.parse.quote(current_name, safe="")
        self.request(
            "PATCH",
            f"/repos/{self.repo}/labels/{encoded}",
            {
                "new_name": spec.name,
                "color": spec.color,
                "description": spec.description,
            },
        )

    def delete_label(self, name: str) -> None:
        encoded = urllib.parse.quote(name, safe="")
        self.request("DELETE", f"/repos/{self.repo}/labels/{encoded}")


@dataclass
class SyncPlan:
    to_create: list[LabelSpec]
    to_update: list[tuple[str, LabelSpec]]
    unchanged: list[str]
    to_delete: list[str]


def compute_sync_plan(
    desired: list[LabelSpec],
    existing: list[dict[str, Any]],
    *,
    prune: bool = False,
) -> SyncPlan:
    existing_by_key: dict[str, dict[str, Any]] = {
        str(item["name"]).casefold(): item for item in existing
    }
    desired_keys = {spec.name.casefold() for spec in desired}

    to_create: list[LabelSpec] = []
    to_update: list[tuple[str, LabelSpec]] = []
    unchanged: list[str] = []

    for spec in desired:
        cur = existing_by_key.get(spec.name.casefold())
        if cur is None:
            to_create.append(spec)
            continue

        cur_name = str(cur.get("name", ""))
        cur_color = str(cur.get("color", "")).strip().lstrip("#").lower()
        cur_desc = str(cur.get("description") or "").strip()
        if cur_name != spec.name or cur_color != spec.color or cur_desc != spec.description:
            to_update.append((cur_name, spec))
        else:
            unchanged.append(spec.name)

    to_delete: list[str] = []
    if prune:
        for key, item in existing_by_key.items():
            if key not in desired_keys:
                to_delete.append(str(item["name"]))
        to_delete.sort()

    return SyncPlan(
        to_create=to_create,
        to_update=to_update,
        unchanged=unchanged,
        to_delete=to_delete,
    )


def apply_sync_plan(client: GitHubApiClient, plan: SyncPlan, *, dry_run: bool = False) -> None:
    prefix = "[DRY-RUN] " if dry_run else ""
    for spec in plan.to_create:
        print(f"{prefix}CREATE {spec.name} (#{spec.color}): {spec.description}")
        if not dry_run:
            client.create_label(spec)
    for current_name, spec in plan.to_update:
        print(f"{prefix}UPDATE {current_name} -> {spec.name} (#{spec.color}): {spec.description}")
        if not dry_run:
            client.update_label(current_name, spec)
    for name in plan.to_delete:
        print(f"{prefix}DELETE {name}")
        if not dry_run:
            client.delete_label(name)
    print(
        f"{prefix}Summary: create={len(plan.to_create)}, update={len(plan.to_update)}, "
        f"unchanged={len(plan.unchanged)}, delete={len(plan.to_delete)}"
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Sync repository labels from .github/labels.json")
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""), help="owner/repo")
    parser.add_argument("--labels-file", default=".github/labels.json", help="Path to labels JSON")
    parser.add_argument("--dry-run", action="store_true", help="Print changes without calling write APIs")
    parser.add_argument("--prune", action="store_true", help="Delete labels absent from labels.json")
    args = parser.parse_args(argv)

    specs = load_label_specs(Path(args.labels_file))
    if not args.repo:
        raise LabelSyncError("Missing --repo or GITHUB_REPOSITORY.")
    token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN") or ""
    if not token:
        raise LabelSyncError("Missing GITHUB_TOKEN or GH_TOKEN environment variable.")

    client = GitHubApiClient(repo=args.repo, token=token)
    existing = client.list_labels()
    plan = compute_sync_plan(specs, existing, prune=args.prune)
    apply_sync_plan(client, plan, dry_run=args.dry_run)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except LabelSyncError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        raise SystemExit(1)
