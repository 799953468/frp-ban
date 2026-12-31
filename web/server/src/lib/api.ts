import type { BanKindFilter, BanListResponse, CreateBanRequest } from "../types/api";
import { getDict, type Lang } from "./i18n";

export class AuthError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "AuthError";
  }
}

export async function apiFetch<T>(
  path: string,
  token: string,
  lang: Lang,
  options: RequestInit = {},
  onUnauthorized?: () => void
): Promise<T> {
  const dict = getDict(lang);
  const controller = new AbortController();
  const timeout = window.setTimeout(() => controller.abort(), 15_000);

  if (options.signal) {
    options.signal.addEventListener("abort", () => controller.abort(), { once: true });
  }

  try {
    const response = await fetch(new URL(`api/${path}`, window.location.href), {
      ...options,
      headers: {
        Authorization: `Bearer ${token}`,
        ...options.headers,
      },
      signal: controller.signal,
      cache: "no-store",
      credentials: "omit",
      redirect: "error",
    });

    if (response.status === 401) {
      onUnauthorized?.();
      throw new AuthError(dict.tokenRejected);
    }

    if (!response.ok) {
      const body = (await response.json().catch(() => null)) as { error?: string } | null;
      throw new Error(body?.error || `Request failed (${response.status}).`);
    }

    return response.status === 204 ? (null as T) : ((await response.json()) as T);
  } catch (error) {
    if (error instanceof AuthError) throw error;
    if (error instanceof DOMException && error.name === "AbortError") {
      throw new Error(dict.timeoutError);
    }
    if (error instanceof TypeError) {
      throw new Error(dict.networkError);
    }
    throw error;
  } finally {
    window.clearTimeout(timeout);
  }
}

export function fetchServerBans(
  token: string,
  lang: Lang,
  params: { page: number; pageSize: number; search: string; kind: BanKindFilter },
  onUnauthorized?: () => void
) {
  const query = new URLSearchParams({
    page: String(params.page),
    pageSize: String(params.pageSize),
    search: params.search,
    kind: params.kind,
  });
  return apiFetch<BanListResponse>(`bans?${query}`, token, lang, {}, onUnauthorized);
}

export function createServerBan(
  token: string,
  lang: Lang,
  payload: CreateBanRequest,
  onUnauthorized?: () => void
) {
  return apiFetch<null>(
    "bans",
    token,
    lang,
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
    },
    onUnauthorized
  );
}

export function removeServerBan(
  token: string,
  lang: Lang,
  ip: string,
  onUnauthorized?: () => void
) {
  return apiFetch<null>(
    `bans/${encodeURIComponent(ip)}`,
    token,
    lang,
    { method: "DELETE" },
    onUnauthorized
  );
}

export async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}
