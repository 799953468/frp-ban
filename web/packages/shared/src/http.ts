export class AuthError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "AuthError";
  }
}

export interface ApiMessages {
  tokenRejected: string;
  timeoutError: string;
  networkError: string;
}

export async function apiFetch<T>(
  path: string,
  token: string,
  messages: ApiMessages,
  options: RequestInit = {},
  onUnauthorized?: () => void
): Promise<T> {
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
      throw new AuthError(messages.tokenRejected);
    }

    if (!response.ok) {
      const body = (await response.json().catch(() => null)) as { error?: string } | null;
      throw new Error(body?.error || `Request failed (${response.status}).`);
    }

    return response.status === 204 ? (null as T) : ((await response.json()) as T);
  } catch (error) {
    if (error instanceof AuthError) throw error;
    if (error instanceof DOMException && error.name === "AbortError") {
      throw new Error(messages.timeoutError);
    }
    if (error instanceof TypeError) {
      throw new Error(messages.networkError);
    }
    throw error;
  } finally {
    window.clearTimeout(timeout);
  }
}

export async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

export function downloadTextFile(filename: string, content: string, mime = "text/plain;charset=utf-8"): void {
  const url = URL.createObjectURL(new Blob([content], { type: mime }));
  const a = document.createElement("a");
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
}
