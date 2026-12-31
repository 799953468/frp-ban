import { apiFetch as sharedApiFetch, AuthError, copyText, downloadTextFile } from "@frp-ban/shared";
import type {
  BanKindFilter,
  BanListResponse,
  BatchRemoveBansResponse,
  ConnectedNodesResponse,
  CreateBanRequest,
} from "../types/api";
import { getDict, type Lang } from "./i18n";

export { AuthError, copyText, downloadTextFile };

export function apiFetch<T>(
  path: string,
  token: string,
  lang: Lang,
  options: RequestInit = {},
  onUnauthorized?: () => void
): Promise<T> {
  const dict = getDict(lang);
  return sharedApiFetch<T>(
    path,
    token,
    {
      tokenRejected: dict.tokenRejected,
      timeoutError: dict.timeoutError,
      networkError: dict.networkError,
    },
    options,
    onUnauthorized
  );
}

export function fetchServerBans(
  token: string,
  lang: Lang,
  params: { page: number; pageSize: number; search: string; kind: BanKindFilter; node: string },
  onUnauthorized?: () => void
) {
  const query = new URLSearchParams({
    page: String(params.page),
    pageSize: String(params.pageSize),
    search: params.search,
    kind: params.kind,
  });
  if (params.node) {
    query.set("node", params.node);
  }
  return apiFetch<BanListResponse>(`bans?${query}`, token, lang, {}, onUnauthorized);
}

export function fetchConnectedNodes(
  token: string,
  lang: Lang,
  onUnauthorized?: () => void
) {
  return apiFetch<ConnectedNodesResponse>("nodes", token, lang, {}, onUnauthorized);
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

export function batchRemoveServerBans(
  token: string,
  lang: Lang,
  ips: string[],
  onUnauthorized?: () => void
) {
  return apiFetch<BatchRemoveBansResponse>(
    "bans/batch-remove",
    token,
    lang,
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ips }),
    },
    onUnauthorized
  );
}
