import {
  Alert,
  Button,
  Card,
  Checkbox,
  Chip,
  CloseButton,
  Dropdown,
  Label,
  ListBox,
  SearchField,
  Select,
  type Selection,
  Spinner,
  Table,
  Tooltip,
} from "@heroui/react";
import {
  Ban,
  Check,
  Clock,
  Copy,
  Download,
  Infinity as InfinityIcon,
  Plus,
  Radio,
  RefreshCw,
  Server,
  ShieldAlert,
  Timer,
  Trash2,
} from "lucide-react";
import { useState } from "react";
import { copyText, downloadTextFile } from "../lib/api";
import {
  formatDateTime24,
  formatDuration,
  formatRelativeTime,
  getDict,
  type Lang,
} from "../lib/i18n";
import type { BanEntry, BanKindFilter, BanListResponse, ConnectedNodeSnapshot } from "../types/api";

interface BanManagementViewProps {
  lang: Lang;
  data: BanListResponse | null;
  connectedNodes: ConnectedNodeSnapshot[];
  loading: boolean;
  error: string;
  feedback: string;
  updatedAt: string;
  search: string;
  kind: BanKindFilter;
  nodeFilter: string;
  pageSize: number;
  selectedIps: Set<string>;
  onDismissFeedback: () => void;
  onSearchChange: (value: string) => void;
  onKindChange: (value: BanKindFilter) => void;
  onNodeFilterChange: (value: string) => void;
  onPageSizeChange: (size: number) => void;
  onClearFilters: () => void;
  onPageChange: (page: number) => void;
  onRefresh: () => void;
  onOpenAddBan: () => void;
  onRequestRemove: (entry: BanEntry) => void;
  onReplaceSelection: (next: Set<string>) => void;
  onClearSelection: () => void;
  onRequestBatchRemove: () => void;
}

