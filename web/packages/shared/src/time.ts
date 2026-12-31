export type Lang = "zh" | "en";
export type ThemeMode = "light" | "dark";

export function formatDuration(seconds: number | null | undefined, lang: Lang, defaultLabel?: string): string {
  if (seconds === null || seconds === undefined) {
    return defaultLabel ?? (lang === "zh" ? "服务端默认" : "Server default");
  }
  if (seconds === 0) return lang === "zh" ? "永久" : "Permanent";
  if (seconds % 86400 === 0) {
    const d = seconds / 86400;
    return lang === "zh" ? `${d} 天` : `${d} ${d === 1 ? "day" : "days"}`;
  }
  if (seconds % 3600 === 0) {
    const h = seconds / 3600;
    return lang === "zh" ? `${h} 小时` : `${h} ${h === 1 ? "hour" : "hours"}`;
  }
  if (seconds % 60 === 0) {
    const m = seconds / 60;
    return lang === "zh" ? `${m} 分钟` : `${m} ${m === 1 ? "min" : "mins"}`;
  }
  return lang === "zh" ? `${seconds} 秒` : `${seconds}s`;
}

export function formatDateTime24(value: string): string {
  const d = new Date(value);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

export function formatClock24(value: string | number): string {
  const d = new Date(value);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

export function formatRelativeTime(value: string, lang: Lang): string {
  const diffSec = Math.round((new Date(value).getTime() - Date.now()) / 1000);
  const abs = Math.abs(diffSec);
  const future = diffSec > 0;
  if (abs < 5) return lang === "zh" ? "刚刚" : "just now";
  if (abs < 60) {
    return lang === "zh"
      ? (future ? `${abs} 秒后` : `${abs} 秒前`)
      : (future ? `in ${abs}s` : `${abs}s ago`);
  }
  const min = Math.round(abs / 60);
  if (min < 60) {
    return lang === "zh"
      ? (future ? `${min} 分钟后` : `${min} 分钟前`)
      : (future ? `in ${min}m` : `${min}m ago`);
  }
  const hr = Math.round(min / 60);
  if (hr < 24) {
    return lang === "zh"
      ? (future ? `${hr} 小时后` : `${hr} 小时前`)
      : (future ? `in ${hr}h` : `${hr}h ago`);
  }
  const day = Math.round(hr / 24);
  return lang === "zh"
    ? (future ? `${day} 天后` : `${day} 天前`)
    : (future ? `in ${day}d` : `${day}d ago`);
}
