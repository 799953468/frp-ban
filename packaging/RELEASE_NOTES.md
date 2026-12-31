# v2.1.0

v2.1.0 adds an opt-in client observability and rule-testing Web UI, rebuilds
both the client and server Web UIs with React, HeroUI v3 and Tailwind CSS v4,
and brings shared log-source monitoring, zero-downtime rule hot reload,
multi-node attribution, WAL-backed ban persistence, and bulk unbanning.
**This release is fully wire-compatible with v2.0.0 (Protocol 2.0).**

## New Features

- **Embedded Client Web UI (opt-in):** Enable `ClientSettings.WebUi.Enabled`
  with its own `ClientSettings.WebUi.Token` (separate from the TLS token) to
  serve a hardened management console (default `http://127.0.0.1:9001/`):
  - **Banned clients:** Track IPs detected and submitted by this node since
    startup with rule attribution, delivery status (`Applied`, `AlreadyBanned`,
    `Pending`, `Retrying`, `Exempt`, `Invalid`, `CapacityReached`), trigger
    counts, expiry, one-click IP copy, and jump-to-logs filtering.
  - **Live logs:** Stream client operational logs and monitored source lines
    over authenticated SSE with a source sidebar, pinned side-by-side split
    pane, regex (`.*`) and inverse (`!=`) search with highlighting, quick
    level filters, repeat folding (`×N`), inline JSON formatting with a
    slide-over details drawer, interactive volume histogram time-range filter,
    and log export.
  - **Isolated rule tester:** Dry-run loaded rules or custom YAML against
    sample lines or recent real lines from the live buffer without mutating
    live counters or sending bans to the server.
- **Rebuilt Client & Server Web UIs:** Both consoles now share a unified
  pnpm monorepo (`web/packages/shared`, `web/client`, `web/server`) built with
  Vite, React 19, HeroUI v3 and Tailwind CSS v4, featuring light/dark themes
  and live Chinese/English language switching while remaining embedded in the
  .NET binaries with zero runtime Node dependency.
- **Client rule hot reload:** Reload `rules.d/*.yaml` without restarting the
  client or losing in-memory ban tracking and live logs via
  `POST /api/rules/reload` (or the Rule tester toolbar) and POSIX `SIGHUP`
  (`systemctl reload frp-ban-client`). Invalid reloads are rejected while
  keeping existing rules active.
- **Multi-node attribution & online nodes:** Clients announce an optional
  `ClientSettings.NodeName` (defaulting to the host machine name) in `HELLO`
  (wire-compatible with v2.0.0 peers). The server tracks active client
  sessions at `GET /admin/api/nodes`, records `sourceNode` on bans, and lets
  operators filter bans by reporting node or manual origin in the server Web UI.
- **Server batch unban & export:** Remove up to 500 IPs in a single persisted
  batch via `POST /admin/api/bans/batch-remove` or multi-row selection in the
  server Web UI, and export filtered bans as CSV or JSON.

## Performance & Reliability

- **Shared log-source monitoring:** Enabled client rules targeting the same
  file path or systemd journal unit now share a single `FileLogMonitor` or
  `JournalLogMonitor` with line fan-out, eliminating duplicate file watchers,
  disk reads, and duplicate unmatched lines in the live log stream.
- **WAL-backed server ban persistence:** `BanService` now appends incremental
  NDJSON mutations to `bans.json.wal` (`WriteThrough`) and compacts atomically
  back into `bans.json` every `PluginSettings.WalCompactionThreshold` writes
  (default `256`), on expiry sweeps, when emptied, and on clean shutdown.
  Startup replays both snapshot and WAL and tolerates a truncated trailing
  WAL line after unexpected power loss.
- **Precompressed Web UI assets & ETag caching:** Both server and client
  precompress embedded `index.html`, `app.js`, and `app.css` into Brotli and
  Gzip at startup and serve `ETag` + `304 Not Modified` (`Cache-Control: no-cache`,
  `Vary: Accept-Encoding`) while keeping `Cache-Control: no-store` on all API
  endpoints.

## Security & Dependencies

- Updated `YamlDotNet` from `18.1.0` to `18.1.2` (fixes `GHSA-r5w3-c3gf-w53h`).
- Updated `Serilog` (`4.4.2`), `Serilog.AspNetCore` (`11.0.1`),
  `Serilog.Extensions.Logging` (`11.0.1`), `Serilog.Sinks.File` (`8.0.0`),
  `Serilog.Sinks.Console` (`6.1.2`), `Serilog.Sinks.Async` (`2.2.0`),
  `Microsoft.Extensions.Logging` (`11.0.1`), `Microsoft.NET.Test.Sdk`
  (`18.13.0`), and `xunit.runner.visualstudio` (`4.0.2`).
- Added CI verification (`web` job) to ensure `web/` TypeScript builds and
  embedded `src/*/WebUi` assets stay in sync.

## Upgrade Notes

1. v2.1.0 is backward-compatible with v2.0.0; server and clients can be
   upgraded in any order (upgrade both to enable `sourceNode` attribution and
   live connected-node reporting).
2. Existing `bans.json` files, `rules.d/*.yaml` rules, and server Web UI
   configurations require no migration.
3. Client Web UI remains disabled by default; configure
   `ClientSettings.WebUi.Enabled = true` and a dedicated
   `ClientSettings__WebUi__Token` to opt in.
4. On Linux systemd hosts, the updated `frp-ban-client.service` adds
   `ExecReload=/bin/kill -HUP $MAINPID` for zero-downtime `systemctl reload`.
