import {
  Alert,
  Button,
  Checkbox,
  Chip,
  ListBox,
  Popover,
  SearchField,
  Select,
  Switch,
  Tooltip,
} from "@heroui/react";
import {
  ArrowDown,
  Check,
  Columns2,
  Copy,
  Download,
  Eye,
  FlaskConical,
  Layers,
  Pause,
  Play,
  SlidersHorizontal,
  Trash2,
  X,
} from "lucide-react";
import { type PointerEvent, type ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { copyText } from "../lib/api";
import { formatClock24, getDict, type Lang } from "../lib/i18n";
import type { LogDisplayPrefs, LogFontSize, ThemeMode } from "../lib/prefs";
import type { ClientLogEntry, ClientRuleDto, LevelKey, StreamHealth } from "../types/api";
import {
  flattenJsonObject,
  LogDetailsDrawer,
  normalizeLevelKey,
  tryParseJsonObject,
} from "./LogDetailsDrawer";

const ALL_LEVELS: LevelKey[] = ["ban", "match", "error", "warning", "information", "debug", "line"];
const MAX_RENDERED_LOGS = 800;
const HIST_BUCKETS = 44;

interface FoldedRow {
  entry: ClientLogEntry;
  key: string;
  run: { id: number; size: number; open: boolean } | null;
}

interface HistogramBucket {
  start: number;
  end: number;
  total: number;
  matches: number;
  errors: number;
}

function sourcePillClass(name: string): string {
  let hash = 2166136261;
  for (let i = 0; i < name.length; i++) {
    hash ^= name.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return `src-pill-${Math.abs(hash) % 8}`;
}

function entryMatchesSource(entry: ClientLogEntry, sourceId: string): boolean {
  if (sourceId === "view:all") return true;
  if (sourceId === "view:client") return entry.stream === "client";
  if (sourceId === "view:source") return entry.stream === "source";
  if (sourceId.startsWith("rule:")) {
    const target = sourceId.slice(5);
    return entry.ruleName === target || Boolean(entry.ruleNames?.includes(target));
  }
  return true;
}

function renderHighlighted(text: string, regex: RegExp | null, inverse: boolean): ReactNode {
  if (!regex || inverse || !text) return text;
  regex.lastIndex = 0;
  const parts: ReactNode[] = [];
  let lastIndex = 0;
  let match: RegExpExecArray | null;
  let guard = 0;
  while ((match = regex.exec(text)) !== null && guard++ < 400) {
    if (match.index > lastIndex) {
      parts.push(text.slice(lastIndex, match.index));
    }
    if (match[0].length > 0) {
      parts.push(
        <mark key={`${match.index}-${guard}`} className="log-mark">
          {match[0]}
        </mark>
      );
      lastIndex = match.index + match[0].length;
    } else {
      regex.lastIndex++;
    }
  }
  if (lastIndex < text.length) parts.push(text.slice(lastIndex));
  return parts.length > 0 ? parts : text;
}

function dedupSharedSourceEntries(entries: ClientLogEntry[]): ClientLogEntry[] {
  // When multiple rules tail the same file (e.g. nginx access.log), keep matched/ban entries
  // and collapse duplicate plain unmatched lines emitted within the same second from the same file.
  const out: ClientLogEntry[] = [];
  const seenRecent = new Map<string, number>();

  for (const entry of entries) {
    if (entry.stream !== "source" || entry.banTriggered || entry.level === "Match") {
      out.push(entry);
      continue;
    }
    const tsSec = Math.floor(new Date(entry.timestamp).getTime() / 1000);
    const sig = `${entry.source}\u0000${entry.message}`;
    const prevSec = seenRecent.get(sig);
    if (prevSec !== undefined && Math.abs(tsSec - prevSec) <= 2) {
      continue;
    }
    seenRecent.set(sig, tsSec);
    if (seenRecent.size > 600) {
      const oldest = seenRecent.keys().next().value;
      if (oldest !== undefined) seenRecent.delete(oldest);
    }
    out.push(entry);
  }
  return out;
}

function foldConsecutiveRows(
  entries: ClientLogEntry[],
  foldEnabled: boolean,
  openRuns: Set<number>,
  pulseLogId: number | null
): FoldedRow[] {
  if (!foldEnabled) {
    return entries.map((entry) => ({ entry, key: String(entry.id), run: null }));
  }

  const runs: Array<{ key: string | null; items: ClientLogEntry[] }> = [];
  for (const entry of entries) {
    const key =
      entry.id === pulseLogId
        ? null
        : `${entry.stream}\u0000${entry.ruleName || entry.source}\u0000${entry.level}\u0000${entry.message}`;
    const last = runs.length > 0 ? runs[runs.length - 1] : null;
    if (key !== null && last && last.key === key) {
      last.items.push(entry);
    } else {
      runs.push({ key, items: [entry] });
    }
  }

  const rows: FoldedRow[] = [];
  for (const group of runs) {
    const runId = group.items[0].id;
    if (group.items.length === 1) {
      rows.push({ entry: group.items[0], key: String(runId), run: null });
    } else if (!openRuns.has(runId)) {
      rows.push({
        entry: group.items[group.items.length - 1],
        key: `run-${runId}`,
        run: { id: runId, size: group.items.length, open: false },
      });
    } else {
      for (let i = 0; i < group.items.length; i++) {
        rows.push({
          entry: group.items[i],
          key: String(group.items[i].id),
          run: i === group.items.length - 1 ? { id: runId, size: group.items.length, open: true } : null,
        });
      }
    }
  }
  return rows;
}

interface LiveLogsViewProps {
  lang: Lang;
  theme: ThemeMode;
  logs: ClientLogEntry[];
  rules: ClientRuleDto[];
  paused: boolean;
  pausedCount: number;
  streamHealth: StreamHealth;
  streamError: string;
  prefs: LogDisplayPrefs;
  externalSearch: string;
  onConsumeExternalSearch: () => void;
  onPrefsChange: (next: LogDisplayPrefs) => void;
  onTogglePause: () => void;
  onClearLogs: () => void;
  onSendToTester: (entry: ClientLogEntry) => void;
}

export function LiveLogsView({
  lang,
  theme,
  logs,
  rules,
  paused,
  pausedCount,
  streamHealth,
  streamError,
  prefs,
  externalSearch,
  onConsumeExternalSearch,
  onPrefsChange,
  onTogglePause,
  onClearLogs,
  onSendToTester,
}: LiveLogsViewProps) {
  const t = getDict(lang);
  const [primarySource, setPrimarySource] = useState("view:all");
  const [pinnedSource, setPinnedSource] = useState<string | null>(null);
  const [sourceFilter, setSourceFilter] = useState("");
  const [searchText, setSearchText] = useState("");
  const [searchRegex, setSearchRegex] = useState(false);
  const [searchInverse, setSearchInverse] = useState(false);
  const [levels, setLevels] = useState<Set<LevelKey>>(() => new Set(ALL_LEVELS));
  const [timeRange, setTimeRange] = useState<{ from: number; to: number } | null>(null);
  const [openRuns, setOpenRuns] = useState<Set<number>>(() => new Set());
  const [pulseLogId, setPulseLogId] = useState<number | null>(null);
  const [drawerEntry, setDrawerEntry] = useState<ClientLogEntry | null>(null);
  const [copiedId, setCopiedId] = useState<number | null>(null);
  const [histHoverText, setHistHoverText] = useState<string | null>(null);
  const [histDrag, setHistDrag] = useState<{ start: number; end: number } | null>(null);

  const [primaryAutoScroll, setPrimaryAutoScroll] = useState(true);
  const [pinnedAutoScroll, setPinnedAutoScroll] = useState(true);
  const primaryViewportRef = useRef<HTMLDivElement>(null);
  const pinnedViewportRef = useRef<HTMLDivElement>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);
  const histRef = useRef<HTMLDivElement>(null);

  // Pick up IP jump from BannedClientsView
  useEffect(() => {
    if (!externalSearch) return;
    setPrimarySource("view:all");
    setSearchText(externalSearch);
    setSearchRegex(false);
    setSearchInverse(false);
    setLevels(new Set(ALL_LEVELS));
    setTimeRange(null);
    setPrimaryAutoScroll(true);
    onConsumeExternalSearch();
  }, [externalSearch, onConsumeExternalSearch]);

  // "/" shortcut focuses log search
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "/" && !drawerEntry) {
        const tag = document.activeElement?.tagName;
        if (tag !== "INPUT" && tag !== "TEXTAREA" && tag !== "SELECT") {
          event.preventDefault();
          searchInputRef.current?.focus();
          searchInputRef.current?.select();
        }
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [drawerEntry]);

  // Build search regex
  const { regex, regexError } = useMemo(() => {
    const raw = searchText.trim();
    if (!raw) return { regex: null as RegExp | null, regexError: "" };
    try {
      const pattern = searchRegex ? raw : raw.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
      return { regex: new RegExp(pattern, "gi"), regexError: "" };
    } catch (err) {
      return {
        regex: null as RegExp | null,
        regexError: t.invalidRegex(err instanceof Error ? err.message : String(err)),
      };
    }
  }, [searchText, searchRegex, t]);

  // Sidebar aggregates
  const sidebarStats = useMemo(() => {
    const counts = new Map<string, number>();
    const bans = new Map<string, number>();
    let clientCount = 0;
    let sourceCount = 0;
    let totalBans = 0;
    let sourceBans = 0;
    const seenRules = new Set(rules.map((r) => r.name));

    for (const entry of logs) {
      if (entry.stream === "client") {
        clientCount++;
      } else {
        sourceCount++;
        const attributed =
          entry.ruleNames && entry.ruleNames.length > 0
            ? entry.ruleNames
            : entry.ruleName
              ? [entry.ruleName]
              : [];
        for (const rName of attributed) {
          seenRules.add(rName);
          counts.set(rName, (counts.get(rName) || 0) + 1);
        }
        if (entry.banTriggered && entry.ruleName) {
          bans.set(entry.ruleName, (bans.get(entry.ruleName) || 0) + 1);
          sourceBans++;
        }
      }
      if (entry.banTriggered) totalBans++;
    }

    const sortedRules = Array.from(seenRules).sort((a, b) => {
      const ba = bans.get(a) || 0;
      const bb = bans.get(b) || 0;
      if (ba !== bb) return bb - ba;
      const ca = counts.get(a) || 0;
      const cb = counts.get(b) || 0;
      if (ca !== cb) return cb - ca;
      return a.localeCompare(b);
    });

    return { counts, bans, clientCount, sourceCount, totalBans, sourceBans, sortedRules };
  }, [logs, rules]);

  const isMergedView = (sourceId: string) => sourceId === "view:all" || sourceId === "view:source";

  // Primary source entries (with optional shared-file deduplication in merged views)
  const primaryBaseEntries = useMemo(() => {
    const filtered = logs.filter((entry) => entryMatchesSource(entry, primarySource));
    return prefs.dedupFiles && isMergedView(primarySource) ? dedupSharedSourceEntries(filtered) : filtered;
  }, [logs, primarySource, prefs.dedupFiles]);

  // Quick-filter counters on primary source
  const quickCounts = useMemo(() => {
    let matchBan = 0;
    let banOnly = 0;
    let warnErr = 0;
    for (const e of primaryBaseEntries) {
      const k = normalizeLevelKey(e.level);
      if (k === "ban") {
        banOnly++;
        matchBan++;
      } else if (k === "match") {
        matchBan++;
      } else if (k === "warning" || k === "error") {
        warnErr++;
      }
    }
    return { all: primaryBaseEntries.length, matchBan, banOnly, warnErr };
  }, [primaryBaseEntries]);

  const matchesSearch = (entry: ClientLogEntry) => {
    if (!regex) return true;
    const hay = [entry.message, entry.source, entry.ruleName || "", entry.detail || "", ...(entry.matchedIps || [])].join(" ");
    regex.lastIndex = 0;
    const ok = regex.test(hay);
    return searchInverse ? !ok : ok;
  };

  const hasFilters = Boolean(searchText.trim() || levels.size < ALL_LEVELS.length || timeRange !== null);

  const primaryMatched = useMemo(
    () =>
      primaryBaseEntries.filter((entry) => {
        if (!levels.has(normalizeLevelKey(entry.level))) return false;
        if (timeRange) {
          const ts = new Date(entry.timestamp).getTime();
          if (ts < timeRange.from || ts > timeRange.to) return false;
        }
        return matchesSearch(entry);
      }),
    [primaryBaseEntries, levels, timeRange, regex, searchInverse]
  );

  const primaryRows = useMemo(() => {
    const folded = foldConsecutiveRows(primaryMatched, prefs.fold, openRuns, pulseLogId);
    return folded.length > MAX_RENDERED_LOGS ? folded.slice(folded.length - MAX_RENDERED_LOGS) : folded;
  }, [primaryMatched, prefs.fold, openRuns, pulseLogId]);

  const pinnedRows = useMemo(() => {
    if (!pinnedSource) return [];
    const base = logs.filter((entry) => entryMatchesSource(entry, pinnedSource));
    const deduped = prefs.dedupFiles && isMergedView(pinnedSource) ? dedupSharedSourceEntries(base) : base;
    const matched = deduped.filter((entry) => {
      if (!levels.has(normalizeLevelKey(entry.level))) return false;
      if (timeRange) {
        const ts = new Date(entry.timestamp).getTime();
        if (ts < timeRange.from || ts > timeRange.to) return false;
      }
      return matchesSearch(entry);
    });
    const folded = foldConsecutiveRows(matched, prefs.fold, openRuns, pulseLogId);
    return folded.length > MAX_RENDERED_LOGS ? folded.slice(folded.length - MAX_RENDERED_LOGS) : folded;
  }, [logs, pinnedSource, prefs.dedupFiles, prefs.fold, levels, timeRange, regex, searchInverse, openRuns, pulseLogId]);

  // Auto-scroll when pinned to bottom
  useEffect(() => {
    const vp = primaryViewportRef.current;
    if (vp && primaryAutoScroll) {
      vp.scrollTop = vp.scrollHeight;
    }
  }, [primaryRows, primaryAutoScroll]);

  useEffect(() => {
    const vp = pinnedViewportRef.current;
    if (vp && pinnedAutoScroll && pinnedSource) {
      vp.scrollTop = vp.scrollHeight;
    }
  }, [pinnedRows, pinnedAutoScroll, pinnedSource]);

  // Histogram data
  const histogram = useMemo(() => {
    if (primaryBaseEntries.length === 0) return null;
    const times = primaryBaseEntries.map((e) => new Date(e.timestamp).getTime());
    let minT = times[0];
    let maxT = times[times.length - 1];
    if (maxT <= minT) {
      minT -= 30_000;
      maxT += 30_000;
    }
    const span = maxT - minT;
    const width = span / HIST_BUCKETS;
    const buckets: HistogramBucket[] = Array.from({ length: HIST_BUCKETS }, (_, i) => ({
      start: minT + i * width,
      end: minT + (i + 1) * width,
      total: 0,
      matches: 0,
      errors: 0,
    }));
    for (let i = 0; i < primaryBaseEntries.length; i++) {
      const idx = Math.min(HIST_BUCKETS - 1, Math.max(0, Math.floor((times[i] - minT) / width)));
      const b = buckets[idx];
      b.total++;
      const k = normalizeLevelKey(primaryBaseEntries[i].level);
      if (k === "ban" || k === "error") b.errors++;
      else if (k === "match") b.matches++;
    }
    const peak = Math.max(1, ...buckets.map((b) => b.total));
    return { minT, maxT, span, width, buckets, peak };
  }, [primaryBaseEntries]);

  const activeQuickMode = useMemo(() => {
    if (levels.size === ALL_LEVELS.length) return "all";
    if (levels.size === 2 && levels.has("ban") && levels.has("match")) return "matchBan";
    if (levels.size === 1 && levels.has("ban")) return "banOnly";
    if (levels.size === 2 && levels.has("warning") && levels.has("error")) return "warnErr";
    return "custom";
  }, [levels]);

  const setQuickMode = (mode: "all" | "matchBan" | "banOnly" | "warnErr") => {
    if (mode === "all") setLevels(new Set(ALL_LEVELS));
    else if (mode === "matchBan") setLevels(new Set(["ban", "match"]));
    else if (mode === "banOnly") setLevels(new Set(["ban"]));
    else setLevels(new Set(["warning", "error"]));
  };

  const resetAllFilters = () => {
    setSearchText("");
    setSearchRegex(false);
    setSearchInverse(false);
    setLevels(new Set(ALL_LEVELS));
    setTimeRange(null);
    setPrimaryAutoScroll(true);
  };

  const handleSeeInContext = (entry: ClientLogEntry) => {
    resetAllFilters();
    setPulseLogId(entry.id);
    setPrimaryAutoScroll(false);
    window.setTimeout(() => {
      const node = primaryViewportRef.current?.querySelector(`[data-log-id="${entry.id}"]`);
      node?.scrollIntoView({ block: "center", behavior: "smooth" });
    }, 60);
    window.setTimeout(() => setPulseLogId((cur) => (cur === entry.id ? null : cur)), 2300);
  };

  const handleExport = () => {
    const lines = primaryMatched.map(
      (e) =>
        `${new Date(e.timestamp).toISOString()} [${e.level}] [${e.ruleName || e.source}] ${e.message}${
          e.detail ? ` | ${e.detail}` : ""
        }`
    );
    const blob = new Blob([lines.join("\n") + (lines.length ? "\n" : "")], { type: "text/plain;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `frp-ban-logs-${new Date().toISOString().replace(/[:.]/g, "-")}.log`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const bucketFromPointer = (event: PointerEvent<HTMLDivElement>) => {
    const rect = histRef.current?.getBoundingClientRect();
    if (!rect) return 0;
    const frac = Math.min(0.9999, Math.max(0, (event.clientX - rect.left) / Math.max(1, rect.width)));
    return Math.floor(frac * HIST_BUCKETS);
  };

  const levelMeta: Array<{ key: LevelKey; label: string; dot: string }> = [
    { key: "ban", label: t.lvlBan, dot: "bg-rose-500" },
    { key: "match", label: t.lvlMatch, dot: "bg-sky-500" },
    { key: "error", label: t.lvlError, dot: "bg-red-500" },
    { key: "warning", label: t.lvlWarning, dot: "bg-amber-500" },
    { key: "information", label: t.lvlInfo, dot: "bg-emerald-500" },
    { key: "debug", label: t.lvlDebug, dot: "bg-violet-400" },
    { key: "line", label: t.lvlLine, dot: "bg-slate-400" },
  ];

  const sourceLabel = (id: string) => {
    if (id === "view:all") return t.viewAll;
    if (id === "view:client") return t.viewClient;
    if (id === "view:source") return t.viewSource;
    return id.startsWith("rule:") ? id.slice(5) : id;
  };

  const filteredSidebarRules = sidebarStats.sortedRules.filter(
    (name) => !sourceFilter.trim() || name.toLowerCase().includes(sourceFilter.trim().toLowerCase())
  );

  const fontSizeClass =
    prefs.size === "small" ? "text-[11.5px]" : prefs.size === "large" ? "text-[13.5px]" : "text-[12.5px]";

  const renderLogRows = (rows: FoldedRow[], showSourceCol: boolean) => {
    const colsClass = showSourceCol
      ? prefs.timestamps
        ? "grid-cols-[64px_12px_118px_minmax(0,1fr)]"
        : "grid-cols-[12px_118px_minmax(0,1fr)]"
      : prefs.timestamps
        ? "grid-cols-[64px_12px_minmax(0,1fr)]"
        : "grid-cols-[12px_minmax(0,1fr)]";

    return rows.map(({ entry, key, run }) => {
      const lvl = normalizeLevelKey(entry.level);
      const isRail = lvl === "ban" || lvl === "error";
      const parsedJson = prefs.json ? tryParseJsonObject(entry.message) : null;
      const srcName = entry.ruleName || entry.source;
      const rowTone =
        lvl === "ban"
          ? "is-ban"
          : lvl === "match"
            ? "is-match"
            : lvl === "error"
              ? "is-error"
              : lvl === "warning"
                ? "is-warning"
                : "";

      const markerColor =
        lvl === "ban"
          ? "bg-rose-500"
          : lvl === "error"
            ? "bg-red-500"
            : lvl === "match"
              ? "bg-sky-400"
              : lvl === "warning"
                ? "bg-amber-400"
                : lvl === "information"
                  ? "bg-emerald-400"
                  : lvl === "debug"
                    ? "bg-violet-400"
                    : "bg-slate-500";

      return (
        <li
          key={key}
          data-log-id={entry.id}
          onClick={() => setDrawerEntry(entry)}
          className={`log-row group cursor-pointer ${colsClass} ${rowTone} ${prefs.compact ? "is-compact" : ""} ${
            pulseLogId === entry.id ? "is-pulse" : ""
          }`}
        >
          {/* Fixed-width Timestamp — strictly vertically centered on 20px first-line axis */}
          {prefs.timestamps && (
            <span
              className="flex h-5 select-none items-center font-mono text-[11px] text-[var(--log-muted)]"
              title={new Date(entry.timestamp).toISOString()}
            >
              {formatClock24(entry.timestamp)}
            </span>
          )}

          {/* Fixed-width Level Marker — dot centered on 20px axis, rail stretches full row height */}
          <span
            className={`flex justify-center ${isRail ? "h-full py-0.5" : "h-5 items-center"}`}
            title={entry.level}
          >
            {isRail ? (
              <span className={`w-[3px] rounded-full ${markerColor}`} />
            ) : (
              <span className={`size-2 rounded-full ${markerColor}`} />
            )}
          </span>

          {/* Fixed-width Source Pill (in merged views) — strictly centered on 20px axis */}
          {showSourceCol && (
            <span className="flex h-5 items-center overflow-hidden">
              <span
                className={`inline-flex h-[18px] max-w-full items-center overflow-hidden rounded px-1.5 font-mono text-[10.5px] font-semibold ${sourcePillClass(
                  srcName
                )}`}
                title={entry.ruleName ? `${entry.ruleName} (${entry.source})` : entry.source}
              >
                <span className="truncate">{srcName}</span>
              </span>
            </span>
          )}

          {/* Message Body */}
          <div className="min-w-0 pr-24">
            <div
              className={`min-h-5 leading-5 font-mono ${fontSizeClass} ${
                prefs.wrap ? "break-words whitespace-pre-wrap" : "truncate whitespace-nowrap"
              }`}
            >
              {parsedJson ? (
                <span className="inline-flex flex-wrap items-center gap-x-2.5 gap-y-0.5">
                  {flattenJsonObject(parsedJson).map(([k, v]) => {
                    const formatted =
                      v === null ? "null" : typeof v === "string" ? `"${v}"` : JSON.stringify(v);
                    const valTone =
                      v === null
                        ? "text-slate-400 italic"
                        : typeof v === "number"
                          ? "text-sky-400"
                          : typeof v === "boolean"
                            ? "text-amber-400"
                            : "text-emerald-400";
                    return (
                      <span key={k} className="inline-flex items-baseline">
                        <span className="text-[var(--log-muted)]">{k}=</span>
                        <span className={valTone}>{renderHighlighted(formatted, regex, searchInverse)}</span>
                      </span>
                    );
                  })}
                </span>
              ) : (
                <span>{renderHighlighted(entry.message, regex, searchInverse)}</span>
              )}

              {run && (
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    setOpenRuns((prev) => {
                      const next = new Set(prev);
                      if (next.has(run.id)) next.delete(run.id);
                      else next.add(run.id);
                      return next;
                    });
                  }}
                  className="ml-2 inline-flex h-[18px] items-center rounded-full bg-slate-500/25 px-2 align-middle font-mono text-[10.5px] font-semibold text-current hover:bg-slate-500/40"
                >
                  ×{run.size}
                </button>
              )}

              {(entry.banTriggered || entry.level === "Match") && (
                <span className="ml-2 inline-flex items-center gap-1.5 align-middle">
                  <span
                    className={`inline-flex h-[18px] items-center rounded px-1.5 text-[10px] font-bold tracking-wide text-white ${
                      entry.banTriggered ? "bg-rose-600" : "bg-sky-600"
                    }`}
                  >
                    {entry.banTriggered ? t.badgeBan : t.badgeMatch}
                  </span>
                  {entry.matchedIps?.map((ip) => (
                    <span
                      key={ip}
                      className="inline-flex h-[18px] items-center rounded bg-sky-500/18 px-1.5 font-mono text-[10.5px] font-semibold text-sky-400"
                    >
                      {ip}
                    </span>
                  ))}
                </span>
              )}
            </div>

            {entry.detail && (
              <div
                className={`mt-0.5 font-mono text-[11.5px] leading-snug ${
                  entry.banTriggered ? "text-rose-400" : "text-amber-400"
                }`}
              >
                {renderHighlighted(entry.detail, regex, searchInverse)}
              </div>
            )}
          </div>

          {/* Hover Floating Action Bar — strictly centered on top row */}
          <div
            className="pointer-events-none absolute top-1 right-2.5 flex items-center gap-1 rounded-md border border-border/80 bg-surface/95 p-0.5 opacity-0 shadow-sm backdrop-blur-sm transition-opacity group-hover:pointer-events-auto group-hover:opacity-100"
            onClick={(e) => e.stopPropagation()}
          >
            <button
              type="button"
              onClick={async () => {
                if (await copyText(entry.message)) {
                  setCopiedId(entry.id);
                  window.setTimeout(() => setCopiedId((cur) => (cur === entry.id ? null : cur)), 1100);
                }
              }}
              className="inline-flex h-6 items-center gap-1 rounded px-1.5 text-[11px] font-medium text-muted hover:bg-default hover:text-foreground"
            >
              {copiedId === entry.id ? <Check className="size-3 text-emerald-500" /> : <Copy className="size-3" />}
              <span>{copiedId === entry.id ? t.copied : t.copy}</span>
            </button>

            <button
              type="button"
              onClick={() => setDrawerEntry(entry)}
              className="inline-flex h-6 items-center gap-1 rounded px-1.5 text-[11px] font-medium text-muted hover:bg-default hover:text-foreground"
            >
              <Eye className="size-3" />
              <span>{t.actDetails}</span>
            </button>

            {entry.stream === "source" && (
              <button
                type="button"
                onClick={() => onSendToTester(entry)}
                className="inline-flex h-6 items-center gap-1 rounded bg-accent/12 px-1.5 text-[11px] font-semibold text-accent hover:bg-accent/20"
              >
                <FlaskConical className="size-3" />
                <span>{t.actTest}</span>
              </button>
            )}
          </div>
        </li>
      );
    });
  };

  const streamChipMeta: { label: string; color: "success" | "warning" | "danger" | "default" } =
    paused
      ? { label: t.streamPaused(pausedCount), color: "warning" }
      : streamHealth === "live"
        ? { label: t.streamLive, color: "success" }
        : streamHealth === "error"
          ? { label: t.streamError, color: "danger" }
          : streamHealth === "reconnecting"
            ? { label: t.streamReconnecting, color: "warning" }
            : { label: t.streamConnecting, color: "default" };

  return (
    <div className="flex h-[calc(100dvh-56px)] w-full overflow-hidden bg-background">
      {/* Left Source Sidebar (Desktop) */}
      <aside className="hidden w-60 shrink-0 flex-col border-r border-border bg-surface lg:flex" aria-label="Log sources">
        <div className="border-b border-border p-2.5">
          <SearchField
            aria-label={t.filterSourcesPlaceholder}
            value={sourceFilter}
            onChange={setSourceFilter}
            className="w-full"
          >
            <SearchField.Group className="h-8 border border-border bg-background/70 shadow-none">
              <SearchField.SearchIcon />
              <SearchField.Input placeholder={t.filterSourcesPlaceholder} className="text-xs" />
              <SearchField.ClearButton />
            </SearchField.Group>
          </SearchField>
        </div>

        <div className="thin-scroll flex-1 overflow-y-auto px-2 py-2.5">
          <div className="px-2 pb-1.5 text-[11px] font-semibold text-muted">{t.viewsHeading}</div>
          <ul className="flex flex-col gap-0.5">
            {[
              { id: "view:all", label: t.viewAll, count: logs.length, banCount: sidebarStats.totalBans },
              { id: "view:client", label: t.viewClient, count: sidebarStats.clientCount, banCount: 0 },
              { id: "view:source", label: t.viewSource, count: sidebarStats.sourceCount, banCount: sidebarStats.sourceBans },
            ].map((item) => {
              const active = primarySource === item.id;
              const isPinned = pinnedSource === item.id;
              return (
                <li key={item.id} className="group flex items-center gap-0.5">
                  <button
                    type="button"
                    onClick={() => {
                      setPrimarySource(item.id);
                      setPrimaryAutoScroll(true);
                      setTimeRange(null);
                    }}
                    className={`flex h-8 min-w-0 flex-1 items-center justify-between gap-2 rounded-lg px-2 text-left text-xs transition-colors ${
                      active
                        ? "bg-accent/14 font-semibold text-accent"
                        : "text-foreground/85 hover:bg-default/70"
                    }`}
                  >
                    <span className="truncate">{item.label}</span>
                    <span className="flex shrink-0 items-center gap-1">
                      {item.banCount > 0 && (
                        <span className="inline-flex h-4 items-center rounded bg-rose-500/16 px-1.5 text-[10px] font-semibold tabular-nums text-rose-600 dark:text-rose-400">
                          {t.banShort(item.banCount)}
                        </span>
                      )}
                      <span className="font-mono text-[11px] text-muted">{item.count}</span>
                    </span>
                  </button>
                  <button
                    type="button"
                    onClick={() => setPinnedSource(isPinned ? null : item.id)}
                    title={isPinned ? t.unpinSplit : t.pinSplit}
                    className={`flex size-7 shrink-0 items-center justify-center rounded-md text-muted transition-opacity hover:bg-default hover:text-foreground ${
                      isPinned ? "bg-accent/15 text-accent opacity-100" : "opacity-0 group-hover:opacity-100"
                    }`}
                  >
                    {isPinned ? <X className="size-3.5" /> : <Columns2 className="size-3.5" />}
                  </button>
                </li>
              );
            })}
          </ul>

          <div className="mt-4 flex items-center justify-between px-2 pb-1.5 text-[11px] font-semibold text-muted">
            <span>{t.monitoredRulesHeading}</span>
            <span className="font-mono">{sidebarStats.sortedRules.length}</span>
          </div>

          <ul className="flex flex-col gap-0.5">
            {filteredSidebarRules.map((name) => {
              const id = `rule:${name}`;
              const active = primarySource === id;
              const isPinned = pinnedSource === id;
              const count = sidebarStats.counts.get(name) || 0;
              const banCount = sidebarStats.bans.get(name) || 0;
              return (
                <li key={id} className="group flex items-center gap-0.5">
                  <button
                    type="button"
                    onClick={() => {
                      setPrimarySource(id);
                      setPrimaryAutoScroll(true);
                      setTimeRange(null);
                    }}
                    title={name}
                    className={`flex h-8 min-w-0 flex-1 items-center gap-2 rounded-lg px-2 text-left text-xs transition-colors ${
                      active
                        ? "bg-accent/14 font-semibold text-accent"
                        : count > 0
                          ? "text-foreground/90 hover:bg-default/70"
                          : "text-muted hover:bg-default/60"
                    }`}
                  >
                    <span
                      className={`size-1.5 shrink-0 rounded-full ${
                        banCount > 0 ? "bg-rose-500" : count > 0 ? "bg-emerald-500" : "bg-border"
                      }`}
                    />
                    <span className="min-w-0 flex-1 truncate">{name}</span>
                    <span className="flex shrink-0 items-center gap-1">
                      {banCount > 0 && (
                        <span className="inline-flex h-4 items-center rounded bg-rose-500/16 px-1.5 text-[10px] font-semibold tabular-nums text-rose-600 dark:text-rose-400">
                          {t.banShort(banCount)}
                        </span>
                      )}
                      <span className="font-mono text-[11px] text-muted">{count}</span>
                    </span>
                  </button>
                  <button
                    type="button"
                    onClick={() => setPinnedSource(isPinned ? null : id)}
                    title={isPinned ? t.unpinSplit : t.pinSplit}
                    className={`flex size-7 shrink-0 items-center justify-center rounded-md text-muted transition-opacity hover:bg-default hover:text-foreground ${
                      isPinned ? "bg-accent/15 text-accent opacity-100" : "opacity-0 group-hover:opacity-100"
                    }`}
                  >
                    {isPinned ? <X className="size-3.5" /> : <Columns2 className="size-3.5" />}
                  </button>
                </li>
              );
            })}
          </ul>
        </div>

        <div className="flex h-11 shrink-0 items-center justify-between gap-2 border-t border-border px-3">
          <Chip size="sm" variant="soft" color={streamChipMeta.color} className="h-6 text-[11px] font-semibold">
            {streamChipMeta.label}
          </Chip>
          <span className="font-mono text-[11px] text-muted">{t.bufferedCount(logs.length)}</span>
        </div>
      </aside>

      {/* Right Main Log Workspace */}
      <div className="flex min-w-0 flex-1 flex-col overflow-hidden">
        {streamError && (
          <Alert status="danger" className="rounded-none border-b border-border py-2 text-xs">
            <Alert.Indicator />
            <Alert.Content>
              <Alert.Description>{streamError}</Alert.Description>
            </Alert.Content>
          </Alert>
        )}

        {/* Toolbar Row 1: Search + Controls (strictly single-axis centered) */}
        <div className="flex flex-wrap items-center gap-2 border-b border-border bg-surface px-3 py-2">
          {/* Mobile source selector */}
          <div className="w-44 lg:hidden">
            <Select
              aria-label={t.viewsHeading}
              value={primarySource}
              onChange={(val) => {
                setPrimarySource(String(val ?? "view:all"));
                setPrimaryAutoScroll(true);
                setTimeRange(null);
              }}
            >
              <Select.Trigger className="h-8 border border-border bg-background text-xs shadow-none">
                <Select.Value />
                <Select.Indicator />
              </Select.Trigger>
              <Select.Popover>
                <ListBox>
                  <ListBox.Item id="view:all" textValue={t.viewAll}>{t.viewAll}</ListBox.Item>
                  <ListBox.Item id="view:client" textValue={t.viewClient}>{t.viewClient}</ListBox.Item>
                  <ListBox.Item id="view:source" textValue={t.viewSource}>{t.viewSource}</ListBox.Item>
                  {sidebarStats.sortedRules.map((name) => (
                    <ListBox.Item key={`rule:${name}`} id={`rule:${name}`} textValue={name}>
                      {name}
                    </ListBox.Item>
                  ))}
                </ListBox>
              </Select.Popover>
            </Select>
          </div>

          {/* Search box with inline regex & inverse buttons */}
          <div className="relative flex min-w-[220px] flex-1 items-center">
            <SearchField
              aria-label={t.searchLogsPlaceholder}
              value={searchText}
              onChange={setSearchText}
              isInvalid={Boolean(regexError)}
              className="w-full"
            >
              <SearchField.Group className="h-8 border border-border bg-background/70 pr-1.5 shadow-none">
                <SearchField.SearchIcon />
                <SearchField.Input
                  ref={searchInputRef}
                  placeholder={t.searchLogsPlaceholder}
                  className="font-mono text-xs"
                />
                {searchText.trim() && !regexError && (
                  <span className="shrink-0 font-mono text-[11px] text-muted">
                    {primaryMatched.length}/{primaryBaseEntries.length}
                  </span>
                )}
                <SearchField.ClearButton />
                <Tooltip delay={250}>
                  <Tooltip.Trigger>
                    <button
                      type="button"
                      onClick={() => setSearchRegex((v) => !v)}
                      aria-pressed={searchRegex}
                      className={`ml-0.5 inline-flex h-6 items-center rounded px-1.5 font-mono text-[11px] font-semibold transition-colors ${
                        searchRegex ? "bg-accent text-accent-foreground" : "text-muted hover:bg-default hover:text-foreground"
                      }`}
                    >
                      .*
                    </button>
                  </Tooltip.Trigger>
                  <Tooltip.Content placement="bottom"><p className="text-xs">{t.regexTooltip}</p></Tooltip.Content>
                </Tooltip>
                <Tooltip delay={250}>
                  <Tooltip.Trigger>
                    <button
                      type="button"
                      onClick={() => setSearchInverse((v) => !v)}
                      aria-pressed={searchInverse}
                      className={`inline-flex h-6 items-center rounded px-1.5 font-mono text-[11px] font-semibold transition-colors ${
                        searchInverse ? "bg-accent text-accent-foreground" : "text-muted hover:bg-default hover:text-foreground"
                      }`}
                    >
                      !=
                    </button>
                  </Tooltip.Trigger>
                  <Tooltip.Content placement="bottom"><p className="text-xs">{t.inverseTooltip}</p></Tooltip.Content>
                </Tooltip>
              </SearchField.Group>
            </SearchField>
          </div>

          {/* Popovers & Actions */}
          <div className="flex items-center gap-1.5">
            <Popover>
              <Button size="sm" variant="tertiary" className="h-8 gap-1.5 border border-border bg-background/60 px-2.5 text-xs">
                <Layers className="size-3.5" />
                <span>{levels.size === ALL_LEVELS.length ? t.levelsBtn : t.levelsBtnCount(levels.size, ALL_LEVELS.length)}</span>
              </Button>
              <Popover.Content placement="bottom end" className="w-60 p-3">
                <Popover.Dialog>
                  <div className="mb-2.5 flex items-center justify-between">
                    <Popover.Heading className="text-xs font-semibold">{t.visibleLevels}</Popover.Heading>
                    <div className="flex items-center gap-2">
                      <button type="button" onClick={() => setQuickMode("all")} className="text-[11px] font-medium text-accent hover:underline">
                        {t.allBtn}
                      </button>
                      <button
                        type="button"
                        onClick={() => setLevels(new Set(["ban", "match", "error", "warning"]))}
                        className="text-[11px] font-medium text-accent hover:underline"
                      >
                        {t.alertsBtn}
                      </button>
                    </div>
                  </div>
                  <div className="flex flex-col gap-2">
                    {levelMeta.map((item) => (
                      <Checkbox
                        key={item.key}
                        id={`lvl-${item.key}`}
                        isSelected={levels.has(item.key)}
                        onChange={(checked) => {
                          setLevels((prev) => {
                            const next = new Set(prev);
                            if (checked) next.add(item.key);
                            else next.delete(item.key);
                            return next;
                          });
                        }}
                      >
                        <Checkbox.Content className="flex items-center gap-2 text-xs">
                          <Checkbox.Control>
                            <Checkbox.Indicator />
                          </Checkbox.Control>
                          <span className={`size-2 rounded-full ${item.dot}`} />
                          <span>{item.label}</span>
                        </Checkbox.Content>
                      </Checkbox>
                    ))}
                  </div>
                </Popover.Dialog>
              </Popover.Content>
            </Popover>

            <Popover>
              <Button size="sm" variant="tertiary" className="h-8 gap-1.5 border border-border bg-background/60 px-2.5 text-xs">
                <SlidersHorizontal className="size-3.5" />
                <span>{t.displayBtn}</span>
              </Button>
              <Popover.Content placement="bottom end" className="w-64 p-3">
                <Popover.Dialog className="flex flex-col gap-3">
                  <div className="flex items-center justify-between">
                    <span className="text-xs font-medium text-foreground">{t.fontSize}</span>
                    <div className="inline-flex rounded-lg border border-border p-0.5">
                      {(["small", "medium", "large"] as LogFontSize[]).map((sz) => (
                        <button
                          key={sz}
                          type="button"
                          onClick={() => onPrefsChange({ ...prefs, size: sz })}
                          className={`h-6 w-7 rounded-md text-xs font-semibold transition-colors ${
                            prefs.size === sz ? "bg-accent text-accent-foreground" : "text-muted hover:text-foreground"
                          }`}
                        >
                          {sz === "small" ? "S" : sz === "medium" ? "M" : "L"}
                        </button>
                      ))}
                    </div>
                  </div>
                  {(
                    [
                      ["compact", t.optCompact],
                      ["wrap", t.optWrap],
                      ["timestamps", t.optTimestamps],
                      ["fold", t.optFold],
                      ["json", t.optJson],
                      ["dedupFiles", t.optDedup],
                      ["lightDeck", t.optLightDeck],
                    ] as Array<[keyof LogDisplayPrefs, string]>
                  ).map(([key, label]) => (
                    <Switch
                      key={key}
                      size="sm"
                      isSelected={Boolean(prefs[key])}
                      onChange={(checked) => onPrefsChange({ ...prefs, [key]: checked })}
                    >
                      <Switch.Content className="flex w-full items-center justify-between text-xs">
                        <span>{label}</span>
                        <Switch.Control>
                          <Switch.Thumb />
                        </Switch.Control>
                      </Switch.Content>
                    </Switch>
                  ))}
                </Popover.Dialog>
              </Popover.Content>
            </Popover>

            <Button
              size="sm"
              variant={paused ? "primary" : "tertiary"}
              className={`h-8 gap-1.5 px-2.5 text-xs ${paused ? "" : "border border-border bg-background/60"}`}
              onPress={onTogglePause}
            >
              {paused ? <Play className="size-3.5" /> : <Pause className="size-3.5" />}
              <span>{paused ? (pausedCount > 0 ? t.resumeCount(pausedCount) : t.resume) : t.pause}</span>
            </Button>

            <Tooltip delay={250}>
              <Tooltip.Trigger>
                <Button
                  size="sm"
                  variant="tertiary"
                  isIconOnly
                  className="size-8 border border-border bg-background/60"
                  onPress={handleExport}
                  aria-label={t.exportBtn}
                >
                  <Download className="size-3.5" />
                </Button>
              </Tooltip.Trigger>
              <Tooltip.Content placement="bottom"><p className="text-xs">{t.exportBtn}</p></Tooltip.Content>
            </Tooltip>

            <Tooltip delay={250}>
              <Tooltip.Trigger>
                <Button
                  size="sm"
                  variant="tertiary"
                  isIconOnly
                  className="size-8 border border-border bg-background/60 text-muted hover:text-rose-500"
                  onPress={onClearLogs}
                  aria-label={t.clearBtn}
                >
                  <Trash2 className="size-3.5" />
                </Button>
              </Tooltip.Trigger>
              <Tooltip.Content placement="bottom"><p className="text-xs">{t.clearBtn}</p></Tooltip.Content>
            </Tooltip>
          </div>
        </div>

        {/* Toolbar Row 2: One-click Quick Filter Chips + Compact Interactive Histogram */}
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border bg-surface/60 px-3 py-1.5">
          <div className="flex flex-wrap items-center gap-1.5">
            <button
              type="button"
              onClick={() => setQuickMode("all")}
              className={`inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors ${
                activeQuickMode === "all"
                  ? "bg-accent text-accent-foreground"
                  : "border border-border bg-surface text-foreground/80 hover:bg-default"
              }`}
            >
              <span>{t.quickAll}</span>
              <span className="font-mono text-[11px] opacity-80">{quickCounts.all}</span>
            </button>

            <button
              type="button"
              onClick={() => setQuickMode("matchBan")}
              className={`inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors ${
                activeQuickMode === "matchBan"
                  ? "bg-sky-600 text-white"
                  : "border border-border bg-surface text-foreground/80 hover:bg-default"
              }`}
            >
              <span>{t.quickMatchBan}</span>
              <span className="font-mono text-[11px] opacity-80">{quickCounts.matchBan}</span>
            </button>

            <button
              type="button"
              onClick={() => setQuickMode("banOnly")}
              className={`inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors ${
                activeQuickMode === "banOnly"
                  ? "bg-rose-600 text-white"
                  : "border border-border bg-surface text-rose-600 hover:bg-rose-500/10 dark:text-rose-400"
              }`}
            >
              <span>{t.quickBanOnly}</span>
              <span className="font-mono text-[11px] opacity-85">{quickCounts.banOnly}</span>
            </button>

            <button
              type="button"
              onClick={() => setQuickMode("warnErr")}
              className={`inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors ${
                activeQuickMode === "warnErr"
                  ? "bg-amber-600 text-white"
                  : "border border-border bg-surface text-amber-600 hover:bg-amber-500/10 dark:text-amber-400"
              }`}
            >
              <span>{t.quickWarnErr}</span>
              <span className="font-mono text-[11px] opacity-85">{quickCounts.warnErr}</span>
            </button>

            {isMergedView(primarySource) && (
              <button
                type="button"
                onClick={() => onPrefsChange({ ...prefs, dedupFiles: !prefs.dedupFiles })}
                className={`inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors ${
                  prefs.dedupFiles
                    ? "border border-accent/40 bg-accent/12 text-accent"
                    : "border border-border bg-surface text-muted hover:text-foreground"
                }`}
              >
                <span>{t.quickDedup}</span>
              </button>
            )}

            {timeRange && (
              <Chip size="sm" variant="soft" color="accent" className="h-7 gap-1 px-2 text-xs">
                <span className="font-mono text-[11px]">
                  {formatClock24(timeRange.from)}–{formatClock24(timeRange.to)}
                </span>
                <button type="button" onClick={() => setTimeRange(null)} className="ml-0.5 hover:opacity-70" aria-label="Clear time range">
                  <X className="size-3" />
                </button>
              </Chip>
            )}

            {regexError && (
              <Chip size="sm" variant="soft" color="danger" className="h-7 text-xs">
                {regexError}
              </Chip>
            )}

            {hasFilters && (
              <button type="button" onClick={resetAllFilters} className="px-1.5 text-xs font-medium text-accent hover:underline">
                {t.resetFilters}
              </button>
            )}
          </div>

          {/* Compact Interactive SVG Volume Histogram */}
          <div className="hidden items-center gap-3 xl:flex">
            <span className="text-[11px] font-mono text-muted">
              {histHoverText || t.linesSummary(primaryMatched.length, primaryBaseEntries.length, primaryRows.length)}
            </span>
            <div
              ref={histRef}
              className="relative h-7 w-56 cursor-crosshair select-none rounded-md border border-border/70 bg-background/70 px-1 py-0.5"
              title={t.histHint}
              onPointerDown={(e) => {
                if (!histogram) return;
                e.currentTarget.setPointerCapture(e.pointerId);
                const idx = bucketFromPointer(e);
                setHistDrag({ start: idx, end: idx });
              }}
              onPointerMove={(e) => {
                if (!histogram) return;
                const idx = bucketFromPointer(e);
                const b = histogram.buckets[idx];
                if (b) {
                  setHistHoverText(t.histHover(formatClock24(b.start), formatClock24(b.end), b.total, b.errors, b.matches));
                }
                if (histDrag) setHistDrag({ ...histDrag, end: idx });
              }}
              onPointerLeave={() => {
                if (!histDrag) setHistHoverText(null);
              }}
              onPointerUp={() => {
                if (!histDrag || !histogram) return;
                const a = Math.min(histDrag.start, histDrag.end);
                const b = Math.max(histDrag.start, histDrag.end);
                setHistDrag(null);
                setTimeRange({
                  from: histogram.minT + a * histogram.width,
                  to: histogram.minT + (b + 1) * histogram.width,
                });
              }}
              onPointerCancel={() => setHistDrag(null)}
            >
              {histogram && (
                <svg viewBox="0 0 220 24" className="h-full w-full" preserveAspectRatio="none">
                  {histogram.buckets.map((b, i) => {
                    if (b.total === 0) return null;
                    const colW = 220 / HIST_BUCKETS;
                    const x = i * colW + 0.6;
                    const w = Math.max(2, colW - 1.2);
                    const totalH = Math.max(2, (b.total / histogram.peak) * 22);
                    const errH = b.errors > 0 ? Math.max(2, (b.errors / b.total) * totalH) : 0;
                    const matchH = b.matches > 0 ? Math.max(2, (b.matches / b.total) * totalH) : 0;
                    const okH = Math.max(0, totalH - errH - matchH);

                    const sel = histDrag
                      ? {
                          from: histogram.minT + Math.min(histDrag.start, histDrag.end) * histogram.width,
                          to: histogram.minT + (Math.max(histDrag.start, histDrag.end) + 1) * histogram.width,
                        }
                      : timeRange;
                    const outside = sel !== null && (b.end <= sel.from || b.start >= sel.to);
                    const op = outside ? 0.25 : 0.9;
                    let y = 24;
                    return (
                      <g key={i} opacity={op}>
                        {errH > 0 && <rect x={x} y={(y -= errH)} width={w} height={errH} fill="#f43f5e" />}
                        {matchH > 0 && <rect x={x} y={(y -= matchH)} width={w} height={matchH} fill="#38bdf8" />}
                        {okH > 0 && <rect x={x} y={(y -= okH)} width={w} height={okH} fill="#94a3b8" />}
                      </g>
                    );
                  })}
                </svg>
              )}
            </div>
          </div>
        </div>

        {/* Log Panes (Single or Side-by-Side Split) */}
        <div className={`grid min-h-0 flex-1 ${pinnedSource ? "grid-cols-1 divide-y divide-border lg:grid-cols-2 lg:divide-x lg:divide-y-0" : "grid-cols-1"}`}>
          {/* Primary Pane */}
          <div className={`relative flex min-h-0 flex-col overflow-hidden log-deck ${prefs.lightDeck && theme === "light" ? "log-deck-light" : ""}`}>
            <div
              ref={primaryViewportRef}
              onScroll={(e) => {
                const vp = e.currentTarget;
                setPrimaryAutoScroll(vp.scrollHeight - vp.scrollTop - vp.clientHeight < 36);
              }}
              className="thin-scroll flex-1 overflow-y-auto"
              role="log"
              aria-label="Live log entries"
            >
              {primaryRows.length === 0 ? (
                <div className="flex h-full items-center justify-center p-8 text-xs text-[var(--log-muted)]">
                  {t.noMatchingLogs}
                </div>
              ) : (
                <ul className="m-0 list-none p-0">{renderLogRows(primaryRows, isMergedView(primarySource))}</ul>
              )}
            </div>

            {!primaryAutoScroll && (
              <Button
                size="sm"
                variant="primary"
                className="absolute right-4 bottom-4 h-8 gap-1.5 rounded-full px-3.5 text-xs font-semibold shadow-lg"
                onPress={() => {
                  setPrimaryAutoScroll(true);
                  const vp = primaryViewportRef.current;
                  if (vp) vp.scrollTop = vp.scrollHeight;
                }}
              >
                <ArrowDown className="size-3.5" />
                <span>{t.jumpLatest}</span>
              </Button>
            )}
          </div>

          {/* Optional Pinned Split Pane */}
          {pinnedSource && (
            <div className={`relative flex min-h-0 flex-col overflow-hidden log-deck ${prefs.lightDeck && theme === "light" ? "log-deck-light" : ""}`}>
              <div className="flex h-9 shrink-0 items-center justify-between gap-2 border-b border-white/10 bg-black/25 px-3">
                <div className="flex min-w-0 items-center gap-2">
                  <Columns2 className="size-3.5 text-sky-400" />
                  <span className="truncate font-mono text-xs font-semibold text-slate-100">
                    {sourceLabel(pinnedSource)}
                  </span>
                  <span className="font-mono text-[11px] text-slate-400">{pinnedRows.length}</span>
                </div>
                <button
                  type="button"
                  onClick={() => setPinnedSource(null)}
                  className="inline-flex h-6 items-center gap-1 rounded px-2 text-xs text-slate-300 hover:bg-white/10 hover:text-white"
                >
                  <X className="size-3.5" />
                  <span>{t.unpinSplit}</span>
                </button>
              </div>

              <div
                ref={pinnedViewportRef}
                onScroll={(e) => {
                  const vp = e.currentTarget;
                  setPinnedAutoScroll(vp.scrollHeight - vp.scrollTop - vp.clientHeight < 36);
                }}
                className="thin-scroll flex-1 overflow-y-auto"
                role="log"
                aria-label="Pinned log stream"
              >
                {pinnedRows.length === 0 ? (
                  <div className="flex h-full items-center justify-center p-8 text-xs text-[var(--log-muted)]">
                    {t.noMatchingLogs}
                  </div>
                ) : (
                  <ul className="m-0 list-none p-0">{renderLogRows(pinnedRows, isMergedView(pinnedSource))}</ul>
                )}
              </div>

              {!pinnedAutoScroll && (
                <Button
                  size="sm"
                  variant="primary"
                  className="absolute right-4 bottom-4 h-8 gap-1.5 rounded-full px-3.5 text-xs font-semibold shadow-lg"
                  onPress={() => {
                    setPinnedAutoScroll(true);
                    const vp = pinnedViewportRef.current;
                    if (vp) vp.scrollTop = vp.scrollHeight;
                  }}
                >
                  <ArrowDown className="size-3.5" />
                  <span>{t.jumpLatest}</span>
                </Button>
              )}
            </div>
          )}
        </div>
      </div>

      {/* HeroUI v3 Slide-Over Log Details Drawer */}
      <LogDetailsDrawer
        lang={lang}
        entry={drawerEntry}
        hasActiveFilters={hasFilters}
        onClose={() => setDrawerEntry(null)}
        onFilterByValue={(val) => {
          setSearchText(val);
          setSearchRegex(false);
          setSearchInverse(false);
          setPrimaryAutoScroll(true);
        }}
        onSeeInContext={handleSeeInContext}
        onSendToTester={onSendToTester}
      />
    </div>
  );
}
