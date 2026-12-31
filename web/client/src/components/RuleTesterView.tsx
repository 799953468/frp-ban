import { Alert, Button, Card, Chip, CloseButton, Spinner, Table, Tabs, TextArea, Tooltip } from "@heroui/react";
import {
  FileCode2,
  FlaskConical,
  History,
  Play,
  Plus,
  RefreshCw,
  RotateCcw,
  Sparkles,
  Trash2,
} from "lucide-react";
import { type FormEvent, useEffect, useMemo, useState } from "react";
import {
  SAMPLE_JSON_LINE,
  SAMPLE_JSON_YAML,
  SAMPLE_SSH_LINES,
  SAMPLE_SSH_YAML,
} from "../lib/api";
import { formatDuration, getDict, type Lang } from "../lib/i18n";
import type {
  ClientLogEntry,
  ClientRuleDto,
  RuleTestRequest,
  RuleTestResult,
} from "../types/api";

export type TesterTarget = "__enabled__" | "__all__" | "__draft__" | string;

interface RuleTesterViewProps {
  lang: Lang;
  rules: ClientRuleDto[];
  enabledCount: number;
  totalCount: number;
  activeMonitorCount: number;
  rulesLoading: boolean;
  reloadingRules: boolean;
  reloadFeedback: string;
  rulesError: string;
  logs: ClientLogEntry[];
  externalPrefill: { ruleName?: string | null; line: string } | null;
  onConsumeExternalPrefill: () => void;
  onDismissReloadFeedback: () => void;
  onRefreshRules: () => void;
  onHotReloadRules: () => void;
  onRunTest: (payload: RuleTestRequest) => Promise<RuleTestResult>;
}

