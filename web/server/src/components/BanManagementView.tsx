import {
  Alert,
  Button,
  Card,
  Chip,
  CloseButton,
  ListBox,
  SearchField,
  Select,
  Spinner,
  Table,
  Tooltip,
} from "@heroui/react";
import {
  Ban,
  Check,
  Clock,
  Copy,
  Infinity as InfinityIcon,
  Plus,
  RefreshCw,
  ShieldAlert,
  Timer,
  Trash2,
} from "lucide-react";
import { useState } from "react";
import { copyText } from "../lib/api";
import {
  formatDateTime24,
  formatDuration,
  formatRelativeTime,
  getDict,
  type Lang,
} from "../lib/i18n";
import type { BanEntry, BanKindFilter, BanListResponse } from "../types/api";

interface BanManagementViewProps {
  lang: Lang;
  data: BanListResponse | null;
  loading: boolean;
  error: string;
  feedback: string;
  updatedAt: string;
  search: string;
  kind: BanKindFilter;
  pageSize: number;
  onDismissFeedback: () => void;
  onSearchChange: (value: string) => void;
  onKindChange: (value: BanKindFilter) => void;
  onPageSizeChange: (size: number) => void;
  onClearFilters: () => void;
  onPageChange: (page: number) => void;
  onRefresh: () => void;
  onOpenAddBan: () => void;
  onRequestRemove: (entry: BanEntry) => void;
}

export function BanManagementView({
  lang,
  data,
  loading,
  error,
  feedback,
  updatedAt,
  search,
  kind,
  pageSize,
  onDismissFeedback,
  onSearchChange,
  onKindChange,
  onPageSizeChange,
  onClearFilters,
  onPageChange,
  onRefresh,
  onOpenAddBan,
  onRequestRemove,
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
  const total = data?.total ?? 0;
  const page = data?.page ?? 1;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));
  const first = total > 0 ? (page - 1) * pageSize + 1 : 0;
  const last = Math.min(page * pageSize, total);
  const hasFilters = Boolean(search.trim() || kind !== "all");
  const showPagination = total > pageSize;

  return (
    <div className="mx-auto flex w-full max-w-[1400px] flex-col gap-5 px-4 py-5 sm:px-6">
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
          className="min-w-[240px] flex-1 max-w-md"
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
          onChange={(val) => onKindChange((String(val ?? "all") as BanKindFilter))}
          className="w-36"
        >
          <Select.Trigger className="h-9 border border-border bg-surface text-sm shadow-none">
            <Select.Value />
            <Select.Indicator />
          </Select.Trigger>
          <Select.Popover>
            <ListBox>
              <ListBox.Item id="all" textValue={t.kindAll}>
                {t.kindAll}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="temporary" textValue={t.kindTemporary}>
                {t.kindTemporary}
                <ListBox.ItemIndicator />
              </ListBox.Item>
              <ListBox.Item id="permanent" textValue={t.kindPermanent}>
                {t.kindPermanent}
                <ListBox.ItemIndicator />
              </ListBox.Item>
            </ListBox>
          </Select.Popover>
        </Select>

        <Select
          aria-label="Page size"
          value={String(pageSize)}
          onChange={(val) => onPageSizeChange(Number.parseInt(String(val ?? "25"), 10) || 25)}
          className="w-32"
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

        <div className="ml-auto flex items-center gap-2.5">
          {updatedAt && <span className="hidden text-xs tabular-nums text-muted md:inline">{t.updatedAt(updatedAt)}</span>}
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
              <Table.Content aria-label={t.kpiActive} className="min-w-[780px]">
                <Table.Header>
                  <Table.Column isRowHeader>{t.colIp}</Table.Column>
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
                        <Table.Cell className="align-middle">
                          <span className="font-mono text-[13px] font-semibold text-foreground">
                            {entry.ip}
                          </span>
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
            <Button
              size="sm"
              variant="tertiary"
              className="h-8 px-2.5 text-xs"
              isDisabled={loading || page <= 1}
              onPress={() => onPageChange(1)}
            >
              {t.firstPage}
            </Button>
            <Button
              size="sm"
              variant="tertiary"
              className="h-8 px-3 text-xs"
              isDisabled={loading || page <= 1}
              onPress={() => onPageChange(page - 1)}
            >
              {t.prevPage}
            </Button>
            <span className="px-2 font-mono text-xs text-foreground">
              {page} / {totalPages}
            </span>
            <Button
              size="sm"
              variant="tertiary"
              className="h-8 px-3 text-xs"
              isDisabled={loading || page >= totalPages}
              onPress={() => onPageChange(page + 1)}
            >
              {t.nextPage}
            </Button>
            <Button
              size="sm"
              variant="tertiary"
              className="h-8 px-2.5 text-xs"
              isDisabled={loading || page >= totalPages}
              onPress={() => onPageChange(totalPages)}
            >
              {t.lastPage}
            </Button>
          </div>
        )}
      </div>
    </div>
  );
}
