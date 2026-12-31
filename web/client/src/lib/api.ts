import type {
  ClientBanListResponse,
  ClientLogEntry,
  ClientRuleListResponse,
  ClientStatusResponse,
  RuleTestRequest,
  RuleTestResult,
} from "../types/api";
import { getDict, type Lang } from "./i18n";

export class AuthError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "AuthError";
  }
}

export const SAMPLE_SSH_YAML = `rules:
  - name: "SSH Brute Force (Test)"
    enabled: true
    logSource:
      type: "file"
      path: "/var/log/auth.log"
    matching:
      - type: "regex"
        pattern: 'sshd(?:-session|-auth)?(?:\\[[0-9]+\\])?: Failed password for [^\\r\\n]* from (?<ip>\\S+) port [0-9]+ ssh2'
    action:
      type: "threshold"
      windowSeconds: 600
      maxMatches: 5
      banDurationSeconds: 3600
      reason: "SSH brute force detected"
`;

export const SAMPLE_JSON_YAML = `rules:
  - name: "API Unauthorized (Test)"
    enabled: true
    logSource:
      type: "file"
      path: "/var/log/app/access.jsonl"
    matching:
      - type: "json"
        jsonPath: "status"
        jsonValue: "401"
        ipJsonPath: "client.ip"
    action:
      type: "immediate"
      banDurationSeconds: 1800
      reason: "Unauthorized API probe"
`;

export const SAMPLE_SSH_LINES = [
  "Dec 31 10:00:01 host sshd[4210]: Failed password for invalid user admin from 198.51.100.42 port 50112 ssh2",
  "Dec 31 10:00:03 host sshd[4211]: Failed password for invalid user admin from 198.51.100.42 port 50113 ssh2",
  "Dec 31 10:00:05 host sshd[4212]: Failed password for root from 198.51.100.42 port 50114 ssh2",
  "Dec 31 10:00:07 host sshd[4213]: Failed password for root from 198.51.100.42 port 50115 ssh2",
  "Dec 31 10:00:09 host sshd[4214]: Failed password for root from 198.51.100.42 port 50116 ssh2",
].join("\n");

export const SAMPLE_JSON_LINE =
  '{"timestamp":"2026-12-31T10:00:00Z","status":401,"client":{"ip":"203.0.113.77"}}';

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

export function fetchStatus(token: string, lang: Lang, onUnauthorized?: () => void) {
  return apiFetch<ClientStatusResponse>("status", token, lang, {}, onUnauthorized);
}

export function fetchBans(
  token: string,
  lang: Lang,
  params: { page: number; pageSize: number; search: string; status: string; rule: string },
  onUnauthorized?: () => void
) {
  const query = new URLSearchParams({
    page: String(params.page),
    pageSize: String(params.pageSize),
    search: params.search,
    status: params.status,
    rule: params.rule,
  });
  return apiFetch<ClientBanListResponse>(`bans?${query}`, token, lang, {}, onUnauthorized);
}

export function fetchRules(token: string, lang: Lang, onUnauthorized?: () => void) {
  return apiFetch<ClientRuleListResponse>("rules", token, lang, {}, onUnauthorized);
}

export function postRuleTest(
  token: string,
  lang: Lang,
  payload: RuleTestRequest,
  onUnauthorized?: () => void
) {
  return apiFetch<RuleTestResult>(
    "rules/test",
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

export interface LogStreamCallbacks {
  onStatus: (status: "connecting" | "reconnecting" | "live" | "error", errorMessage?: string) => void;
  onLog: (entry: ClientLogEntry) => void;
  onReady: () => void;
  onUnauthorized: () => void;
}

export function startLogStream(
  token: string,
  getAfterId: () => number,
  callbacks: LogStreamCallbacks
): () => void {
  let stopped = false;
  let backoffMs = 1000;
  let activeController: AbortController | null = null;
  let reconnectTimer: number | null = null;

  const connect = async () => {
    if (stopped) return;
    activeController?.abort();
    const controller = new AbortController();
    activeController = controller;

    const afterId = getAfterId();
    callbacks.onStatus(afterId > 0 ? "reconnecting" : "connecting");

    try {
      const query = new URLSearchParams({ stream: "all", initialLimit: "400" });
      if (afterId > 0) query.set("afterId", String(afterId));

      const response = await fetch(new URL(`api/logs/stream?${query}`, window.location.href), {
        headers: {
          Authorization: `Bearer ${token}`,
          Accept: "text/event-stream",
        },
        signal: controller.signal,
        cache: "no-store",
        credentials: "omit",
        redirect: "error",
      });

      if (stopped) return;
      if (response.status === 401) {
        callbacks.onUnauthorized();
        return;
      }
      if (!response.ok || !response.body) {
        const body = (await response.json().catch(() => null)) as { error?: string } | null;
        throw new Error(body?.error || `Stream failed (${response.status})`);
      }

      backoffMs = 1000;
      callbacks.onStatus("live");

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";
      let eventName = "message";
      let dataLines: string[] = [];

      const dispatch = () => {
        if (dataLines.length === 0) {
          eventName = "message";
          return;
        }
        const payload = dataLines.join("\n");
        const type = eventName;
        eventName = "message";
        dataLines = [];
        if (type === "log") {
          try {
            callbacks.onLog(JSON.parse(payload) as ClientLogEntry);
          } catch {
            // ignore malformed JSON
          }
        } else if (type === "ready") {
          callbacks.onReady();
        }
      };

      while (!stopped) {
        const { done, value } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        let nl: number;
        while ((nl = buffer.indexOf("\n")) !== -1) {
          let line = buffer.slice(0, nl);
          buffer = buffer.slice(nl + 1);
          if (line.endsWith("\r")) line = line.slice(0, -1);
          if (line === "") {
            dispatch();
          } else if (line.startsWith(":")) {
            // keepalive
          } else if (line.startsWith("event:")) {
            eventName = line.slice(6).trim();
          } else if (line.startsWith("data:")) {
            dataLines.push(line.slice(5).trimStart());
          }
        }
      }
    } catch (err) {
      if (stopped || controller.signal.aborted) return;
      const msg = err instanceof Error ? err.message : "Stream disconnected";
      callbacks.onStatus("error", msg);
    }

    if (!stopped) {
      const delay = backoffMs;
      backoffMs = Math.min(backoffMs * 2, 15_000);
      reconnectTimer = window.setTimeout(connect, delay);
    }
  };

  void connect();

  return () => {
    stopped = true;
    if (reconnectTimer !== null) window.clearTimeout(reconnectTimer);
    activeController?.abort();
  };
}

export async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}
