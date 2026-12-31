import { useCallback, useEffect, useRef, useState } from "react";
import { BannedClientsView } from "./components/BannedClientsView";
import { LiveLogsView } from "./components/LiveLogsView";
import { LoginView } from "./components/LoginView";
import { RuleTesterView } from "./components/RuleTesterView";
import { TopBar } from "./components/TopBar";
import {
  AuthError,
  fetchBans,
  fetchRules,
  fetchStatus,
  postReloadRules,
  postRuleTest,
  postSyncBans,
  startLogStream,
} from "./lib/api";
import { formatClock24, getDict, type Lang } from "./lib/i18n";
import {
  applyTheme,
  loadLang,
  loadLogPrefs,
  loadTheme,
  type LogDisplayPrefs,
  saveLang,
  saveLogPrefs,
  saveTheme,
  type ThemeMode,
} from "./lib/prefs";
import type {
  ClientBanListResponse,
  ClientConnectionSnapshot,
  ClientLogEntry,
  ClientRuleDto,
  RuleTestRequest,
  StreamHealth,
  TabKey,
} from "./types/api";

const MAX_LOG_BUFFER = 3000;

export function App() {
  const [lang, setLang] = useState<Lang>(loadLang);
  const [theme, setTheme] = useState<ThemeMode>(loadTheme);
  const [logPrefs, setLogPrefs] = useState<LogDisplayPrefs>(loadLogPrefs);

  const [token, setToken] = useState("");
  const [loginLoading, setLoginLoading] = useState(false);
  const [loginError, setLoginError] = useState("");
  const [activeTab, setActiveTab] = useState<TabKey>("bans");

  // Status & connection
  const [connection, setConnection] = useState<ClientConnectionSnapshot | null>(null);
  const [enabledRules, setEnabledRules] = useState(0);
  const [totalRules, setTotalRules] = useState(0);
  const [bansBadgeCount, setBansBadgeCount] = useState(0);

  // Bans view state
  const [bansData, setBansData] = useState<ClientBanListResponse | null>(null);
  const [bansLoading, setBansLoading] = useState(false);
  const [syncingBans, setSyncingBans] = useState(false);
  const [syncFeedback, setSyncFeedback] = useState("");
  const [bansError, setBansError] = useState("");
  const [bansUpdatedAt, setBansUpdatedAt] = useState("");
  const [bansPage, setBansPage] = useState(1);
  const [bansSearch, setBansSearch] = useState("");
  const [bansStatus, setBansStatus] = useState("all");
  const [bansRule, setBansRule] = useState("");

  // Rules view state
  const [rules, setRules] = useState<ClientRuleDto[]>([]);
  const [activeMonitorCount, setActiveMonitorCount] = useState(0);
  const [rulesLoading, setRulesLoading] = useState(false);
  const [reloadingRules, setReloadingRules] = useState(false);
  const [reloadFeedback, setReloadFeedback] = useState("");
  const [rulesError, setRulesError] = useState("");

  // Live logs state
  const [logs, setLogs] = useState<ClientLogEntry[]>([]);
  const [logsPaused, setLogsPaused] = useState(false);
  const [pausedCount, setPausedCount] = useState(0);
  const [streamHealth, setStreamHealth] = useState<StreamHealth>("disconnected");
  const [streamError, setStreamError] = useState("");

  // Cross-tab actions
  const [jumpLogsSearch, setJumpLogsSearch] = useState("");
  const [jumpTesterPrefill, setJumpTesterPrefill] = useState<{ ruleName?: string | null; line: string } | null>(null);

  const tokenRef = useRef(token);
  tokenRef.current = token;
  const langRef = useRef(lang);
  langRef.current = lang;
  const pausedRef = useRef(logsPaused);
  pausedRef.current = logsPaused;
  const pausedQueueRef = useRef<ClientLogEntry[]>([]);
  const lastLogIdRef = useRef(0);
  const banRefreshTimerRef = useRef<number | null>(null);

  useEffect(() => {
    applyTheme(theme);
    saveTheme(theme);
  }, [theme]);

  useEffect(() => {
    saveLang(lang);
    document.documentElement.lang = lang === "zh" ? "zh-CN" : "en";
    document.title = getDict(lang).appTitle;
  }, [lang]);

  const handleLock = useCallback((message = "") => {
    tokenRef.current = "";
    setToken("");
    setLoginError(message);
    setActiveTab("bans");
    setConnection(null);
    setBansData(null);
    setSyncFeedback("");
    setRules([]);
    setLogs([]);
    setLogsPaused(false);
    setPausedCount(0);
    pausedQueueRef.current = [];
    lastLogIdRef.current = 0;
    setStreamHealth("disconnected");
    setStreamError("");
    if (banRefreshTimerRef.current !== null) {
      window.clearTimeout(banRefreshTimerRef.current);
      banRefreshTimerRef.current = null;
    }
  }, []);

  const handleUnauthorized = useCallback(() => {
    handleLock(getDict(langRef.current).tokenRejected);
  }, [handleLock]);

  // Clear memory token on pagehide
  useEffect(() => {
    const onHide = () => handleLock();
    window.addEventListener("pagehide", onHide);
    return () => window.removeEventListener("pagehide", onHide);
  }, [handleLock]);

  const loadBansData = useCallback(
    async (
      authToken: string,
      opts: { page: number; search: string; status: string; rule: string }
    ) => {
      setBansLoading(true);
      setBansError("");
      try {
        const res = await fetchBans(
          authToken,
          langRef.current,
          { ...opts, pageSize: 25 },
          handleUnauthorized
        );
        if (tokenRef.current && tokenRef.current !== authToken) return false;
        setBansData(res);
        setConnection(res.connection);
        setBansBadgeCount(res.activeCount + res.pendingCount);
        setBansUpdatedAt(formatClock24(Date.now()));
        return true;
      } catch (err) {
        if (err instanceof AuthError) return false;
        setBansError(err instanceof Error ? err.message : String(err));
        return false;
      } finally {
        setBansLoading(false);
      }
    },
    [handleUnauthorized]
  );

  const loadRulesData = useCallback(
    async (authToken: string) => {
      setRulesLoading(true);
      setRulesError("");
      try {
        const res = await fetchRules(authToken, langRef.current, handleUnauthorized);
        if (tokenRef.current !== authToken) return;
        setRules(res.items);
        setEnabledRules(res.enabledCount);
        setTotalRules(res.totalCount);
        setActiveMonitorCount(res.activeMonitorCount ?? 0);
      } catch (err) {
        if (!(err instanceof AuthError)) {
          setRulesError(err instanceof Error ? err.message : String(err));
        }
      } finally {
        setRulesLoading(false);
      }
    },
    [handleUnauthorized]
  );

  const loadStatusData = useCallback(
    async (authToken: string) => {
      try {
        const res = await fetchStatus(authToken, langRef.current, handleUnauthorized);
        if (tokenRef.current !== authToken) return;
        setConnection(res.connection);
        setEnabledRules(res.enabledRules);
        setTotalRules(res.totalRules);
        setBansBadgeCount(res.activeBans + res.pendingBans);
      } catch {
        // transient poll error ignored
      }
    },
    [handleUnauthorized]
  );

  const handleUnlock = async (submittedToken: string) => {
    setLoginLoading(true);
    setLoginError("");
    try {
      const res = await fetchBans(
        submittedToken,
        langRef.current,
        { page: 1, pageSize: 25, search: "", status: "all", rule: "" }
      );
      tokenRef.current = submittedToken;
      setToken(submittedToken);
      setBansData(res);
      setConnection(res.connection);
      setBansBadgeCount(res.activeCount + res.pendingCount);
      setBansUpdatedAt(formatClock24(Date.now()));
      setBansPage(1);
      setBansSearch("");
      setBansStatus("all");
      setBansRule("");
      setActiveTab("bans");
    } catch (err) {
      setLoginError(err instanceof Error ? err.message : String(err));
    } finally {
      setLoginLoading(false);
    }
  };

  // Fetch rules, poll status, and open SSE log stream while authenticated
  useEffect(() => {
    if (!token) return;
    void loadRulesData(token);
    void loadStatusData(token);

    const statusTimer = window.setInterval(() => {
      void loadStatusData(token);
    }, 10_000);

    const stopStream = startLogStream(
      token,
      () => lastLogIdRef.current,
      {
        onStatus: (status, errMsg) => {
          setStreamHealth(pausedRef.current && status === "live" ? "paused" : status);
          setStreamError(errMsg || "");
        },
        onLog: (entry) => {
          if (entry.id > lastLogIdRef.current) {
            lastLogIdRef.current = entry.id;
          }
          if (entry.banTriggered || (entry.stream === "client" && entry.message.startsWith("Ban "))) {
            if (banRefreshTimerRef.current === null) {
              banRefreshTimerRef.current = window.setTimeout(() => {
                banRefreshTimerRef.current = null;
                if (tokenRef.current) {
                  void loadStatusData(tokenRef.current);
                  setBansPage((p) => {
                    void loadBansData(tokenRef.current, {
                      page: p,
                      search: bansSearch,
                      status: bansStatus,
                      rule: bansRule,
                    });
                    return p;
                  });
                }
              }, 700);
            }
          }
          if (pausedRef.current) {
            pausedQueueRef.current.push(entry);
            if (pausedQueueRef.current.length > MAX_LOG_BUFFER) {
              pausedQueueRef.current.shift();
            }
            setPausedCount(pausedQueueRef.current.length);
            return;
          }
          setLogs((prev) => {
            const next = [...prev, entry];
            return next.length > MAX_LOG_BUFFER ? next.slice(next.length - MAX_LOG_BUFFER) : next;
          });
        },
        onReady: () => {},
        onUnauthorized: handleUnauthorized,
      }
    );

    return () => {
      window.clearInterval(statusTimer);
      stopStream();
    };
  }, [token, loadRulesData, loadStatusData, handleUnauthorized]);

  // Reload bans whenever filters or page change (debounced for search)
  useEffect(() => {
    if (!token) return;
    const timer = window.setTimeout(() => {
      void loadBansData(token, {
        page: bansPage,
        search: bansSearch.trim(),
        status: bansStatus,
        rule: bansRule,
      });
    }, 180);
    return () => window.clearTimeout(timer);
  }, [token, bansPage, bansSearch, bansStatus, bansRule, loadBansData]);

  // Refresh rules when switching to tester tab
  useEffect(() => {
    if (token && activeTab === "tester") {
      void loadRulesData(token);
    }
  }, [token, activeTab, loadRulesData]);

  const handleTogglePause = () => {
    setLogsPaused((wasPaused) => {
      const nextPaused = !wasPaused;
      if (!nextPaused) {
        const queued = pausedQueueRef.current;
        pausedQueueRef.current = [];
        setPausedCount(0);
        if (queued.length > 0) {
          setLogs((prev) => {
            const merged = [...prev, ...queued];
            return merged.length > MAX_LOG_BUFFER ? merged.slice(merged.length - MAX_LOG_BUFFER) : merged;
          });
        }
        setStreamHealth("live");
      } else {
        setStreamHealth("paused");
      }
      return nextPaused;
    });
  };

  const handleClearLogs = () => {
    setLogs([]);
    pausedQueueRef.current = [];
    setPausedCount(0);
  };

  const handleLogPrefsChange = (next: LogDisplayPrefs) => {
    setLogPrefs(next);
    saveLogPrefs(next);
  };

  const handleRunRuleTest = (payload: RuleTestRequest) =>
    postRuleTest(tokenRef.current, langRef.current, payload, handleUnauthorized);

  const handleSyncBans = async (includeAllNodes: boolean) => {
    if (!tokenRef.current || syncingBans) return;
    setSyncingBans(true);
    setBansError("");
    setSyncFeedback("");
    try {
      const res = await postSyncBans(tokenRef.current, langRef.current, includeAllNodes, handleUnauthorized);
      if (res.success) {
        setSyncFeedback(
          getDict(langRef.current).syncSuccess(
            res.serverTotalCount,
            res.importedCount,
            res.updatedCount,
            res.reconciledRemovedCount
          )
        );
        await loadBansData(tokenRef.current, {
          page: 1,
          search: bansSearch,
          status: bansStatus,
          rule: bansRule,
        });
        setBansPage(1);
        await loadStatusData(tokenRef.current);
      } else {
        setBansError(res.error || getDict(langRef.current).syncUnsupported);
      }
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setBansError(err instanceof Error ? err.message : String(err));
      }
    } finally {
      setSyncingBans(false);
    }
  };

  const handleHotReloadRules = async () => {
    if (!tokenRef.current || reloadingRules) return;
    setReloadingRules(true);
    setRulesError("");
    setReloadFeedback("");
    try {
      const res = await postReloadRules(tokenRef.current, langRef.current, handleUnauthorized);
      if (res.success) {
        setReloadFeedback(
          getDict(langRef.current).hotReloadSuccess(res.enabledCount, res.totalCount, res.monitorCount)
        );
        await loadRulesData(tokenRef.current);
        await loadStatusData(tokenRef.current);
      } else {
        setRulesError(res.error || "Hot reload failed.");
      }
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setRulesError(err instanceof Error ? err.message : String(err));
      }
    } finally {
      setReloadingRules(false);
    }
  };

  return (
    <div className="flex min-h-dvh flex-col bg-background text-foreground">
      <TopBar
        authenticated={Boolean(token)}
        activeTab={activeTab}
        onSelectTab={setActiveTab}
        bansBadgeCount={bansBadgeCount}
        rulesBadgeCount={totalRules}
        streamHealth={streamHealth}
        connection={connection}
        lang={lang}
        onToggleLang={() => setLang((cur) => (cur === "zh" ? "en" : "zh"))}
        theme={theme}
        onToggleTheme={() => setTheme((cur) => (cur === "dark" ? "light" : "dark"))}
        onLock={() => handleLock()}
      />

      <main className="flex-1">
        {!token ? (
          <LoginView lang={lang} error={loginError} loading={loginLoading} onUnlock={handleUnlock} />
        ) : activeTab === "bans" ? (
          <BannedClientsView
            lang={lang}
            data={bansData}
            enabledRules={enabledRules}
            totalRules={totalRules}
            loading={bansLoading}
            syncing={syncingBans}
            canSync={Boolean(connection?.connected && connection?.supportsBanSync)}
            syncFeedback={syncFeedback}
            error={bansError}
            updatedAt={bansUpdatedAt}
            search={bansSearch}
            statusFilter={bansStatus}
            ruleFilter={bansRule}
            onSearchChange={(val) => {
              setBansSearch(val);
              setBansPage(1);
            }}
            onStatusFilterChange={(val) => {
              setBansStatus(val);
              setBansPage(1);
            }}
            onRuleFilterChange={(val) => {
              setBansRule(val);
              setBansPage(1);
            }}
            onClearFilters={() => {
              setBansSearch("");
              setBansStatus("all");
              setBansRule("");
              setBansPage(1);
            }}
            onPageChange={setBansPage}
            onRefresh={() => {
              setSyncFeedback("");
              void loadStatusData(token);
              void loadBansData(token, {
                page: bansPage,
                search: bansSearch.trim(),
                status: bansStatus,
                rule: bansRule,
              });
            }}
            onSyncServer={(includeAllNodes) => {
              void handleSyncBans(includeAllNodes);
            }}
            onViewIpLogs={(ip) => {
              setJumpLogsSearch(ip);
              setActiveTab("logs");
            }}
          />
        ) : activeTab === "logs" ? (
          <LiveLogsView
            lang={lang}
            theme={theme}
            logs={logs}
            rules={rules}
            paused={logsPaused}
            pausedCount={pausedCount}
            streamHealth={streamHealth}
            streamError={streamError}
            prefs={logPrefs}
            externalSearch={jumpLogsSearch}
            onConsumeExternalSearch={() => setJumpLogsSearch("")}
            onPrefsChange={handleLogPrefsChange}
            onTogglePause={handleTogglePause}
            onClearLogs={handleClearLogs}
            onSendToTester={(entry) => {
              setJumpTesterPrefill({ ruleName: entry.ruleName, line: entry.message });
              setActiveTab("tester");
            }}
          />
        ) : (
          <RuleTesterView
            lang={lang}
            rules={rules}
            enabledCount={enabledRules}
            totalCount={totalRules}
            activeMonitorCount={activeMonitorCount}
            rulesLoading={rulesLoading}
            reloadingRules={reloadingRules}
            reloadFeedback={reloadFeedback}
            rulesError={rulesError}
            logs={logs}
            externalPrefill={jumpTesterPrefill}
            onConsumeExternalPrefill={() => setJumpTesterPrefill(null)}
            onDismissReloadFeedback={() => setReloadFeedback("")}
            onRefreshRules={() => void loadRulesData(token)}
            onHotReloadRules={() => void handleHotReloadRules()}
            onRunTest={handleRunRuleTest}
          />
        )}
      </main>
    </div>
  );
}
