export type Lang = "zh" | "en";

const zh = {
  appTitle: "Ban management — frp-ban",
  serverRole: "Server",
  lock: "锁定",
  lockTooltip: "锁定会话并清除内存中的管理令牌",
  themeLight: "切换浅色主题",
  themeDark: "切换深色主题",
  langToggle: "EN",
  langTooltip: "Switch to English",

  // Login
  loginHeading: "服务端封禁管理",
  loginSubtitle: "统一管理 frps 插件与各监控节点共享的封禁名单，支持手动封禁、延长或即时解封。",
  loginTokenLabel: "服务端管理令牌",
  loginTokenPlaceholder: "输入配置在 PluginSettings.WebUi.Token 中的管理令牌…",
  loginTokenHint: "令牌仅保存在当前标签页内存中，刷新页面或点击锁定后立即清除。",
  loginButton: "解锁管理台",
  loginUnlocking: "正在验证…",
  loginTransportTip: "请通过 HTTPS 或本地 SSH 隧道访问管理页，切勿在明文公网暴露管理令牌。",
  loginCapShared: "全节点共享封禁列表",
  loginCapSharedDesc: "与 frps 插件和全部监控客户端共用同一份实时生效的封禁存储",
  loginCapManual: "手动封禁与灵活时长",
  loginCapManualDesc: "支持 IPv4/IPv6 即时封禁、自定义秒数或永久封禁，已有封禁仅允许延长",
  loginCapExempt: "白名单安全保护",
  loginCapExemptDesc: "配置在 ExemptAddresses 中的豁免地址受保护，临时封禁到期自动解除",
  tokenRejected: "服务端管理令牌无效，请重新输入。",
  timeoutError: "请求超时，请刷新确认变更是否已生效后再重试。",
  networkError: "无法连接到 frp-ban 服务端，请检查网络连接后重试。",

  // KPIs
  kpiActive: "有效封禁总数",
  kpiTemporary: "临时封禁",
  kpiPermanent: "永久封禁",
  kpiDefaultDuration: "服务端默认时长",

  // Toolbar & Table
  addBan: "添加封禁",
  searchPlaceholder: "搜索 IP 地址或封禁原因…",
  kindAll: "全部类型",
  kindTemporary: "临时封禁",
  kindPermanent: "永久封禁",
  perPage: (n: number) => `${n} 条/页`,
  updatedAt: (t: string) => `更新于 ${t}`,
  refresh: "刷新",
  clearFilters: "清空筛选",
  colIp: "IP 地址",
  colReason: "封禁原因",
  colType: "类型",
  colBannedAt: "封禁时间",
  colExpires: "过期时间",
  colActions: "操作",
  temporaryBadge: "临时",
  permanentBadge: "永久",
  copy: "复制",
  copied: "已复制",
  unban: "解封",
  emptyTitle: "当前没有有效封禁",
  emptyDesc: "各监控客户端上报的恶意 IP 会自动出现在这里，你也可以点击「添加封禁」手动封禁地址。",
  emptyFilteredTitle: "没有匹配的封禁记录",
  emptyFilteredDesc: "尝试调整搜索关键词或类型筛选，或清空筛选查看全部封禁。",
  pageSummary: (first: number, last: number, total: number, page: number, totalPages: number) =>
    total === 0
      ? "暂无封禁记录"
      : `显示第 ${first.toLocaleString()}–${last.toLocaleString()} 条，共 ${total.toLocaleString()} 条（第 ${page} / ${totalPages} 页）`,
  prevPage: "上一页",
  nextPage: "下一页",
  firstPage: "首页",
  lastPage: "末页",
  footnote: "此处展示 frp-ban 服务端当前生效的全局封禁名单，变更会立即同步到 frps /handler 拦截判定。",

  // Add Ban Modal
  addModalTitle: "添加手动封禁",
  addModalHint: "若该 IP 已在封禁列表中，仅允许延长封禁时长；如需缩短请先解封再重新添加。",
  ipLabel: "IP 地址（IPv4 或 IPv6）",
  ipPlaceholder: "例如 192.0.2.10 或 2001:db8::10",
  durationLabel: "封禁时长",
  durDefault: (desc: string) => `服务端默认（${desc}）`,
  dur15m: "15 分钟",
  dur1h: "1 小时",
  dur24h: "24 小时",
  dur7d: "7 天",
  dur30d: "30 天",
  durPermanent: "永久封禁",
  durCustom: "自定义秒数",
  customSecondsLabel: "自定义封禁秒数",
  customSecondsHint: "输入大于 0 的整数秒数",
  reasonLabel: "封禁原因",
  reasonPlaceholder: "说明封禁该地址的原因（1–1024 字符）…",
  cancel: "取消",
  saving: "正在保存…",
  confirmAdd: "确认封禁",
  invalidCustomSeconds: "请输入有效的正整数秒数。",
  invalidFields: "请填写 IP 地址与封禁原因。",
  banAddedToast: (ip: string) => `已添加封禁：${ip}`,

  // Remove Ban Dialog
  removeTitle: "确认解除封禁",
  removeDesc: (ip: string) => `解封后，${ip} 将立即恢复通过 frps 代理端口建立连接的权限。`,
  removeReasonLabel: "原封禁原因",
  removing: "正在解封…",
  confirmRemove: "确认解封",
  banRemovedToast: (ip: string) => `已解除封禁：${ip}`,
};

