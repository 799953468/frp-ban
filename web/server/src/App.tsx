import { useCallback, useEffect, useRef, useState } from "react";
import { AddBanModal } from "./components/AddBanModal";
import { BanManagementView } from "./components/BanManagementView";
import { LoginView } from "./components/LoginView";
import { RemoveBanDialog } from "./components/RemoveBanDialog";
import { TopBar } from "./components/TopBar";
import {
  AuthError,
  createServerBan,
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
import type { BanEntry, BanKindFilter, BanListResponse, CreateBanRequest } from "./types/api";

export function App() {
  const [lang, setLang] = useState<Lang>(loadLang);
  const [theme, setTheme] = useState<ThemeMode>(loadTheme);

  const [token, setToken] = useState("");
  const [loginLoading, setLoginLoading] = useState(false);
  const [loginError, setLoginError] = useState("");

  const [data, setData] = useState<BanListResponse | null>(null);
  const [loading, setLoading] = useState(false);
  const [listError, setListError] = useState("");
  const [feedback, setFeedback] = useState("");
  const [updatedAt, setUpdatedAt] = useState("");

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [search, setSearch] = useState("");
  const [kind, setKind] = useState<BanKindFilter>("all");

  // Modals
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
    setListError("");
    setFeedback("");
    setUpdatedAt("");
    setAddOpen(false);
    setAddError("");
    setRemoveTarget(null);
    setRemoveError("");
    setPage(1);
    setSearch("");
    setKind("all");
  }, []);

  const handleUnauthorized = useCallback(() => {
    handleLock(getDict(langRef.current).tokenRejected);
  }, [handleLock]);

  useEffect(() => {
    const onHide = () => handleLock();
    window.addEventListener("pagehide", onHide);
    return () => window.removeEventListener("pagehide", onHide);
  }, [handleLock]);

  const loadBans = useCallback(
    async (
      authToken: string,
      opts: { page: number; pageSize: number; search: string; kind: BanKindFilter }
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
      });
      tokenRef.current = submittedToken;
      setToken(submittedToken);
      setData(res);
      setPage(res.page);
      setSearch("");
      setKind("all");
      setUpdatedAt(formatClock24(Date.now()));
    } catch (err) {
      setLoginError(err instanceof Error ? err.message : String(err));
    } finally {
      setLoginLoading(false);
    }
  };

  useEffect(() => {
    if (!token) return;
    const timer = window.setTimeout(() => {
      void loadBans(token, { page, pageSize, search: search.trim(), kind });
    }, 180);
    return () => window.clearTimeout(timer);
  }, [token, page, pageSize, search, kind, loadBans]);

  const handleCreateBan = async (payload: CreateBanRequest): Promise<boolean> => {
    setAddSubmitting(true);
    setAddError("");
    try {
      await createServerBan(tokenRef.current, langRef.current, payload, handleUnauthorized);
      setFeedback(getDict(langRef.current).banAddedToast(payload.ip));
      setPage(1);
      await loadBans(tokenRef.current, { page: 1, pageSize, search: search.trim(), kind });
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
      setFeedback(getDict(langRef.current).banRemovedToast(ip));
      await loadBans(tokenRef.current, { page, pageSize, search: search.trim(), kind });
    } catch (err) {
      if (!(err instanceof AuthError)) {
        setRemoveError(err instanceof Error ? err.message : String(err));
      }
    } finally {
      setRemoving(false);
    }
  };

  return (
    <div className="flex min-h-dvh flex-col bg-background text-foreground">
      <TopBar
        authenticated={Boolean(token)}
        activeCount={data?.activeCount ?? 0}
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
            loading={loading}
            error={listError}
            feedback={feedback}
            updatedAt={updatedAt}
            search={search}
            kind={kind}
            pageSize={pageSize}
            onDismissFeedback={() => setFeedback("")}
            onSearchChange={(val) => {
              setSearch(val);
              setPage(1);
            }}
            onKindChange={(val) => {
              setKind(val);
              setPage(1);
            }}
            onPageSizeChange={(sz) => {
              setPageSize(sz);
              setPage(1);
            }}
            onClearFilters={() => {
              setSearch("");
              setKind("all");
              setPage(1);
            }}
            onPageChange={setPage}
            onRefresh={() => void loadBans(token, { page, pageSize, search: search.trim(), kind })}
            onOpenAddBan={() => {
              setAddError("");
              setAddOpen(true);
            }}
            onRequestRemove={(entry) => {
              setRemoveError("");
              setRemoveTarget(entry);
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
    </div>
  );
}
