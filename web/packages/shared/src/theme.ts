import type { Lang, ThemeMode } from "./time";

export function loadStoredLang(key: string): Lang {
  try {
    const raw = localStorage.getItem(key);
    if (raw === "en" || raw === "zh") return raw;
  } catch {
    // ignore storage failures
  }
  return "zh";
}

export function saveStoredLang(key: string, lang: Lang): void {
  try {
    localStorage.setItem(key, lang);
  } catch {
    // ignore
  }
}

export function loadStoredTheme(key: string): ThemeMode {
  try {
    const raw = localStorage.getItem(key);
    if (raw === "light" || raw === "dark") return raw;
  } catch {
    // ignore
  }
  return window.matchMedia?.("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

export function saveStoredTheme(key: string, theme: ThemeMode): void {
  try {
    localStorage.setItem(key, theme);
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
