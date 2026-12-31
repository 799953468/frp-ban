export interface ClientConnectionSnapshot {
  connected: boolean;
  serverAddress: string;
  serverPort: number;
  reconnectAttempts: number;
  lastConnectedAt: string | null;
  lastDisconnectedAt: string | null;
  lastError: string | null;
  supportsBanSync?: boolean;
}

export interface ClientBanSyncResponse {
  success: boolean;
  importedCount: number;
  updatedCount: number;
  reconciledRemovedCount: number;
  serverTotalCount: number;
  error: string | null;
  syncedAt: string;
}

export interface ClientStatusResponse {
  connection: ClientConnectionSnapshot;
  startedAt: string;
  enabledRules: number;
  totalRules: number;
  activeBans: number;
  pendingBans: number;
  rejectedBans: number;
  expiredBans: number;
  totalTrackedBans: number;
  totalTriggers: number;
}

export interface ClientBanRecord {
  ip: string;
  ruleName: string;
  reason: string;
  durationSeconds: number | null;
  deliveryStatus:
    | "Pending"
    | "Retrying"
    | "Applied"
    | "AlreadyBanned"
    | "Exempt"
    | "Invalid"
    | "CapacityReached"
    | string;
  effectiveState: "active" | "pending" | "rejected" | "expired" | string;
  serverMessage: string | null;
  firstTriggeredAt: string;
  lastTriggeredAt: string;
  deliveredAt: string | null;
  expiresAt: string | null;
  isPermanent: boolean;
  usesServerDefaultDuration: boolean;
  triggerCount: number;
  pendingDeliveries: number;
}

export interface ClientBanListResponse {
  items: ClientBanRecord[];
  total: number;
  page: number;
  pageSize: number;
  activeCount: number;
  pendingCount: number;
  rejectedCount: number;
  expiredCount: number;
  totalTracked: number;
  totalTriggers: number;
  rules: string[];
  connection: ClientConnectionSnapshot;
}

export interface ClientRuleExpressionDto {
  type: string;
  pattern: string | null;
  jsonPath: string | null;
  jsonValue: string | null;
  ipJsonPath: string | null;
}

export interface ClientRuleDto {
  name: string;
  enabled: boolean;
  sourceType: string;
  sourceTarget: string;
  actionType: string;
  windowSeconds: number;
  maxMatches: number;
  banDurationSeconds: number;
  reason: string;
  maxTrackedIps: number;
  expressions: ClientRuleExpressionDto[];
  activeTrackedIps: number;
  matchedLines: number;
  triggeredBans: number;
  lastMatchAt: string | null;
  yaml: string;
}

export interface ClientRuleListResponse {
  items: ClientRuleDto[];
  enabledCount: number;
  totalCount: number;
  activeMonitorCount?: number;
  lastReloadAt?: string | null;
}

export interface ClientRuleReloadResponse {
  success: boolean;
  enabledCount: number;
  totalCount: number;
  monitorCount: number;
  error: string | null;
  reloadedAt: string;
}

export interface ClientLogEntry {
  id: number;
  timestamp: string;
  stream: "client" | "source" | string;
  level: "Ban" | "Match" | "Error" | "Fatal" | "Warning" | "Information" | "Debug" | "Verbose" | "Line" | string;
  source: string;
  message: string;
  ruleName?: string | null;
  ruleNames?: string[] | null;
  matchedIps?: string[] | null;
  banTriggered?: boolean;
  detail?: string | null;
}

export interface RuleTestRequest {
  mode: "loaded" | "yaml";
  ruleName?: string;
  includeDisabled?: boolean;
  yaml?: string;
  lines: string[];
}

export interface RuleTestThresholdProgress {
  ip: string;
  count: number;
  maxMatches: number;
  triggered: boolean;
}

export interface RuleTestSimulatedBan {
  ip: string;
  ruleName: string;
  reason: string;
  durationSeconds: number;
  triggerLineNumber: number;
  wouldTriggerInLive: boolean;
}

export interface RuleTestLineMatch {
  ruleName: string;
  ruleEnabled: boolean;
  matchedIps: string[];
  matchedExpressions: number[];
  rejectedCaptures: string[];
  thresholdProgress: RuleTestThresholdProgress[];
  banTriggered: boolean;
  warning: string | null;
}

export interface RuleTestLineResult {
  lineNumber: number;
  text: string;
  matched: boolean;
  matches: RuleTestLineMatch[];
}

export interface RuleTestResult {
  valid: boolean;
  errors: string[];
  warnings: string[];
  totalLines: number;
  matchedLineCount: number;
  uniqueMatchedIps: string[];
  triggeredBans: RuleTestSimulatedBan[];
  lineResults: RuleTestLineResult[];
  truncated: boolean;
}

export type TabKey = "bans" | "logs" | "tester";
export type StreamHealth = "connecting" | "reconnecting" | "live" | "paused" | "error" | "disconnected";
export type LevelKey = "ban" | "match" | "error" | "warning" | "information" | "debug" | "line";
