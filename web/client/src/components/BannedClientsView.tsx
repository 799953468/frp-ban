import {
  Alert,
  Button,
  Card,
  Chip,
  Dropdown,
  ListBox,
  SearchField,
  Select,
  Spinner,
  Table,
  Tooltip,
} from "@heroui/react";
import {
  AlertTriangle,
  Ban,
  Check,
  ChevronDown,
  Clock,
  CloudDownload,
  Copy,
  FileSearch,
  ListChecks,
  RefreshCw,
  ShieldCheck,
  Zap,
} from "lucide-react";
import { useState } from "react";
import { copyText } from "../lib/api";
import { formatDateTime24, formatDuration, formatRelativeTime, getDict, type Lang } from "../lib/i18n";
import type { ClientBanListResponse, ClientBanRecord } from "../types/api";

interface BannedClientsViewProps {
  lang: Lang;
  data: ClientBanListResponse | null;
  enabledRules: number;
  totalRules: number;
  loading: boolean;
  syncing: boolean;
  canSync: boolean;
  syncFeedback: string;
  error: string;
  updatedAt: string;
  search: string;
  statusFilter: string;
  ruleFilter: string;
  onSearchChange: (value: string) => void;
  onStatusFilterChange: (value: string) => void;
  onRuleFilterChange: (value: string) => void;
  onClearFilters: () => void;
  onPageChange: (page: number) => void;
  onRefresh: () => void;
  onSyncServer: (includeAllNodes: boolean) => void;
  onViewIpLogs: (ip: string) => void;
}