export function RuleTesterView({
  lang,
  rules,
  enabledCount,
  totalCount,
  activeMonitorCount,
  rulesLoading,
  reloadingRules,
  reloadFeedback,
  rulesError,
  logs,
  externalPrefill,
  onConsumeExternalPrefill,
  onDismissReloadFeedback,
  onRefreshRules,
  onHotReloadRules,
  onRunTest,
}: RuleTesterViewProps) {
  const t = getDict(lang);
  const [target, setTarget] = useState<TesterTarget>("__enabled__");
  const [mode, setMode] = useState<"loaded" | "yaml">("loaded");
  const [yamlText, setYamlText] = useState(SAMPLE_SSH_YAML);
  const [linesText, setLinesText] = useState("");
  const [testing, setTesting] = useState(false);
  const [testError, setTestError] = useState("");
  const [result, setResult] = useState<RuleTestResult | null>(null);

  // Pick up incoming line sent from LiveLogsView
  useEffect(() => {
    if (!externalPrefill) return;
    if (externalPrefill.ruleName && rules.some((r) => r.name === externalPrefill.ruleName)) {
      setTarget(externalPrefill.ruleName);
    } else {
      setTarget("__enabled__");
    }
    setMode("loaded");
    setLinesText(externalPrefill.line);
    setTestError("");
    onConsumeExternalPrefill();
  }, [externalPrefill, rules, onConsumeExternalPrefill]);

  const selectedRule = useMemo(
    () =>
      target !== "__enabled__" && target !== "__all__" && target !== "__draft__"
        ? rules.find((r) => r.name === target) ?? null
        : null,
    [rules, target]
  );

  // Real recent lines from live buffer matching the active target!
  const recentRealLines = useMemo(() => {
    const sourceLogs = logs.filter((e) => {
      if (e.stream !== "source") return false;
      if (selectedRule) {
        return e.ruleName === selectedRule.name || Boolean(e.ruleNames?.includes(selectedRule.name));
      }
      return true;
    });
    // Take latest 20 unique consecutive lines
    const tail = sourceLogs.slice(-60);
    const unique: string[] = [];
    for (let i = tail.length - 1; i >= 0 && unique.length < 20; i--) {
      const msg = tail[i].message;
      if (msg && unique[unique.length - 1] !== msg) {
        unique.push(msg);
      }
    }
    return unique.reverse();
  }, [logs, selectedRule]);

  const handleSelectTarget = (next: TesterTarget) => {
    setTarget(next);
    setTestError("");
    if (next === "__draft__") {
      setMode("yaml");
      if (!yamlText.trim()) setYamlText(SAMPLE_SSH_YAML);
    } else {
      setMode("loaded");
    }
  };

  const handleModeSwitch = (nextMode: "loaded" | "yaml") => {
    if (nextMode === "yaml") {
      const ruleForYaml = selectedRule ?? rules[0] ?? null;
      if (ruleForYaml && target !== "__draft__") {
        setYamlText(ruleForYaml.yaml);
      } else if (!yamlText.trim()) {
        setYamlText(SAMPLE_SSH_YAML);
      }
    } else if (target === "__draft__") {
      setTarget("__enabled__");
    }
    setMode(nextMode);
    setTestError("");
  };

  const executeTest = async () => {
    if (testing) return;
    const lines = linesText.replace(/\r\n/g, "\n").split("\n");
    while (lines.length > 1 && lines[lines.length - 1] === "") {
      lines.pop();
    }
    if (lines.length === 0 || (lines.length === 1 && lines[0] === "")) {
      setTestError(t.enterLineError);
      return;
    }

    const payload: RuleTestRequest =
      mode === "yaml"
        ? { mode: "yaml", yaml: yamlText, includeDisabled: true, lines }
        : target === "__enabled__"
          ? { mode: "loaded", includeDisabled: false, lines }
          : target === "__all__"
            ? { mode: "loaded", includeDisabled: true, lines }
            : { mode: "loaded", ruleName: target, includeDisabled: true, lines };

    setTesting(true);
    setTestError("");
    try {
      const res = await onRunTest(payload);
      setResult(res);
    } catch (err) {
      setTestError(err instanceof Error ? err.message : String(err));
    } finally {
      setTesting(false);
    }
  };

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    void executeTest();
  };

  const rulePolicy = (rule: ClientRuleDto) =>
    rule.actionType === "threshold"
      ? t.thresholdPolicy(
          rule.maxMatches,
          formatDuration(rule.windowSeconds, lang),
          formatDuration(rule.banDurationSeconds, lang)
        )
      : t.immediatePolicy(formatDuration(rule.banDurationSeconds, lang));

  return (
    <div className="flex h-[calc(100dvh-56px)] w-full flex-col overflow-hidden bg-background lg:flex-row">
      {/* Left Compact Clickable Rule Selector Rail */}
      <aside className="flex max-h-60 w-full shrink-0 flex-col border-b border-border bg-surface lg:max-h-none lg:w-72 lg:border-r lg:border-b-0">
        <div className="flex shrink-0 flex-col gap-1.5 border-b border-border px-3.5 py-2.5">
          <div className="flex items-center justify-between gap-2">
            <span className="whitespace-nowrap text-xs font-semibold text-foreground">{t.testerRailTitle}</span>
            <div className="flex items-center gap-1">
              <Tooltip delay={250}>
                <Tooltip.Trigger>
                  <Button
                    size="sm"
                    variant="secondary"
                    className="h-7 gap-1 px-2 text-[11px] font-medium"
                    isDisabled={reloadingRules}
                    onPress={onHotReloadRules}
                    aria-label={t.hotReloadBtn}
                  >
                    {reloadingRules ? <Spinner size="sm" /> : <RotateCcw className="size-3" />}
                    <span>{reloadingRules ? t.hotReloading : t.hotReloadBtn}</span>
                  </Button>
                </Tooltip.Trigger>
                <Tooltip.Content placement="bottom">
                  <p className="text-xs">{reloadingRules ? t.hotReloading : t.hotReloadBtn}</p>
                </Tooltip.Content>
              </Tooltip>
              <Button
                size="sm"
                variant="ghost"
                isIconOnly
                className="size-7 text-muted"
                isDisabled={rulesLoading}
                onPress={onRefreshRules}
                aria-label={t.refresh}
              >
                {rulesLoading ? <Spinner size="sm" /> : <RefreshCw className="size-3.5" />}
              </Button>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-1.5">
            <Chip size="sm" variant="soft" color="default" className="h-5 px-2 font-mono text-[11px]">
              {t.enabledOfTotal(enabledCount, totalCount)}
            </Chip>
            {activeMonitorCount > 0 && (
              <Chip size="sm" variant="soft" color="accent" className="h-5 px-2 text-[11px]">
                {t.sharedMonitorsBadge(activeMonitorCount)}
              </Chip>
            )}
          </div>
        </div>

        {reloadFeedback && (
          <div className="p-2 pb-0">
            <Alert status="success" className="text-xs">
              <Alert.Indicator />
              <Alert.Content><Alert.Description>{reloadFeedback}</Alert.Description></Alert.Content>
              <CloseButton aria-label="Dismiss" onPress={onDismissReloadFeedback} />
            </Alert>
          </div>
        )}

        {rulesError && (
          <div className="p-2">
            <Alert status="danger" className="text-xs">
              <Alert.Indicator />
              <Alert.Content><Alert.Description>{rulesError}</Alert.Description></Alert.Content>
            </Alert>
          </div>
        )}

        <div className="thin-scroll flex-1 overflow-y-auto p-2">
          {/* Scope Shortcuts */}
          <div className="flex flex-col gap-0.5 pb-2">
            {(
              [
                ["__enabled__", t.scopeAllEnabled, enabledCount],
                ["__all__", t.scopeAllLoaded, totalCount],
              ] as Array<[TesterTarget, string, number]>
            ).map(([id, label, count]) => {
              const active = target === id && mode === "loaded";
              return (
                <button
                  key={id}
                  type="button"
                  onClick={() => handleSelectTarget(id)}
                  className={`flex h-9 w-full items-center justify-between gap-2 rounded-lg px-2.5 text-left text-xs transition-colors ${
                    active ? "bg-accent/14 font-semibold text-accent" : "text-foreground/85 hover:bg-default/70"
                  }`}
                >
                  <span className="truncate">{label}</span>
                  <span className="font-mono text-[11px] text-muted">{count}</span>
                </button>
              );
            })}
          </div>

          <div className="my-1.5 border-t border-border" />

          {/* Compact Rule List — all 9 rules visible cleanly without clipping */}
          {rules.length === 0 ? (
            <p className="px-2.5 py-4 text-xs leading-relaxed text-muted">{t.noRulesLoaded}</p>
          ) : (
            <ul className="flex flex-col gap-0.5">
              {rules.map((rule) => {
                const active = target === rule.name;
                return (
                  <li key={rule.name}>
                    <button
                      type="button"
                      onClick={() => handleSelectTarget(rule.name)}
                      className={`flex w-full items-center gap-2.5 rounded-lg px-2.5 py-2 text-left transition-colors ${
                        active
                          ? "bg-accent/14 text-accent ring-1 ring-accent/25"
                          : "text-foreground hover:bg-default/70"
                      }`}
                    >
                      <span
                        className={`size-2 shrink-0 rounded-full ${
                          rule.enabled ? "bg-emerald-500" : "bg-zinc-400"
                        }`}
                      />
                      <div className="min-w-0 flex-1">
                        <div className={`truncate text-xs ${active ? "font-semibold" : "font-medium"}`}>
                          {rule.name}
                        </div>
                        <div className="truncate text-[11px] text-muted">{rulePolicy(rule)}</div>
                      </div>
                      {(rule.triggeredBans > 0 || rule.matchedLines > 0) && (
                        <span
                          className={`shrink-0 rounded px-1.5 py-0.5 font-mono text-[10px] font-semibold ${
                            rule.triggeredBans > 0
                              ? "bg-rose-500/15 text-rose-600 dark:text-rose-400"
                              : "bg-default text-muted"
                          }`}
                        >
                          {rule.triggeredBans > 0 ? t.banShort(rule.triggeredBans) : rule.matchedLines}
                        </span>
                      )}
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </div>

        <div className="border-t border-border p-2.5">
          <Button
            size="sm"
            variant={target === "__draft__" ? "primary" : "secondary"}
            fullWidth
            className="h-8 gap-1.5 text-xs font-medium"
            onPress={() => handleSelectTarget("__draft__")}
          >
            <Plus className="size-3.5" />
            <span>{t.draftNewYaml}</span>
          </Button>
        </div>
      </aside>

      {/* Right Main Workbench (Single independent scroll) */}
      <div className="thin-scroll flex-1 overflow-y-auto p-4 sm:p-5">
        <div className="mx-auto flex w-full max-w-5xl flex-col gap-4">
          {/* Active Rule Header & Mode Switch */}
          <Card className="border border-border p-4 shadow-xs">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2">
                  <h2 className="text-base font-bold tracking-tight text-foreground">
                    {selectedRule
                      ? selectedRule.name
                      : target === "__draft__"
                        ? t.draftNewYaml
                        : target === "__all__"
                          ? t.scopeAllLoaded
                          : t.scopeAllEnabled}
                  </h2>
                  {selectedRule && (
                    <Chip
                      size="sm"
                      variant="soft"
                      color={selectedRule.enabled ? "success" : "default"}
                      className="h-5 text-[11px] font-semibold"
                    >
                      {selectedRule.enabled ? t.enabledBadge : t.disabledBadge}
                    </Chip>
                  )}
                  {selectedRule && (
                    <span className="font-mono text-xs text-muted">
                      {t.matchedBanShort(selectedRule.matchedLines, selectedRule.triggeredBans)}
                    </span>
                  )}
                </div>
                <p className="mt-1 truncate font-mono text-xs text-muted">
                  {selectedRule
                    ? `${selectedRule.sourceType}: ${selectedRule.sourceTarget}  ·  ${rulePolicy(selectedRule)}`
                    : target === "__draft__"
                      ? t.draftYamlDesc
                      : target === "__all__"
                        ? t.allLoadedDesc
                        : t.allEnabledDesc}
                </p>
              </div>

              <Tabs
                selectedKey={mode}
                onSelectionChange={(k) => handleModeSwitch(String(k) as "loaded" | "yaml")}
                variant="primary"
              >
                <Tabs.ListContainer>
                  <Tabs.List aria-label="Rule tester mode" className="h-9 w-auto p-1">
                    <Tabs.Tab id="loaded" className="h-7 w-auto shrink-0 whitespace-nowrap px-3 text-xs font-medium">
                      <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
                        <FlaskConical className="size-3.5" />
                        <span>{t.modeLoaded}</span>
                      </span>
                      <Tabs.Indicator />
                    </Tabs.Tab>
                    <Tabs.Tab id="yaml" className="h-7 w-auto shrink-0 whitespace-nowrap px-3 text-xs font-medium">
                      <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
                        <FileCode2 className="size-3.5" />
                        <span>{t.modeYaml}</span>
                      </span>
                      <Tabs.Indicator />
                    </Tabs.Tab>
                  </Tabs.List>
                </Tabs.ListContainer>
              </Tabs>
            </div>
          </Card>

          {/* Dry-Run Input Form Card */}
          <Card className="border border-border p-4 shadow-xs">
            <form onSubmit={handleSubmit} className="flex flex-col gap-4">
              {mode === "yaml" && (
                <div className="flex flex-col gap-2">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <label htmlFor="tester-yaml" className="text-xs font-semibold text-foreground">
                      {t.yamlEditorLabel}
                    </label>
                    <div className="flex items-center gap-1.5">
                      <Button
                        size="sm"
                        variant="tertiary"
                        className="h-7 px-2.5 text-xs"
                        onPress={() => setYamlText(SAMPLE_SSH_YAML)}
                      >
                        {t.sshTemplate}
                      </Button>
                      <Button
                        size="sm"
                        variant="tertiary"
                        className="h-7 px-2.5 text-xs"
                        onPress={() => setYamlText(SAMPLE_JSON_YAML)}
                      >
                        {t.jsonTemplate}
                      </Button>
                    </div>
                  </div>
                  <TextArea
                    id="tester-yaml"
                    value={yamlText}
                    onChange={(e) => setYamlText(e.target.value)}
                    onKeyDown={(e) => {
                      if ((e.ctrlKey || e.metaKey) && e.key === "Enter") {
                        e.preventDefault();
                        void executeTest();
                      }
                    }}
                    rows={11}
                    spellCheck={false}
                    className="w-full border border-border bg-background/60 font-mono text-xs leading-relaxed"
                  />
                </div>
              )}

              <div className="flex flex-col gap-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex flex-wrap items-center gap-2">
                    <label htmlFor="tester-lines" className="text-xs font-semibold text-foreground">
                      {t.sampleLinesLabel}
                    </label>
                    <span className="text-[11px] text-muted">{t.dryRunNote}</span>
                  </div>

                  <div className="flex flex-wrap items-center gap-1.5">
                    <Button
                      size="sm"
                      variant="secondary"
                      className="h-7 gap-1.5 px-2.5 text-xs font-medium"
                      isDisabled={recentRealLines.length === 0}
                      onPress={() => setLinesText(recentRealLines.join("\n"))}
                    >
                      <History className="size-3.5" />
                      <span>
                        {recentRealLines.length > 0 ? t.loadRealLogs(recentRealLines.length) : t.noRealLogsYet}
                      </span>
                    </Button>
                    <Button
                      size="sm"
                      variant="tertiary"
                      className="h-7 gap-1 px-2.5 text-xs"
                      onPress={() => setLinesText(SAMPLE_SSH_LINES)}
                    >
                      <Sparkles className="size-3" />
                      <span>{t.sampleSsh}</span>
                    </Button>
                    <Button
                      size="sm"
                      variant="tertiary"
                      className="h-7 px-2.5 text-xs"
                      onPress={() => setLinesText(SAMPLE_JSON_LINE)}
                    >
                      {t.sampleJson}
                    </Button>
                    <Button
                      size="sm"
                      variant="ghost"
                      isIconOnly
                      className="size-7 text-muted"
                      onPress={() => setLinesText("")}
                      aria-label={t.clearBtn}
                    >
                      <Trash2 className="size-3.5" />
                    </Button>
                  </div>
                </div>

                <TextArea
                  id="tester-lines"
                  value={linesText}
                  onChange={(e) => setLinesText(e.target.value)}
                  onKeyDown={(e) => {
                    if ((e.ctrlKey || e.metaKey) && e.key === "Enter") {
                      e.preventDefault();
                      void executeTest();
                    }
                  }}
                  rows={6}
                  spellCheck={false}
                  placeholder={SAMPLE_SSH_LINES.split("\n")[0]}
                  className="w-full border border-border bg-background/60 font-mono text-xs leading-relaxed"
                />
              </div>

              {testError && (
                <Alert status="danger" className="text-xs">
                  <Alert.Indicator />
                  <Alert.Content><Alert.Description>{testError}</Alert.Description></Alert.Content>
                </Alert>
              )}

              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="text-xs text-muted">{t.linesHint}</span>
                <Button
                  type="submit"
                  variant="primary"
                  size="sm"
                  isPending={testing}
                  isDisabled={testing}
                  className="h-9 gap-1.5 px-4 text-xs font-semibold"
                >
                  {!testing && <Play className="size-3.5" />}
                  <span>{testing ? t.testing : t.runTest}</span>
                </Button>
              </div>
            </form>
          </Card>

          {/* Simulation Output */}
          {result && (
            <Card className="border border-border p-4 shadow-xs">
              <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <h3 className="text-sm font-bold text-foreground">{t.resultsHeading}</h3>
                  <Chip
                    size="sm"
                    variant="soft"
                    color={
                      !result.valid || result.triggeredBans.length > 0
                        ? "danger"
                        : result.matchedLineCount > 0
                          ? "accent"
                          : "default"
                    }
                    className="h-6 text-xs font-semibold"
                  >
                    {!result.valid
                      ? t.statusInvalidRule
                      : result.triggeredBans.length > 0
                        ? t.statusBansTriggered(result.triggeredBans.length)
                        : result.matchedLineCount > 0
                          ? t.statusMatchedBelow
                          : t.statusNoMatch}
                  </Chip>
                </div>

                {result.valid && (
                  <div className="flex flex-wrap items-center gap-4 text-xs text-muted">
                    <span>
                      {t.resLines} <strong className="font-mono text-foreground">{result.totalLines}</strong>
                    </span>
                    <span>
                      {t.resMatched} <strong className="font-mono text-foreground">{result.matchedLineCount}</strong>
                    </span>
                    <span>
                      {t.resIps} <strong className="font-mono text-foreground">{result.uniqueMatchedIps.length}</strong>
                    </span>
                    <span>
                      {t.resBans}{" "}
                      <strong
                        className={`font-mono ${
                          result.triggeredBans.length > 0 ? "text-rose-600 dark:text-rose-400" : "text-foreground"
                        }`}
                      >
                        {result.triggeredBans.length}
                      </strong>
                    </span>
                  </div>
                )}
              </div>

              {result.errors.length > 0 && (
                <Alert status="danger" className="mb-3 text-xs">
                  <Alert.Indicator />
                  <Alert.Content>
                    <ul className="list-disc pl-4">
                      {result.errors.map((err, i) => (
                        <li key={i}>{err}</li>
                      ))}
                    </ul>
                  </Alert.Content>
                </Alert>
              )}

              {result.warnings.length > 0 && (
                <Alert status="warning" className="mb-3 text-xs">
                  <Alert.Indicator />
                  <Alert.Content>
                    <ul className="list-disc pl-4">
                      {result.warnings.map((warn, i) => (
                        <li key={i}>{warn}</li>
                      ))}
                    </ul>
                  </Alert.Content>
                </Alert>
              )}

              {result.valid && result.triggeredBans.length > 0 && (
                <div className="mb-5 flex flex-col gap-2">
                  <h4 className="text-xs font-semibold text-foreground">{t.triggeredBansTitle}</h4>
                  <div className="overflow-hidden rounded-xl border border-border">
                    <Table>
                      <Table.ScrollContainer>
                        <Table.Content aria-label={t.triggeredBansTitle}>
                          <Table.Header>
                            <Table.Column isRowHeader>{t.colIp}</Table.Column>
                            <Table.Column>{t.drawerRule}</Table.Column>
                            <Table.Column>{t.colDuration}</Table.Column>
                            <Table.Column>{t.colReason}</Table.Column>
                            <Table.Column className="text-right">{t.colTriggerLine}</Table.Column>
                          </Table.Header>
                          <Table.Body>
                            {result.triggeredBans.map((ban, idx) => (
                              <Table.Row key={`${ban.ip}-${ban.ruleName}-${idx}`} id={`sim-${idx}`}>
                                <Table.Cell className="align-middle font-mono text-xs font-semibold text-rose-600 dark:text-rose-400">
                                  {ban.ip}
                                </Table.Cell>
                                <Table.Cell className="align-middle">
                                  <div className="flex flex-col">
                                    <span className="font-mono text-xs">{ban.ruleName}</span>
                                    {!ban.wouldTriggerInLive && (
                                      <span className="text-[11px] text-amber-600 dark:text-amber-400">
                                        {t.disabledDryRunNote}
                                      </span>
                                    )}
                                  </div>
                                </Table.Cell>
                                <Table.Cell className="align-middle text-xs">
                                  {formatDuration(ban.durationSeconds, lang)}
                                </Table.Cell>
                                <Table.Cell className="align-middle text-xs text-muted">{ban.reason}</Table.Cell>
                                <Table.Cell className="text-right align-middle font-mono text-xs">
                                  {t.lineNum(ban.triggerLineNumber)}
                                </Table.Cell>
                              </Table.Row>
                            ))}
                          </Table.Body>
                        </Table.Content>
                      </Table.ScrollContainer>
                    </Table>
                  </div>
                </div>
              )}

              {result.valid && (
                <div className="flex flex-col gap-2">
                  <h4 className="text-xs font-semibold text-foreground">{t.lineEvalTitle}</h4>
                  <div className="overflow-hidden rounded-xl border border-border">
                    <Table>
                      <Table.ScrollContainer>
                        <Table.Content aria-label={t.lineEvalTitle} className="min-w-[680px]">
                          <Table.Header>
                            <Table.Column isRowHeader className="w-12">#</Table.Column>
                            <Table.Column>{t.colLogLine}</Table.Column>
                            <Table.Column className="w-28">{t.colOutcome}</Table.Column>
                            <Table.Column>{t.colDetails}</Table.Column>
                          </Table.Header>
                          <Table.Body>
                            {result.lineResults.map((line) => {
                              const anyBan = line.matches.some((m) => m.banTriggered);
                              const anyWarn = line.matches.some((m) => Boolean(m.warning));
                              const anyRejected = line.matches.some((m) => m.rejectedCaptures.length > 0);
                              const outcomeColor: "danger" | "accent" | "warning" | "default" = anyBan
                                ? "danger"
                                : line.matched
                                  ? "accent"
                                  : anyWarn || anyRejected
                                    ? "warning"
                                    : "default";
                              const outcomeLabel = anyBan
                                ? t.outcomeBan
                                : line.matched
                                  ? t.outcomeMatched
                                  : anyWarn
                                    ? t.outcomeWarning
                                    : anyRejected
                                      ? t.outcomeInvalidIp
                                      : t.outcomeNoMatch;

                              return (
                                <Table.Row key={line.lineNumber} id={`line-${line.lineNumber}`}>
                                  <Table.Cell className="align-middle font-mono text-xs text-muted">
                                    {line.lineNumber}
                                  </Table.Cell>
                                  <Table.Cell className="align-middle break-all font-mono text-xs text-foreground">
                                    {line.text || t.emptyLinePlaceholder}
                                  </Table.Cell>
                                  <Table.Cell className="align-middle">
                                    <Chip size="sm" variant="soft" color={outcomeColor} className="h-6 text-xs font-semibold">
                                      {outcomeLabel}
                                    </Chip>
                                  </Table.Cell>
                                  <Table.Cell className="align-middle">
                                    {line.matches.length === 0 ? (
                                      <span className="text-xs text-muted">—</span>
                                    ) : (
                                      <div className="flex flex-col gap-1.5">
                                        {line.matches.map((m, idx) => (
                                          <div key={`${m.ruleName}-${idx}`} className="flex flex-col gap-1">
                                            <div className="flex flex-wrap items-center gap-1.5 text-xs">
                                              <span className="font-mono font-semibold text-foreground">{m.ruleName}</span>
                                              {m.matchedExpressions.length > 0 && (
                                                <span className="text-[11px] text-muted">
                                                  {t.exprNum(m.matchedExpressions)}
                                                </span>
                                              )}
                                            </div>
                                            <div className="flex flex-wrap gap-1">
                                              {m.thresholdProgress.length > 0
                                                ? m.thresholdProgress.map((p) => (
                                                    <Chip
                                                      key={p.ip}
                                                      size="sm"
                                                      variant="soft"
                                                      color={p.triggered ? "danger" : "accent"}
                                                      className="h-5 font-mono text-[11px]"
                                                    >
                                                      {p.ip} ({p.count}/{p.maxMatches}
                                                      {p.triggered ? ` ${t.badgeBan}` : ""})
                                                    </Chip>
                                                  ))
                                                : m.matchedIps.map((ip) => (
                                                    <Chip
                                                      key={ip}
                                                      size="sm"
                                                      variant="soft"
                                                      color={m.banTriggered ? "danger" : "accent"}
                                                      className="h-5 font-mono text-[11px]"
                                                    >
                                                      {ip}
                                                      {m.banTriggered ? ` (${t.badgeBan})` : ""}
                                                    </Chip>
                                                  ))}
                                              {m.rejectedCaptures.map((bad, bi) => (
                                                <Chip
                                                  key={bi}
                                                  size="sm"
                                                  variant="soft"
                                                  color="warning"
                                                  className="h-5 font-mono text-[11px]"
                                                >
                                                  {t.nonIpCapture(bad)}
                                                </Chip>
                                              ))}
                                            </div>
                                            {m.warning && (
                                              <span className="text-[11px] text-amber-600 dark:text-amber-400">
                                                {m.warning}
                                              </span>
                                            )}
                                          </div>
                                        ))}
                                      </div>
                                    )}
                                  </Table.Cell>
                                </Table.Row>
                              );
                            })}
                          </Table.Body>
                        </Table.Content>
                      </Table.ScrollContainer>
                    </Table>
                  </div>
                </div>
              )}
            </Card>
          )}
        </div>
      </div>
    </div>
  );
}
