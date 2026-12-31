import { Button, Chip, Drawer, Table } from "@heroui/react";
import { Check, Copy, Download, Eye, Filter, FlaskConical } from "lucide-react";
import { useState } from "react";
import { copyText } from "../lib/api";
import { formatDateTime24, formatRelativeTime, getDict, type Lang } from "../lib/i18n";
import type { ClientLogEntry, LevelKey } from "../types/api";

export function normalizeLevelKey(level: string): LevelKey {
  switch (level) {
    case "Ban":
      return "ban";
    case "Match":
      return "match";
    case "Error":
    case "Fatal":
      return "error";
    case "Warning":
      return "warning";
    case "Information":
      return "information";
    case "Debug":
    case "Verbose":
      return "debug";
    default:
      return "line";
  }
}

export function tryParseJsonObject(text: string): Record<string, unknown> | null {
  if (!text || text.length < 2 || text[0] !== "{" || text[text.length - 1] !== "}") {
    return null;
  }
  try {
    const parsed: unknown = JSON.parse(text);
    if (parsed && typeof parsed === "object" && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
  } catch {
    // not JSON
  }
  return null;
}

export function flattenJsonObject(
  obj: Record<string, unknown>,
  prefix = "",
  out: Array<[string, unknown]> = []
): Array<[string, unknown]> {
  for (const [key, value] of Object.entries(obj)) {
    const path = prefix ? `${prefix}.${key}` : key;
    if (value !== null && typeof value === "object" && !Array.isArray(value)) {
      flattenJsonObject(value as Record<string, unknown>, path, out);
    } else {
      out.push([path, value]);
    }
  }
  return out;
}

interface LogDetailsDrawerProps {
  lang: Lang;
  entry: ClientLogEntry | null;
  hasActiveFilters: boolean;
  onClose: () => void;
  onFilterByValue: (value: string) => void;
  onSeeInContext: (entry: ClientLogEntry) => void;
  onSendToTester: (entry: ClientLogEntry) => void;
}

export function LogDetailsDrawer({
  lang,
  entry,
  hasActiveFilters,
  onClose,
  onFilterByValue,
  onSeeInContext,
  onSendToTester,
}: LogDetailsDrawerProps) {
  const t = getDict(lang);
  const [copied, setCopied] = useState(false);

  const parsedJson = entry ? tryParseJsonObject(entry.message) : null;
  const fields = parsedJson ? flattenJsonObject(parsedJson) : [];
  const rawDisplay = entry ? (parsedJson ? JSON.stringify(parsedJson, null, 2) : entry.message) : "";
  const levelKey = entry ? normalizeLevelKey(entry.level) : "line";

  const chipColor: "danger" | "accent" | "warning" | "success" | "default" =
    levelKey === "ban" || levelKey === "error"
      ? "danger"
      : levelKey === "match"
        ? "accent"
        : levelKey === "warning"
          ? "warning"
          : levelKey === "information"
            ? "success"
            : "default";

  const handleCopy = async () => {
    if (!rawDisplay) return;
    if (await copyText(rawDisplay)) {
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1200);
    }
  };

  const handleDownload = () => {
    if (!entry) return;
    const ext = parsedJson ? "json" : "txt";
    const mime = parsedJson ? "application/json;charset=utf-8" : "text/plain;charset=utf-8";
    const url = URL.createObjectURL(new Blob([rawDisplay], { type: mime }));
    const a = document.createElement("a");
    a.href = url;
    a.download = `log-${entry.id}.${ext}`;
    a.click();
    URL.revokeObjectURL(url);
  };

  return (
    <Drawer.Backdrop
      variant="blur"
      isOpen={entry !== null}
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
    >
      <Drawer.Content placement="right">
        <Drawer.Dialog className="flex h-full w-full max-w-[540px] flex-col">
          <Drawer.CloseTrigger />
          {entry && (
            <>
              <Drawer.Header className="flex flex-col gap-1.5 border-b border-border pb-4 pr-10">
                <div className="flex items-center gap-2">
                  <Chip size="sm" variant="soft" color={chipColor} className="h-6 text-xs font-semibold">
                    {entry.level}
                  </Chip>
                  <Drawer.Heading className="font-mono text-sm font-semibold text-foreground">
                    {formatDateTime24(entry.timestamp)}
                  </Drawer.Heading>
                </div>
                <p className="text-xs text-muted">
                  {formatRelativeTime(entry.timestamp, lang)} ·{" "}
                  <span className="font-mono">{new Date(entry.timestamp).toISOString()}</span>
                </p>
              </Drawer.Header>

              <Drawer.Body className="thin-scroll flex flex-1 flex-col gap-5 overflow-y-auto py-4">
                {/* Metadata grid */}
                <dl className="grid grid-cols-1 gap-3 rounded-xl border border-border bg-surface-secondary/50 p-3.5 sm:grid-cols-2">
                  <div>
                    <dt className="text-[11px] font-medium text-muted">{t.drawerStream}</dt>
                    <dd className="mt-0.5 text-xs font-medium text-foreground">
                      {entry.stream === "source" ? t.drawerStreamSource : t.drawerStreamClient}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-[11px] font-medium text-muted">{t.drawerSource}</dt>
                    <dd className="mt-0.5 break-all font-mono text-xs text-foreground">{entry.source || "—"}</dd>
                  </div>
                  {entry.ruleName && (
                    <div>
                      <dt className="text-[11px] font-medium text-muted">{t.drawerRule}</dt>
                      <dd className="mt-0.5 font-mono text-xs font-semibold text-accent">{entry.ruleName}</dd>
                    </div>
                  )}
                  {entry.matchedIps && entry.matchedIps.length > 0 && (
                    <div>
                      <dt className="text-[11px] font-medium text-muted">{t.drawerIps}</dt>
                      <dd className="mt-0.5 flex flex-wrap gap-1">
                        {entry.matchedIps.map((ip) => (
                          <Chip key={ip} size="sm" variant="soft" color="accent" className="h-5 font-mono text-[11px]">
                            {ip}
                          </Chip>
                        ))}
                      </dd>
                    </div>
                  )}
                  {entry.detail && (
                    <div className="sm:col-span-2">
                      <dt className="text-[11px] font-medium text-muted">{t.drawerDetail}</dt>
                      <dd className="mt-0.5 font-mono text-xs text-amber-600 dark:text-amber-400">{entry.detail}</dd>
                    </div>
                  )}
                </dl>

                {/* Formatted JSON or Raw Message */}
                <section className="flex flex-col gap-2">
                  <div className="flex items-center justify-between gap-2">
                    <h3 className="text-xs font-semibold text-foreground">
                      {parsedJson ? t.drawerJsonHeading : t.drawerRawHeading}
                    </h3>
                    <div className="flex items-center gap-1.5">
                      <Button size="sm" variant="tertiary" className="h-7 gap-1 px-2.5 text-xs" onPress={() => void handleCopy()}>
                        {copied ? <Check className="size-3.5 text-emerald-500" /> : <Copy className="size-3.5" />}
                        <span>{copied ? t.copied : t.copy}</span>
                      </Button>
                      <Button size="sm" variant="tertiary" className="h-7 gap-1 px-2.5 text-xs" onPress={handleDownload}>
                        <Download className="size-3.5" />
                        <span>{t.drawerDownload}</span>
                      </Button>
                    </div>
                  </div>
                  <pre className="thin-scroll max-h-64 overflow-auto rounded-xl border border-border bg-[#11151c] p-3.5 font-mono text-xs leading-relaxed text-slate-200 whitespace-pre-wrap break-words">
                    {rawDisplay}
                  </pre>
                </section>

                {/* Parsed JSON fields */}
                {fields.length > 0 && (
                  <section className="flex flex-col gap-2">
                    <div className="flex items-center justify-between gap-2">
                      <h3 className="text-xs font-semibold text-foreground">{t.drawerFieldsHeading}</h3>
                      <span className="text-[11px] text-muted">{t.drawerFieldsHint}</span>
                    </div>
                    <div className="overflow-hidden rounded-xl border border-border">
                      <Table>
                        <Table.ScrollContainer>
                          <Table.Content aria-label={t.drawerFieldsHeading}>
                            <Table.Header>
                              <Table.Column isRowHeader>{t.drawerFieldCol}</Table.Column>
                              <Table.Column>{t.drawerValueCol}</Table.Column>
                              <Table.Column className="text-right">{t.colActions}</Table.Column>
                            </Table.Header>
                            <Table.Body>
                              {fields.map(([key, value]) => {
                                const display =
                                  value === null
                                    ? "null"
                                    : typeof value === "string"
                                      ? value
                                      : JSON.stringify(value);
                                return (
                                  <Table.Row key={key} id={key}>
                                    <Table.Cell className="align-middle font-mono text-xs text-muted">{key}</Table.Cell>
                                    <Table.Cell className="align-middle break-all font-mono text-xs text-foreground">
                                      {display}
                                    </Table.Cell>
                                    <Table.Cell className="text-right align-middle">
                                      <Button
                                        size="sm"
                                        variant="tertiary"
                                        className="h-6 gap-1 px-2 text-[11px]"
                                        onPress={() => {
                                          onClose();
                                          onFilterByValue(display);
                                        }}
                                      >
                                        <Filter className="size-3" />
                                        <span>{t.drawerFilterBtn}</span>
                                      </Button>
                                    </Table.Cell>
                                  </Table.Row>
                                );
                              })}
                            </Table.Body>
                          </Table.Content>
                        </Table.ScrollContainer>
                      </Table>
                    </div>
                  </section>
                )}
              </Drawer.Body>

              <Drawer.Footer className="flex items-center justify-between gap-2 border-t border-border pt-3">
                <Button slot="close" variant="tertiary" size="sm">
                  {t.drawerClose}
                </Button>
                <div className="flex items-center gap-2">
                  {hasActiveFilters && (
                    <Button
                      size="sm"
                      variant="secondary"
                      className="gap-1.5"
                      onPress={() => {
                        onClose();
                        onSeeInContext(entry);
                      }}
                    >
                      <Eye className="size-3.5" />
                      <span>{t.drawerSeeContext}</span>
                    </Button>
                  )}
                  {entry.stream === "source" && (
                    <Button
                      size="sm"
                      variant="primary"
                      className="gap-1.5"
                      onPress={() => {
                        onClose();
                        onSendToTester(entry);
                      }}
                    >
                      <FlaskConical className="size-3.5" />
                      <span>{t.drawerSendTester}</span>
                    </Button>
                  )}
                </div>
              </Drawer.Footer>
            </>
          )}
        </Drawer.Dialog>
      </Drawer.Content>
    </Drawer.Backdrop>
  );
}