function escapeCsvCell(value: string): string {
  if (/[",\r\n]/.test(value)) {
    return `"${value.replace(/"/g, '""')}"`;
  }
  return value;
}

export function BanManagementView({
  lang,
  data,
  connectedNodes,
  loading,
  error,
  feedback,
  updatedAt,
  search,
  kind,
  nodeFilter,
  pageSize,
  selectedIps,
  onDismissFeedback,
  onSearchChange,
  onKindChange,
  onNodeFilterChange,
  onPageSizeChange,
  onClearFilters,
  onPageChange,
  onRefresh,
  onOpenAddBan,
  onRequestRemove,
  onReplaceSelection,
  onClearSelection,
  onRequestBatchRemove,
}: BanManagementViewProps) {
  const t = getDict(lang);
  const [copiedIp, setCopiedIp] = useState<string | null>(null);

  const handleCopy = async (ip: string) => {
    if (await copyText(ip)) {
      setCopiedIp(ip);
      window.setTimeout(() => setCopiedIp((cur) => (cur === ip ? null : cur)), 1400);
    }
  };

  const activeCount = data?.activeCount ?? 0;
  const permanentCount = data?.permanentCount ?? 0;
  const temporaryCount = Math.max(0, activeCount - permanentCount);
  const defaultSec = data?.defaultBanDurationSeconds ?? 3600;
  const items = data?.items ?? [];
  const nodeOptions = data?.nodes ?? [];
  const total = data?.total ?? 0;
  const page = data?.page ?? 1;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));
  const first = total > 0 ? (page - 1) * pageSize + 1 : 0;
  const last = Math.min(page * pageSize, total);
  const hasFilters = Boolean(search.trim() || kind !== "all" || nodeFilter);
  const showPagination = total > pageSize;

  const pageIps = items.map((i) => i.ip);
  const handleSelectionChange = (selection: Selection) => {
    if (selection === "all") {
      onReplaceSelection(new Set(pageIps));
    } else {
      onReplaceSelection(new Set(Array.from(selection, (k) => String(k))));
    }
  };

  const handleExport = (format: "csv" | "json") => {
    const stamp = new Date().toISOString().replace(/[:.]/g, "-");
    if (format === "json") {
      downloadTextFile(`frp-ban-bans-${stamp}.json`, JSON.stringify(items, null, 2) + "\n", "application/json;charset=utf-8");
      return;
    }
    const header = ["ip", "sourceNode", "reason", "bannedAt", "expiresAt"].join(",");
    const rows = items.map((e) =>
      [
        escapeCsvCell(e.ip),
        escapeCsvCell(e.sourceNode || "manual"),
        escapeCsvCell(e.reason),
        escapeCsvCell(e.bannedAt),
        escapeCsvCell(e.expiresAt || "permanent"),
      ].join(",")
    );
    downloadTextFile(`frp-ban-bans-${stamp}.csv`, [header, ...rows].join("\n") + "\n", "text/csv;charset=utf-8");
  };

  return (
    <div className="mx-auto flex w-full max-w-[1440px] flex-col gap-5 px-4 py-5 sm:px-6">
      {/* Interactive Bento KPI Strip */}
      <section className="grid grid-cols-2 gap-3 lg:grid-cols-4" aria-label="Ban summary">
        <button
          type="button"
          onClick={() => onKindChange("all")}
          className={`flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-accent/40 ${
            kind === "all" ? "border-accent ring-2 ring-accent/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiActive}</div>
            <div className="mt-1 text-2xl font-bold tabular-nums text-foreground">
              {activeCount.toLocaleString()}
            </div>
          </div>
          <span className="flex size-9 items-center justify-center rounded-xl bg-accent/12 text-accent">
            <ShieldAlert className="size-4.5" />
          </span>
        </button>

        <button
          type="button"
          onClick={() => onKindChange(kind === "temporary" ? "all" : "temporary")}
          className={`flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-amber-500/40 ${
            kind === "temporary" ? "border-amber-500 ring-2 ring-amber-500/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiTemporary}</div>
            <div className={`mt-1 text-2xl font-bold tabular-nums ${temporaryCount > 0 ? "text-amber-600 dark:text-amber-400" : "text-muted"}`}>
              {temporaryCount.toLocaleString()}
            </div>
          </div>
          <span className={`flex size-9 items-center justify-center rounded-xl ${temporaryCount > 0 ? "bg-amber-500/12 text-amber-600 dark:text-amber-400" : "bg-default text-muted"}`}>
            <Clock className="size-4.5" />
          </span>
        </button>

        <button
          type="button"
          onClick={() => onKindChange(kind === "permanent" ? "all" : "permanent")}
          className={`flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-rose-500/40 ${
            kind === "permanent" ? "border-rose-500 ring-2 ring-rose-500/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiPermanent}</div>
            <div className={`mt-1 text-2xl font-bold tabular-nums ${permanentCount > 0 ? "text-rose-600 dark:text-rose-400" : "text-muted"}`}>
              {permanentCount.toLocaleString()}
            </div>
          </div>
          <span className={`flex size-9 items-center justify-center rounded-xl ${permanentCount > 0 ? "bg-rose-500/12 text-rose-600 dark:text-rose-400" : "bg-default text-muted"}`}>
            <InfinityIcon className="size-4.5" />
          </span>
        </button>

        <div className="flex items-center justify-between rounded-2xl border border-border bg-surface px-4 py-3.5 shadow-xs">
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiDefaultDuration}</div>
            <div className="mt-1 text-2xl font-bold tabular-nums text-foreground">
              {formatDuration(defaultSec, lang)}
            </div>
          </div>
          <span className="flex size-9 items-center justify-center rounded-xl bg-default text-foreground/75">
            <Timer className="size-4.5" />
          </span>
        </div>
      </section>

      {/* Live Connected Client Nodes Telemetry Strip */}
      {connectedNodes.length > 0 && (
        <section className="flex flex-wrap items-center gap-2 rounded-2xl border border-border bg-surface px-4 py-2.5 shadow-xs">
          <span className="inline-flex items-center gap-1.5 text-xs font-semibold text-foreground">
            <Radio className="size-3.5 text-emerald-500" />
            <span>{t.onlineNodesTitle}</span>
            <span className="font-mono text-muted">({connectedNodes.length})</span>
          </span>
          <div className="flex flex-wrap items-center gap-1.5">
            {connectedNodes.map((node) => {
              const active = nodeFilter.toLowerCase() === node.nodeName.toLowerCase();
              return (
                <Tooltip key={node.sessionId} delay={250}>
                  <Tooltip.Trigger>
                    <button
                      type="button"
                      onClick={() => onNodeFilterChange(active ? "" : node.nodeName)}
                      className={`inline-flex h-7 items-center gap-1.5 rounded-full border px-2.5 text-xs transition-colors ${
                        active
                          ? "border-accent bg-accent/15 font-semibold text-accent"
                          : "border-border bg-background/60 text-foreground hover:bg-default"
                      }`}
                    >
                      <span className="size-1.5 rounded-full bg-emerald-500" />
                      <span className="font-mono font-medium">{node.nodeName}</span>
                      <span className="font-mono text-[11px] text-muted">
                        {t.nodeBansSubmitted(node.bansSubmitted)}
                      </span>
                    </button>
                  </Tooltip.Trigger>
                  <Tooltip.Content placement="bottom">
                    <p className="font-mono text-xs">
                      {node.remoteAddress} · {formatRelativeTime(node.lastSeenAt, lang)}
                    </p>
                  </Tooltip.Content>
                </Tooltip>
              );
            })}
          </div>
        </section>
      )}

      {feedback && (
        <Alert status="success" className="text-xs">
          <Alert.Indicator />
          <Alert.Content>
            <Alert.Description>{feedback}</Alert.Description>
          </Alert.Content>
          <CloseButton aria-label="Dismiss" onPress={onDismissFeedback} />
        </Alert>
      )}

      {error && (
        <Alert status="danger" className="text-xs">
          <Alert.Indicator />
          <Alert.Content>
            <Alert.Description>{error}</Alert.Description>
          </Alert.Content>
        </Alert>
      )}

      {/* Unified Single-Row Filter & Action Toolbar */}
      <div className="flex flex-wrap items-center gap-2.5">
        <SearchField
          aria-label={t.searchPlaceholder}
          value={search}
          onChange={onSearchChange}
          className="min-w-[220px] flex-1 max-w-md"
        >
          <SearchField.Group className="h-9 border border-border bg-surface shadow-none">
            <SearchField.SearchIcon />
            <SearchField.Input placeholder={t.searchPlaceholder} className="text-sm" />
            <SearchField.ClearButton />
          </SearchField.Group>
        </SearchField>

        <Select
          aria-label={t.colType}
          value={kind}
          onChange={(val) => onKindChange(String(val ?? "all") as BanKindFilter)}
          className="w-36"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              <ListBox.Item id="all" textValue={t.kindAll}>{t.kindAll}<ListBox.ItemIndicator /></ListBox.Item>
              <ListBox.Item id="temporary" textValue={t.kindTemporary}>{t.kindTemporary}<ListBox.ItemIndicator /></ListBox.Item>
              <ListBox.Item id="permanent" textValue={t.kindPermanent}>{t.kindPermanent}<ListBox.ItemIndicator /></ListBox.Item>
            </ListBox>
          </Select.Popover>
        </Select>

        <Select
          aria-label={t.colSourceNode}
          value={nodeFilter || "__all__"}
          onChange={(val) => {
            const next = String(val ?? "__all__");
            onNodeFilterChange(next === "__all__" ? "" : next);
          }}
          className="w-44"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              <ListBox.Item id="__all__" textValue={t.nodeAll}>{t.nodeAll}<ListBox.ItemIndicator /></ListBox.Item>
              <ListBox.Item id="__manual__" textValue={t.nodeManual}>{t.nodeManual}<ListBox.ItemIndicator /></ListBox.Item>
              {nodeOptions.map((name) => (
                <ListBox.Item key={name} id={name} textValue={name}>
                  {name}
                  <ListBox.ItemIndicator />
                </ListBox.Item>
              ))}
            </ListBox>
          </Select.Popover>
        </Select>

        <Select
          aria-label="Page size"
          value={String(pageSize)}
          onChange={(val) => onPageSizeChange(Number.parseInt(String(val ?? "25"), 10) || 25)}
          className="w-28"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              {[25, 50, 100].map((sz) => (
                <ListBox.Item key={sz} id={String(sz)} textValue={t.perPage(sz)}>
                  {t.perPage(sz)}
                  <ListBox.ItemIndicator />
                </ListBox.Item>
              ))}
            </ListBox>
          </Select.Popover>
        </Select>

        {hasFilters && (
          <Button size="sm" variant="ghost" className="h-9 px-3 text-xs text-muted" onPress={onClearFilters}>
            {t.clearFilters}
          </Button>
        )}

        <div className="ml-auto flex items-center gap-2">
          {updatedAt && <span className="hidden text-xs tabular-nums text-muted xl:inline">{t.updatedAt(updatedAt)}</span>}

          <Dropdown>
            <Button
              size="sm"
              variant="tertiary"
              isDisabled={items.length === 0}
              className="h-9 gap-1.5 border border-border bg-surface px-3 text-xs font-medium"
            >
              <Download className="size-3.5" />
              <span>{t.exportMenu}</span>
            </Button>
            <Dropdown.Popover>
              <Dropdown.Menu onAction={(key) => handleExport(key === "json" ? "json" : "csv")}>
                <Dropdown.Item id="csv" textValue={t.exportCsv}>
                  <Label>{t.exportCsv}</Label>
                </Dropdown.Item>
                <Dropdown.Item id="json" textValue={t.exportJson}>
                  <Label>{t.exportJson}</Label>
                </Dropdown.Item>
              </Dropdown.Menu>
            </Dropdown.Popover>
          </Dropdown>

          <Button
            size="sm"
            variant="tertiary"
            className="h-9 gap-1.5 border border-border bg-surface px-3 text-xs font-medium"
            isDisabled={loading}
            onPress={onRefresh}
          >
            {loading ? <Spinner size="sm" /> : <RefreshCw className="size-3.5" />}
            <span>{t.refresh}</span>
          </Button>
        </div>
      </div>

      {/* Contextual Multi-Select Bulk Action Bar */}
      {selectedIps.size > 0 && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-accent/35 bg-accent/8 px-4 py-2.5">
          <span className="text-xs font-semibold text-foreground">{t.selectedCount(selectedIps.size)}</span>
          <div className="flex items-center gap-2">
            <Button size="sm" variant="ghost" className="h-8 px-3 text-xs" onPress={onClearSelection}>
              {t.clearSelection}
            </Button>
            <Button
              size="sm"
              variant="danger"
              className="h-8 gap-1.5 px-3 text-xs font-semibold"
              onPress={onRequestBatchRemove}
            >
              <Trash2 className="size-3.5" />
              <span>{t.batchUnban}</span>
            </Button>
          </div>
        </div>
      )}

      {/* Active Bans Table */}
      <Card className="overflow-hidden border border-border p-0 shadow-xs">
        {items.length === 0 ? (
          <div className="flex flex-col items-center justify-center gap-3 px-6 py-16 text-center">
            <span className="flex size-12 items-center justify-center rounded-2xl bg-default text-muted">
              <Ban className="size-6" />
            </span>
            <div className="text-sm font-semibold text-foreground">
              {hasFilters ? t.emptyFilteredTitle : t.emptyTitle}
            </div>
            <p className="max-w-md text-xs leading-relaxed text-muted">
              {hasFilters ? t.emptyFilteredDesc : t.emptyDesc}
            </p>
            {hasFilters ? (
              <Button size="sm" variant="secondary" onPress={onClearFilters}>
                {t.clearFilters}
              </Button>
            ) : (
              <Button size="sm" variant="primary" className="gap-1.5" onPress={onOpenAddBan}>
                <Plus className="size-3.5" />
                <span>{t.addBan}</span>
              </Button>
            )}
          </div>
        ) : (
          <Table>
            <Table.ScrollContainer>
              <Table.Content
                aria-label={t.kpiActive}
                className="min-w-[900px]"
                selectionMode="multiple"
                selectedKeys={selectedIps}
                onSelectionChange={handleSelectionChange}
              >
                <Table.Header>
                  <Table.Column className="w-10 pe-0">
                    <Checkbox aria-label="Select all on page" slot="selection">
                      <Checkbox.Content>
                        <Checkbox.Control>
                          <Checkbox.Indicator />
                        </Checkbox.Control>
                      </Checkbox.Content>
                    </Checkbox>
                  </Table.Column>
                  <Table.Column isRowHeader>{t.colIp}</Table.Column>
                  <Table.Column>{t.colSourceNode}</Table.Column>
                  <Table.Column>{t.colReason}</Table.Column>
                  <Table.Column className="w-24">{t.colType}</Table.Column>
                  <Table.Column>{t.colBannedAt}</Table.Column>
                  <Table.Column>{t.colExpires}</Table.Column>
                  <Table.Column className="text-right">{t.colActions}</Table.Column>
                </Table.Header>
                <Table.Body>
                  {items.map((entry) => {
                    const isPermanent = entry.expiresAt === null;
                    return (
                      <Table.Row key={entry.ip} id={entry.ip}>
                        <Table.Cell className="align-middle pe-0">
                          <Checkbox aria-label={`Select ${entry.ip}`} slot="selection" variant="secondary">
                            <Checkbox.Content>
                              <Checkbox.Control>
                                <Checkbox.Indicator />
                              </Checkbox.Control>
                            </Checkbox.Content>
                          </Checkbox>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <span className="font-mono text-[13px] font-semibold text-foreground">
                            {entry.ip}
                          </span>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          {entry.sourceNode ? (
                            <button
                              type="button"
                              onClick={() => onNodeFilterChange(nodeFilter === entry.sourceNode ? "" : entry.sourceNode!)}
                              className="inline-flex h-6 items-center gap-1 rounded-full bg-accent/12 px-2 font-mono text-[11px] font-medium text-accent hover:bg-accent/20"
                            >
                              <Server className="size-3" />
                              <span>{entry.sourceNode}</span>
                            </button>
                          ) : (
                            <Chip size="sm" variant="soft" color="default" className="h-6 text-[11px]">
                              {t.nodeManual}
                            </Chip>
                          )}
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <span className="line-clamp-2 max-w-md text-xs leading-relaxed text-foreground/90" title={entry.reason}>
                            {entry.reason}
                          </span>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <Chip
                            size="sm"
                            variant="soft"
                            color={isPermanent ? "danger" : "warning"}
                            className="h-6 text-xs font-semibold"
                          >
                            {isPermanent ? t.permanentBadge : t.temporaryBadge}
                          </Chip>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <div className="flex flex-col">
                            <span className="font-mono text-xs text-foreground">
                              {formatDateTime24(entry.bannedAt)}
                            </span>
                            <span className="text-[11px] text-muted">
                              {formatRelativeTime(entry.bannedAt, lang)}
                            </span>
                          </div>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          {isPermanent ? (
                            <span className="text-xs font-medium text-rose-600 dark:text-rose-400">
                              {t.permanentBadge}
                            </span>
                          ) : (
                            <div className="flex flex-col">
                              <span className="font-mono text-xs text-foreground">
                                {formatDateTime24(entry.expiresAt!)}
                              </span>
                              <span className="text-[11px] text-muted">
                                {formatRelativeTime(entry.expiresAt!, lang)}
                              </span>
                            </div>
                          )}
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <div className="flex items-center justify-end gap-1.5">
                            <Tooltip delay={250}>
                              <Tooltip.Trigger>
                                <Button
                                  size="sm"
                                  variant="tertiary"
                                  className="h-7 gap-1 px-2 text-xs"
                                  onPress={() => void handleCopy(entry.ip)}
                                >
                                  {copiedIp === entry.ip ? (
                                    <Check className="size-3.5 text-emerald-500" />
                                  ) : (
                                    <Copy className="size-3.5" />
                                  )}
                                  <span>{copiedIp === entry.ip ? t.copied : t.copy}</span>
                                </Button>
                              </Tooltip.Trigger>
                              <Tooltip.Content placement="top">
                                <p className="text-xs">{entry.ip}</p>
                              </Tooltip.Content>
                            </Tooltip>

                            <Button
                              size="sm"
                              variant="danger-soft"
                              className="h-7 gap-1 px-2.5 text-xs font-medium"
                              onPress={() => onRequestRemove(entry)}
                            >
                              <Trash2 className="size-3.5" />
                              <span>{t.unban}</span>
                            </Button>
                          </div>
                        </Table.Cell>
                      </Table.Row>
                    );
                  })}
                </Table.Body>
              </Table.Content>
            </Table.ScrollContainer>
          </Table>
        )}
      </Card>

      {/* Footer & Pagination */}
      <div className="flex flex-wrap items-center justify-between gap-3 text-xs text-muted">
        <div className="flex flex-col gap-0.5">
          <span>{t.pageSummary(first, last, total, page, totalPages)}</span>
          <span className="text-[11px] opacity-80">{t.footnote}</span>
        </div>

        {showPagination && (
          <div className="flex items-center gap-1.5">
            <Button size="sm" variant="tertiary" className="h-8 px-2.5 text-xs" isDisabled={loading || page <= 1} onPress={() => onPageChange(1)}>
              {t.firstPage}
            </Button>
            <Button size="sm" variant="tertiary" className="h-8 px-3 text-xs" isDisabled={loading || page <= 1} onPress={() => onPageChange(page - 1)}>
              {t.prevPage}
            </Button>
            <span className="px-2 font-mono text-xs text-foreground">
              {page} / {totalPages}
            </span>
            <Button size="sm" variant="tertiary" className="h-8 px-3 text-xs" isDisabled={loading || page >= totalPages} onPress={() => onPageChange(page + 1)}>
              {t.nextPage}
            </Button>
            <Button size="sm" variant="tertiary" className="h-8 px-2.5 text-xs" isDisabled={loading || page >= totalPages} onPress={() => onPageChange(totalPages)}>
              {t.lastPage}
            </Button>
          </div>
        )}
      </div>
    </div>
  );
}
