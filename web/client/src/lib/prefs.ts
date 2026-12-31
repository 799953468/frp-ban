import {
  applyTheme,
  type Lang,
  loadStoredLang,
  loadStoredTheme,
  saveStoredLang,
  saveStoredTheme,
  type ThemeMode,
} from "@frp-ban/shared";

export type { ThemeMode };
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

export { applyTheme };
export const loadLang = (): Lang => loadStoredLang(LANG_KEY);
export const saveLang = (lang: Lang) => saveStoredLang(LANG_KEY, lang);
export const loadTheme = (): ThemeMode => loadStoredTheme(THEME_KEY);
export const saveTheme = (theme: ThemeMode) => saveStoredTheme(THEME_KEY, theme);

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
