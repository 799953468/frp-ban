import { useCallback, useEffect, useRef, useState } from "react";
import { AddBanModal } from "./components/AddBanModal";
import { BanManagementView } from "./components/BanManagementView";
import { BatchRemoveDialog } from "./components/BatchRemoveDialog";
import { LoginView } from "./components/LoginView";
import { RemoveBanDialog } from "./components/RemoveBanDialog";
import { TopBar } from "./components/TopBar";
import {
  AuthError,
  batchRemoveServerBans,
  createServerBan,
  fetchConnectedNodes,
  fetchServerBans,
  removeServerBan,
} from "./lib/api";
import { formatClock24, getDict, type Lang } from "./lib/i18n";
import {
  applyTheme,
  loadLang,
  loadTheme,
  saveLang,
  saveTheme,
  type ThemeMode,
} from "./lib/prefs";
import type {
  BanEntry,
  BanKindFilter,
  BanListResponse,
  ConnectedNodeSnapshot,
  CreateBanRequest,
} from "./types/api";

export function App() {
  const [lang, setLang] = useState<Lang>(loadLang);
  const [theme, setTheme] = useState<ThemeMode>(loadTheme);

  const [token, setToken] = useState("");
  const [loginLoading, setLoginLoading] = useState(false);
  const [loginError, setLoginError] = useState("");

  const [data, setData] = useState<BanListResponse | null>(null);
  const [connectedNodes, setConnectedNodes] = useState<ConnectedNodeSnapshot[]>([]);
  const [loading, setLoading] = useState(false);
  const [listError, setListError] = useState("");
  const [feedback, setFeedback] = useState("");
  const [updatedAt, setUpdatedAt] = useState("");

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [search, setSearch] = useState("");
  const [kind, setKind] = useState<BanKindFilter>("all");
  const [nodeFilter, setNodeFilter] = useState("");

  // Multi-select state for batch unban
  const [selectedIps, setSelectedIps] = useState<Set<string>>(() => new Set());
  const [batchOpen, setBatchOpen] = useState(false);
  const [batchRemoving, setBatchRemoving] = useState(false);
  const [batchError, setBatchError] = useState("");

  // Single add / remove modals
  const [addOpen, setAddOpen] = useState(false);
  const [addSubmitting, setAddSubmitting] = useState(false);
  const [addError, setAddError] = useState("");

  const [removeTarget, setRemoveTarget] = useState<BanEntry | null>(null);
  const [removing, setRemoving] = useState(false);
  const [removeError, setRemoveError] = useState("");

  const tokenRef = useRef(token);
  tokenRef.current = token;
  const langRef = useRef(lang);
  langRef.current = lang;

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
    setData(null);
    setConnectedNodes([]);
    setListError("");
    setFeedback("");
    setUpdatedAt("");
    setAddOpen(false);
    setAddError("");
    setRemoveTarget(null);
    setRemoveError("");
    setSelectedIps(new Set());
    setBatchOpen(false);
    setBatchError("");
    setPage(1);
    setSearch("");
    setKind("all");
    setNodeFilter("");
  }, []);

  const handleUnauthorized = useCallback(() => {
    handleLock(getDict(langRef.current).tokenRejected);
  }, [handleLock]);

  useEffect(() => {
    const onHide = () => handleLock();
    window.addEventListener("pagehide", onHide);
    return () => window.removeEventListener("pagehide", onHide);
  }, [handleLock]);

  const loadNodes = useCallback(
    async (authToken: string) => {
      try {
        const res = await fetchConnectedNodes(authToken, langRef.current, handleUnauthorized);
        if (tokenRef.current === authToken) {
          setConnectedNodes(res.items);
        }
      } catch {
        // transient node poll error ignored
      }
    },
    [handleUnauthorized]
  );

  const loadBans = useCallback(
    async (
      authToken: string,
      opts: { page: number; pageSize: number; search: string; kind: BanKindFilter; node: string }
    ) => {
      setLoading(true);
      setListError("");
      try {
        const res = await fetchServerBans(authToken, langRef.current, opts, handleUnauthorized);
        if (tokenRef.current && tokenRef.current !== authToken) return false;
        setData(res);
        setPage(res.page);
        setUpdatedAt(formatClock24(Date.now()));
        return true;
      } catch (err) {
        if (err instanceof AuthError) return false;
        setListError(err instanceof Error ? err.message : String(err));
        return false;
      } finally {
        setLoading(false);
      }
    },
    [handleUnauthorized]
  );

  const handleUnlock = async (submittedToken: string) => {
    setLoginLoading(true);
    setLoginError("");
    try {
      const res = await fetchServerBans(submittedToken, langRef.current, {
        page: 1,
        pageSize,
        search: "",
        kind: "all",
        node: "",
      });
      tokenRef.current = submittedToken;
      setToken(submittedToken);
      setData(res);
      setPage(res.page);
      setSearch("");
      setKind("all");
      setNodeFilter("");
      setSelectedIps(new Set());
      setUpdatedAt(formatClock24(Date.now()));
      void loadNodes(submittedToken);
    } catch (err) {
      setLoginError(err instanceof Error ? err.message : String(err));
    } finally {
      setLoginLoading(false);
    }
  };

  useEffect(() => {
    if (!token) return;
    void loadNodes(token);
    const timer = window.setInterval(() => void loadNodes(token), 15_000);
    return () => window.clearInterval(timer);
  }, [token, loadNodes]);

  useEffect(() => {
    if (!token) return;
    const timer = window.setTimeout(() => {
      void loadBans(token, { page, pageSize, search: search.trim(), kind, node: nodeFilter });
    }, 180);
    return () => window.clearTimeout(timer);
  }, [token, page, pageSize, search, kind, nodeFilter, loadBans]);

  const handleCreateBan = async (payload: CreateBanRequest): Promise<boolean> => {
    setAddSubmitting(true);
    setAddError("");
    try {
      await createServerBan(tokenRef.current, langRef.current, payload, handleUnauthorized);
      setFeedback(getDict(langRef.current).banAddedToast(payload.ip));
      setPage(1);
      await loadBans(tokenRef.current, { page: 1, pageSize, search: search.trim(), kind, node: nodeFilter });
      return true;
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setAddError(err instanceof Error ? err.message : String(err));
      }
      return false;
    } finally {
      setAddSubmitting(false);
    }
  };

  const handleConfirmRemove = async (ip: string) => {
    setRemoving(true);
    setRemoveError("");
    try {
      await removeServerBan(tokenRef.current, langRef.current, ip, handleUnauthorized);
      setRemoveTarget(null);
      setSelectedIps((prev) => {
        if (!prev.has(ip)) return prev;
        const next = new Set(prev);
        next.delete(ip);
        return next;
      });
      setFeedback(getDict(langRef.current).banRemovedToast(ip));
      await loadBans(tokenRef.current, { page, pageSize, search: search.trim(), kind, node: nodeFilter });
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setRemoveError(err instanceof Error ? err.message : String(err));
      }
    } finally {
      setRemoving(false);
    }
  };

  const handleConfirmBatchRemove = async () => {
    const ips = Array.from(selectedIps);
    if (ips.length === 0) return;
    setBatchRemoving(true);
    setBatchError("");
    try {
      const res = await batchRemoveServerBans(tokenRef.current, langRef.current, ips, handleUnauthorized);
      setBatchOpen(false);
      setSelectedIps(new Set());
      setFeedback(getDict(langRef.current).batchRemovedToast(res.removedCount));
      await loadBans(tokenRef.current, { page, pageSize, search: search.trim(), kind, node: nodeFilter });
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setBatchError(err instanceof Error ? err.message : String(err));
      }
    } finally {
      setBatchRemoving(false);
    }
  };

  return (
    <div className="flex min-h-dvh flex-col bg-background text-foreground">
      <TopBar
        authenticated={Boolean(token)}
        activeCount={data?.activeCount ?? 0}
        onlineNodesCount={connectedNodes.length}
        lang={lang}
        onToggleLang={() => setLang((cur) => (cur === "zh" ? "en" : "zh"))}
        theme={theme}
        onToggleTheme={() => setTheme((cur) => (cur === "dark" ? "light" : "dark"))}
        onOpenAddBan={() => {
          setAddError("");
          setAddOpen(true);
        }}
        onLock={() => handleLock()}
      />

      <main className="flex-1">
        {!token ? (
          <LoginView lang={lang} error={loginError} loading={loginLoading} onUnlock={handleUnlock} />
        ) : (
          <BanManagementView
            lang={lang}
            data={data}
            connectedNodes={connectedNodes}
            loading={loading}
            error={listError}
            feedback={feedback}
            updatedAt={updatedAt}
            search={search}
            kind={kind}
            nodeFilter={nodeFilter}
            pageSize={pageSize}
            selectedIps={selectedIps}
            onDismissFeedback={() => setFeedback("")}
            onSearchChange={(val) => {
              setSearch(val);
              setPage(1);
            }}
            onKindChange={(val) => {
              setKind(val);
              setPage(1);
            }}
            onNodeFilterChange={(val) => {
              setNodeFilter(val);
              setPage(1);
            }}
            onPageSizeChange={(sz) => {
              setPageSize(sz);
              setPage(1);
            }}
            onClearFilters={() => {
              setSearch("");
              setKind("all");
              setNodeFilter("");
              setPage(1);
            }}
            onPageChange={setPage}
            onRefresh={() => {
              void loadNodes(token);
              void loadBans(token, { page, pageSize, search: search.trim(), kind, node: nodeFilter });
            }}
            onOpenAddBan={() => {
              setAddError("");
              setAddOpen(true);
            }}
            onRequestRemove={(entry) => {
              setRemoveError("");
              setRemoveTarget(entry);
            }}
            onReplaceSelection={(next) => setSelectedIps(next)}
            onClearSelection={() => setSelectedIps(new Set())}
            onRequestBatchRemove={() => {
              setBatchError("");
              setBatchOpen(true);
            }}
          />
        )}
      </main>

      <AddBanModal
        lang={lang}
        isOpen={addOpen}
        defaultBanDurationSeconds={data?.defaultBanDurationSeconds ?? 3600}
        submitting={addSubmitting}
        error={addError}
        onClose={() => setAddOpen(false)}
        onSubmit={handleCreateBan}
      />

      <RemoveBanDialog
        lang={lang}
        target={removeTarget}
        removing={removing}
        error={removeError}
        onClose={() => setRemoveTarget(null)}
        onConfirm={handleConfirmRemove}
      />

      <BatchRemoveDialog
        lang={lang}
        ips={Array.from(selectedIps)}
        isOpen={batchOpen}
        removing={batchRemoving}
        error={batchError}
        onClose={() => setBatchOpen(false)}
        onConfirm={handleConfirmBatchRemove}
      />
    </div>
  );
}