const en: typeof zh = {
  appTitle: "Ban management — frp-ban",
  serverRole: "Server",
  lock: "Lock",
  lockTooltip: "Lock session and clear management token from memory",
  themeLight: "Switch to light mode",
  themeDark: "Switch to dark mode",
  langToggle: "中文",
  langTooltip: "切换为中文界面",

  loginHeading: "Server ban management",
  loginSubtitle: "Review blocked addresses shared across frps and monitoring clients, add manual bans, or restore access.",
  loginTokenLabel: "Management token",
  loginTokenPlaceholder: "Enter the token configured in PluginSettings.WebUi.Token…",
  loginTokenHint: "Stored in tab memory only. Reloading or locking clears the token immediately.",
  loginButton: "Unlock management",
  loginUnlocking: "Unlocking…",
  loginTransportTip: "Use HTTPS or a local SSH tunnel to protect your management token over untrusted networks.",
  loginCapShared: "One shared ban list",
  loginCapSharedDesc: "Directly manages the exact ban store enforced by frps and every monitoring client",
  loginCapManual: "Manual bans & flexible durations",
  loginCapManualDesc: "Ban IPv4/IPv6 with preset, custom, or permanent durations; existing bans can only be extended",
  loginCapExempt: "Exemptions enforced",
  loginCapExemptDesc: "Addresses in ExemptAddresses stay protected and temporary bans expire automatically",
  tokenRejected: "The management token was rejected. Enter a valid token to continue.",
  timeoutError: "The request timed out. Refresh to check whether the change was applied before retrying.",
  networkError: "Cannot reach the frp-ban server. Check your connection and retry.",

  kpiActive: "Active bans",
  kpiTemporary: "Temporary",
  kpiPermanent: "Permanent",
  kpiDefaultDuration: "Server default",

  addBan: "Add ban",
  searchPlaceholder: "Search IP address or reason…",
  kindAll: "All durations",
  kindTemporary: "Temporary",
  kindPermanent: "Permanent",
  perPage: (n: number) => `${n} / page`,
  updatedAt: (t: string) => `Updated ${t}`,
  refresh: "Refresh",
  clearFilters: "Clear filters",
  colIp: "IP address",
  colReason: "Reason",
  colType: "Type",
  colBannedAt: "Banned at",
  colExpires: "Expires",
  colActions: "Actions",
  temporaryBadge: "Temporary",
  permanentBadge: "Permanent",
  copy: "Copy",
  copied: "Copied",
  unban: "Remove",
  emptyTitle: "No active bans",
  emptyDesc: "Addresses reported by monitoring clients appear here automatically, or click Add ban to block one manually.",
  emptyFilteredTitle: "No matching bans",
  emptyFilteredDesc: "Try another IP address, reason, or duration filter, or clear filters.",
  pageSummary: (first: number, last: number, total: number, page: number, totalPages: number) =>
    total === 0
      ? "No bans"
      : `Showing ${first.toLocaleString()}–${last.toLocaleString()} of ${total.toLocaleString()} bans (page ${page} / ${totalPages})`,
  prevPage: "Previous",
  nextPage: "Next",
  firstPage: "First",
  lastPage: "Last",
  footnote: "Manages the global active ban list enforced by this frp-ban server and its frps /handler callback.",

  addModalTitle: "Add a ban",
  addModalHint: "Existing bans can only be extended. To shorten an active ban, remove it first.",
  ipLabel: "IP address (IPv4 or IPv6)",
  ipPlaceholder: "192.0.2.10 or 2001:db8::10",
  durationLabel: "Duration",
  durDefault: (desc: string) => `Server default (${desc})`,
  dur15m: "15 minutes",
  dur1h: "1 hour",
  dur24h: "24 hours",
  dur7d: "7 days",
  dur30d: "30 days",
  durPermanent: "Permanent",
  durCustom: "Custom duration",
  customSecondsLabel: "Duration in seconds",
  customSecondsHint: "Positive integer in seconds",
  reasonLabel: "Reason",
  reasonPlaceholder: "Why is this address being blocked? (1–1024 chars)…",
  cancel: "Cancel",
  saving: "Saving…",
  confirmAdd: "Add ban",
  invalidCustomSeconds: "Enter a positive whole number of seconds.",
  invalidFields: "Provide an IP address and a reason.",
  banAddedToast: (ip: string) => `Banned ${ip}`,

  removeTitle: "Remove ban",
  removeDesc: (ip: string) => `${ip} will immediately be allowed to connect through frps again.`,
  removeReasonLabel: "Ban reason",
  removing: "Removing…",
  confirmRemove: "Remove ban",
  banRemovedToast: (ip: string) => `Removed ban for ${ip}`,
};

export type Dict = typeof zh;

export function getDict(lang: Lang): Dict {
  return lang === "zh" ? zh : en;
}

export function formatDuration(seconds: number, lang: Lang): string {
  if (seconds === 0) return lang === "zh" ? "永久" : "permanent";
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
