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
export { applyTheme };

const LANG_KEY = "frpban_server_lang_v2";
const THEME_KEY = "frpban_server_theme_v2";

export const loadLang = (): Lang => loadStoredLang(LANG_KEY);
export const saveLang = (lang: Lang) => saveStoredLang(LANG_KEY, lang);
export const loadTheme = (): ThemeMode => loadStoredTheme(THEME_KEY);
export const saveTheme = (theme: ThemeMode) => saveStoredTheme(THEME_KEY, theme);