export function BannedClientsView({
  lang,
  data,
  enabledRules,
  totalRules,
  loading,
  syncing,
  canSync,
  syncFeedback,
  error,
  updatedAt,
  search,
  statusFilter,
  ruleFilter,
  onSearchChange,
  onStatusFilterChange,
  onRuleFilterChange,
  onClearFilters,
  onPageChange,
  onRefresh,
  onSyncServer,
  onViewIpLogs,
}: BannedClientsViewProps) {
  const t = getDict(lang);
  const [copiedIp, setCopiedIp] = useState<string | null>(null);

  const handleCopyIp = async (ip: string) => {
    if (await copyText(ip)) {
      setCopiedIp(ip);
      window.setTimeout(() => setCopiedIp((cur) => (cur === ip ? null : cur)), 1400);
    }
  };

  const activeCount = data?.activeCount ?? 0;
  const pendingCount = data?.pendingCount ?? 0;
  const rejectedCount = data?.rejectedCount ?? 0;
  const totalTriggers = data?.totalTriggers ?? 0;
  const items = data?.items ?? [];
  const total = data?.total ?? 0;
  const page = data?.page ?? 1;
  const pageSize = data?.pageSize ?? 25;
  const ruleOptions = data?.rules ?? [];

  const first = total > 0 ? (page - 1) * pageSize + 1 : 0;
  const last = Math.min(page * pageSize, total);
  const hasFilters = Boolean(search.trim() || statusFilter !== "all" || ruleFilter);
  const showPagination = total > pageSize;

  const statusMeta = (record: ClientBanRecord): { label: string; color: "success" | "warning" | "danger" | "default" } => {
    if (record.effectiveState === "expired") {
      return { label: t.deliveryExpired, color: "default" };
    }
    const labels: Record<string, string> = {
      Applied: t.deliveryApplied,
      AlreadyBanned: t.deliveryAlreadyBanned,
      Pending: t.deliveryPending,
      Retrying: t.deliveryRetrying,
      Exempt: t.deliveryExempt,
      Invalid: t.deliveryInvalid,
      CapacityReached: t.deliveryCapacityReached,
    };
    const color =
      record.effectiveState === "active"
        ? "success"
        : record.effectiveState === "pending"
          ? "warning"
          : record.effectiveState === "rejected"
            ? "danger"
            : "default";
    return { label: labels[record.deliveryStatus] || record.deliveryStatus, color };
  };

  return (
    <div className="mx-auto flex w-full max-w-[1400px] flex-col gap-5 px-4 py-5 sm:px-6">
      {/* Interactive Bento KPI Strip */}
      <section className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5" aria-label="Ban summary">
        <button
          type="button"
          onClick={() => onStatusFilterChange(statusFilter === "active" ? "all" : "active")}
          className={`group flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-emerald-500/40 ${
            statusFilter === "active" ? "border-emerald-500 ring-2 ring-emerald-500/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiActive}</div>
            <div className={`mt-1 text-2xl font-bold tabular-nums ${activeCount > 0 ? "text-emerald-600 dark:text-emerald-400" : "text-foreground"}`}>
              {activeCount.toLocaleString()}
            </div>
          </div>
          <span className="flex size-9 items-center justify-center rounded-xl bg-emerald-500/12 text-emerald-600 dark:text-emerald-400">
            <ShieldCheck className="size-4.5" />
          </span>
        </button>

        <button
          type="button"
          onClick={() => onStatusFilterChange(statusFilter === "pending" ? "all" : "pending")}
          className={`group flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-amber-500/40 ${
            statusFilter === "pending" ? "border-amber-500 ring-2 ring-amber-500/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiPending}</div>
            <div className={`mt-1 text-2xl font-bold tabular-nums ${pendingCount > 0 ? "text-amber-600 dark:text-amber-400" : "text-muted"}`}>
              {pendingCount.toLocaleString()}
            </div>
          </div>
          <span className={`flex size-9 items-center justify-center rounded-xl ${pendingCount > 0 ? "bg-amber-500/12 text-amber-600 dark:text-amber-400" : "bg-default text-muted"}`}>
            <Clock className="size-4.5" />
          </span>
        </button>

        <button
          type="button"
          onClick={() => onStatusFilterChange(statusFilter === "rejected" ? "all" : "rejected")}
          className={`group flex items-center justify-between rounded-2xl border bg-surface px-4 py-3.5 text-left shadow-xs transition-all hover:border-rose-500/40 ${
            statusFilter === "rejected" ? "border-rose-500 ring-2 ring-rose-500/20" : "border-border"
          }`}
        >
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiRejected}</div>
            <div className={`mt-1 text-2xl font-bold tabular-nums ${rejectedCount > 0 ? "text-rose-600 dark:text-rose-400" : "text-muted"}`}>
              {rejectedCount.toLocaleString()}
            </div>
          </div>
          <span className={`flex size-9 items-center justify-center rounded-xl ${rejectedCount > 0 ? "bg-rose-500/12 text-rose-600 dark:text-rose-400" : "bg-default text-muted"}`}>
            <AlertTriangle className="size-4.5" />
          </span>
        </button>

        <div className="flex items-center justify-between rounded-2xl border border-border bg-surface px-4 py-3.5 shadow-xs">
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiTriggers}</div>
            <div className="mt-1 text-2xl font-bold tabular-nums text-foreground">
              {totalTriggers.toLocaleString()}
            </div>
          </div>
          <span className="flex size-9 items-center justify-center rounded-xl bg-accent/12 text-accent">
            <Zap className="size-4.5" />
          </span>
        </div>

        <div className="col-span-2 flex items-center justify-between rounded-2xl border border-border bg-surface px-4 py-3.5 shadow-xs sm:col-span-1">
          <div>
            <div className="text-xs font-medium text-muted">{t.kpiRules}</div>
            <div className="mt-1 text-2xl font-bold tabular-nums text-foreground">
              {enabledRules} <span className="text-base font-medium text-muted">/ {totalRules}</span>
            </div>
          </div>
          <span className="flex size-9 items-center justify-center rounded-xl bg-default text-foreground/75">
            <ListChecks className="size-4.5" />
          </span>
        </div>
      </section>

      {/* Unified Filter & Action Toolbar — all controls aligned on one centerline */}
      <div className="flex flex-wrap items-center gap-2.5">
        <SearchField
          aria-label={t.searchBansPlaceholder}
          value={search}
          onChange={onSearchChange}
          className="min-w-[240px] flex-1 max-w-md"
        >
          <SearchField.Group className="h-9 border border-border bg-surface shadow-none">
            <SearchField.SearchIcon />
            <SearchField.Input placeholder={t.searchBansPlaceholder} className="text-sm" />
            <SearchField.ClearButton />
          </SearchField.Group>
        </SearchField>

        <Select
          aria-label={t.colStatus}
          value={statusFilter}
          onChange={(val) => onStatusFilterChange(String(val ?? "all"))}
          className="w-40"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              <ListBox.Item id="all" textValue={t.statusAll}>
                {t.statusAll}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="active" textValue={t.statusActive}>
                {t.statusActive}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="pending" textValue={t.statusPending}>
                {t.statusPending}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="rejected" textValue={t.statusRejected}>
                {t.statusRejected}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="expired" textValue={t.statusExpired}>
                {t.statusExpired}
                <ListBox.ItemIndicator />
              </ListBox.Item>
            </ListBox>
          </Select.Popover>
        </Select>

        <Select
          aria-label={t.colRuleReason}
          value={ruleFilter || "__all__"}
          onChange={(val) => {
            const next = String(val ?? "__all__");
            onRuleFilterChange(next === "__all__" ? "" : next);
          }}
          className="w-48"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              <ListBox.Item id="__all__" textValue={t.ruleAll}>
                {t.ruleAll}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              {ruleOptions.map((name) => (
                <ListBox.Item key={name} id={name} textValue={name}>
                  {name}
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
          {updatedAt && <span className="hidden text-xs tabular-nums text-muted md:inline">{t.updatedAt(updatedAt)}</span>}
          <Dropdown>
            <Button
              size="sm"
              variant="tertiary"
              className="h-9 gap-1.5 border border-border bg-surface px-3 text-xs font-medium"
              isDisabled={!canSync || syncing}
            >
              {syncing ? <Spinner size="sm" /> : <CloudDownload className="size-3.5" />}
              <span>{syncing ? t.syncingServer : t.syncServer}</span>
              <ChevronDown className="size-3 opacity-60" />
            </Button>
            <Dropdown.Popover placement="bottom end">
              <Dropdown.Menu
                onAction={(key) => {
                  if (key === "node") onSyncServer(false);
                  if (key === "all") onSyncServer(true);
                }}
              >
                <Dropdown.Item id="node" textValue={t.syncNodeOnly}>
                  {t.syncNodeOnly}
                </Dropdown.Item>
                <Dropdown.Item id="all" textValue={t.syncAllNodes}>
                  {t.syncAllNodes}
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

      {syncFeedback && (
        <Alert status="success" className="text-xs">
          <Alert.Indicator />
          <Alert.Content>
            <Alert.Description>{syncFeedback}</Alert.Description>
          </Alert.Content>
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

      {/* Banned Clients Table */}
      <Card className="overflow-hidden border border-border p-0 shadow-xs">
        {items.length === 0 ? (
          <div className="flex flex-col items-center justify-center gap-3 px-6 py-16 text-center">
            <span className="flex size-12 items-center justify-center rounded-2xl bg-default text-muted">
              <Ban className="size-6" />
            </span>
            <div className="text-sm font-semibold text-foreground">
              {hasFilters ? t.emptyFilteredTitle : t.emptyBansTitle}
            </div>
            <p className="max-w-md text-xs leading-relaxed text-muted">
              {hasFilters ? t.emptyFilteredDesc : t.emptyBansDesc}
            </p>
            {hasFilters && (
              <Button size="sm" variant="secondary" onPress={onClearFilters}>
                {t.clearFilters}
              </Button>
            )}
          </div>
        ) : (
          <Table>
            <Table.ScrollContainer>
              <Table.Content aria-label={t.tabBans} className="min-w-[820px]">
                <Table.Header>
                  <Table.Column isRowHeader>{t.colIp}</Table.Column>
                  <Table.Column>{t.colRuleReason}</Table.Column>
                  <Table.Column>{t.colStatus}</Table.Column>
                  <Table.Column className="text-right">{t.colTriggers}</Table.Column>
                  <Table.Column>{t.colLastTriggered}</Table.Column>
                  <Table.Column>{t.colExpires}</Table.Column>
                  <Table.Column className="text-right">{t.colActions}</Table.Column>
                </Table.Header>
                <Table.Body>
                  {items.map((item) => {
                    const st = statusMeta(item);
                    const showReasonSub =
                      item.reason && item.reason.trim().toLowerCase() !== item.ruleName.trim().toLowerCase();
                    const showServerMsg = Boolean(item.serverMessage && item.effectiveState !== "active");

                    return (
                      <Table.Row key={`${item.ip}-${item.ruleName}`} id={`${item.ip}-${item.ruleName}`}>
                        <Table.Cell className="align-middle">
                          <span className="font-mono text-[13px] font-semibold text-foreground">
                            {item.ip}
                          </span>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <div className="flex flex-col items-start gap-0.5">
                            <Chip size="sm" variant="soft" color="default" className="h-6 font-mono text-xs">
                              {item.ruleName}
                            </Chip>
                            {showReasonSub && (
                              <span className="text-xs text-muted">{item.reason}</span>
                            )}
                            {showServerMsg && (
                              <span className="text-[11px] text-amber-600 dark:text-amber-400">
                                {item.serverMessage}
                              </span>
                            )}
                          </div>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <div className="flex flex-col items-start gap-0.5">
                            <Chip size="sm" variant="soft" color={st.color} className="h-6 text-xs font-semibold">
                              {st.label}
                            </Chip>
                            {item.pendingDeliveries > 0 && item.effectiveState === "active" && (
                              <span className="text-[11px] text-muted">
                                {t.updatesQueued(item.pendingDeliveries)}
                              </span>
                            )}
                          </div>
                        </Table.Cell>

                        <Table.Cell className="text-right align-middle">
                          <span className="inline-flex min-w-7 items-center justify-center rounded-md bg-default px-2 py-0.5 font-mono text-xs font-semibold text-foreground">
                            {item.triggerCount.toLocaleString()}
                          </span>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          <div className="flex flex-col">
                            <span className="font-mono text-xs text-foreground">
                              {formatDateTime24(item.lastTriggeredAt)}
                            </span>
                            <span className="text-[11px] text-muted">
                              {formatRelativeTime(item.lastTriggeredAt, lang)}
                            </span>
                          </div>
                        </Table.Cell>

                        <Table.Cell className="align-middle">
                          {item.effectiveState === "rejected" ? (
                            <span className="text-xs text-muted">—</span>
                          ) : item.isPermanent ? (
                            <Chip size="sm" variant="soft" color="danger" className="h-6 text-xs">
                              {t.permanent}
                            </Chip>
                          ) : item.expiresAt ? (
                            <div className="flex flex-col">
                              <span className="font-mono text-xs text-foreground">
                                {formatDateTime24(item.expiresAt)}
                              </span>
                              <span className="text-[11px] text-muted">
                                {formatRelativeTime(item.expiresAt, lang)}
                              </span>
                            </div>
                          ) : item.usesServerDefaultDuration ? (
                            <Chip size="sm" variant="soft" color="default" className="h-6 text-xs">
                              {t.serverDefault}
                            </Chip>
                          ) : (
                            <span className="text-xs text-muted">
                              {formatDuration(item.durationSeconds, lang)}
                            </span>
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
                                  onPress={() => void handleCopyIp(item.ip)}
                                >
                                  {copiedIp === item.ip ? (
                                    <Check className="size-3.5 text-emerald-500" />
                                  ) : (
                                    <Copy className="size-3.5" />
                                  )}
                                  <span>{copiedIp === item.ip ? t.copied : t.copy}</span>
                                </Button>
                              </Tooltip.Trigger>
                              <Tooltip.Content placement="top">
                                <p className="text-xs">{item.ip}</p>
                              </Tooltip.Content>
                            </Tooltip>

                            <Button
                              size="sm"
                              variant="secondary"
                              className="h-7 gap-1 px-2.5 text-xs font-medium"
                              onPress={() => onViewIpLogs(item.ip)}
                            >
                              <FileSearch className="size-3.5" />
                              <span>{t.viewLogs}</span>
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

      {/* Footer / Smart Pagination */}
      <div className="flex flex-wrap items-center justify-between gap-3 text-xs text-muted">
        <div className="flex flex-col gap-0.5">
          <span>{t.pageSummary(first, last, total)}</span>
          <span className="text-[11px] opacity-80">{t.bansFootnote}</span>
        </div>

        {showPagination && (
          <div className="flex items-center gap-2">
            <Button
              size="sm"
              variant="tertiary"
              isDisabled={page <= 1}
              onPress={() => onPageChange(page - 1)}
            >
              {t.prevPage}
            </Button>
            <Button
              size="sm"
              variant="tertiary"
              isDisabled={last >= total}
              onPress={() => onPageChange(page + 1)}
            >
              {t.nextPage}
            </Button>
          </div>
        )}
      </div>
    </div>
  );
}
