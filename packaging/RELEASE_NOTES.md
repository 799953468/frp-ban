# v2.2.0

v2.2.0 adds persistent client ban history across restarts and backward-compatible
server-to-client active ban synchronization over TLS. **This release is fully
wire-compatible with v2.0.0 and v2.1.0 (Protocol 2.0).**

## New Features

- **Persistent client ban history:** `ClientBanTracker` now saves tracked bans
  atomically to disk (`ClientSettings.BanHistoryPath`) using debounced
  `WriteThrough` temp-file swaps and flushes pending changes on graceful
  shutdown, preserving rule attribution, trigger counts, delivery statuses, and
  expiry timestamps across client restarts.
  - When `ClientSettings.BanHistoryPath` is omitted (`null`), the client
    automatically stores `ban-history.json` alongside `AppLogPath` so existing
    installations gain persistence with zero configuration changes. Set
    `BanHistoryPath` to `""` to disable local persistence.
  - Packaged Linux builds default to `/var/lib/frp-ban-client/ban-history.json`
    (with `/var/lib/frp-ban-client` added to `postinstall.sh` and systemd
    `ReadWritePaths`), and portable archives default to `data/ban-history.json`.
- **Automatic & on-demand server ban sync (`ban-sync`):**
  - Servers now advertise optional `"ban-sync"` capability in `HELLO`
    (omitted when absent, remaining byte-compatible with v2.0/v2.1 peers) and
    serve paginated active bans via `SyncBansRequest` (`0x07`) /
    `SyncBansResponse` (`0x08`) within the 64 KiB frame budget.
  - Clients automatically synchronize their own node's active bans upon TLS
    connection/reconnection, importing missing bans, refreshing server-extended
    expiries, and reconciling bans manually removed on the server.
  - Clients connected to older servers without `"ban-sync"` skip sync cleanly
    while keeping full local persistence.
- **Client Web UI sync controls:** Added `POST /api/bans/sync` (supporting
  `{ "includeAllNodes": false | true }`) and a **Sync server** dropdown in the
  client Banned Clients toolbar to pull either this node's bans or all active
  server bans (including pre-v2.1 legacy bans and manual bans) on demand,
  preserving imported legacy/manual entries across subsequent node-scoped
  reconnect syncs.

## Upgrade Notes

1. v2.2.0 is wire-compatible with v2.0.0 and v2.1.0; upgrade the server and
   clients in any order (upgrade both to enable `ban-sync`).
2. Existing client configurations require no changes; `ban-history.json` is
   created automatically beside `AppLogPath` unless `BanHistoryPath` is set.
3. To bring pre-v2.1 legacy server bans (which had no `sourceNode` tag) into
   an upgraded client, use **Sync server → Sync all active server bans** in the
   client Web UI.
