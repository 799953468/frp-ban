import type { Lang } from "./i18n";

export type ThemeMode = "light" | "dark";
export type LogFontSize = "small" | "medium" | "large";

export interface LogDisplayPrefs {
  size: LogFontSize;
  compact: boolean;
  wrap: boolean;
  timestamps: boolean;
  fold: boolean;
  json: boolean;
  dedupFiles: boolean;
  lightDeck: boolean;
}

const LANG_KEY = "frpban_client_lang_v2";
const THEME_KEY = "frpban_client_theme_v2";
const LOG_PREFS_KEY = "frpban_client_log_prefs_v2";

export function loadLang(): Lang {
  try {
    const raw = localStorage.getItem(LANG_KEY);
    if (raw === "en" || raw === "zh") return raw;
  } catch {
    // ignore storage errors
  }
  return "zh";
}

export function saveLang(lang: Lang): void {
  try {
    localStorage.setItem(LANG_KEY, lang);
  } catch {
    // ignore
  }
}

export function loadTheme(): ThemeMode {
  try {
    const raw = localStorage.getItem(THEME_KEY);
    if (raw === "light" || raw === "dark") return raw;
  } catch {
    // ignore
  }
  return window.matchMedia?.("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

export function saveTheme(theme: ThemeMode): void {
  try {
    localStorage.setItem(THEME_KEY, theme);
  } catch {
    // ignore
  }
}

export function applyTheme(theme: ThemeMode): void {
  const root = document.documentElement;
  root.classList.toggle("dark", theme === "dark");
  root.dataset.theme = theme;
  root.style.colorScheme = theme;
}

export function loadLogPrefs(): LogDisplayPrefs {
  const defaults: LogDisplayPrefs = {
    size: "medium",
    compact: false,
    wrap: true,
    timestamps: true,
    fold: true,
    json: true,
    dedupFiles: true,
    lightDeck: false,
  };
  try {
    const raw = localStorage.getItem(LOG_PREFS_KEY);
    if (!raw) return defaults;
    const parsed = JSON.parse(raw);
    return {
      size: parsed.size === "small" || parsed.size === "medium" || parsed.size === "large" ? parsed.size : defaults.size,
      compact: Boolean(parsed.compact),
      wrap: parsed.wrap !== false,
      timestamps: parsed.timestamps !== false,
      fold: parsed.fold !== false,
      json: parsed.json !== false,
      dedupFiles: parsed.dedupFiles !== false,
      lightDeck: Boolean(parsed.lightDeck),
    };
  } catch {
    return defaults;
  }
}

export function saveLogPrefs(prefs: LogDisplayPrefs): void {
  try {
    localStorage.setItem(LOG_PREFS_KEY, JSON.stringify(prefs));
  } catch {
    // ignore
  }
}
