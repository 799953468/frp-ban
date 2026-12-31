export interface BanEntry {
  ip: string;
  reason: string;
  bannedAt: string;
  expiresAt: string | null;
  isActive: boolean;
  sourceNode?: string | null;
}

export interface BanListResponse {
  items: BanEntry[];
  total: number;
  page: number;
  pageSize: number;
  activeCount: number;
  permanentCount: number;
  defaultBanDurationSeconds: number;
  nodes: string[];
}

export interface ConnectedNodeSnapshot {
  sessionId: string;
  nodeName: string;
  remoteAddress: string;
  connectedAt: string;
  lastSeenAt: string;
  bansSubmitted: number;
}

export interface ConnectedNodesResponse {
  items: ConnectedNodeSnapshot[];
  count: number;
}

export interface CreateBanRequest {
  ip: string;
  reason: string;
  durationSeconds?: number;
}

export interface BatchRemoveBansResponse {
  removedCount: number;
  requestedCount: number;
}

export type BanKindFilter = "all" | "temporary" | "permanent";
