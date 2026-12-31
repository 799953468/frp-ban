export interface BanEntry {
  ip: string;
  reason: string;
  bannedAt: string;
  expiresAt: string | null;
  isActive: boolean;
}

export interface BanListResponse {
  items: BanEntry[];
  total: number;
  page: number;
  pageSize: number;
  activeCount: number;
  permanentCount: number;
  defaultBanDurationSeconds: number;
}

export interface CreateBanRequest {
  ip: string;
  reason: string;
  durationSeconds?: number;
}

export type BanKindFilter = "all" | "temporary" | "permanent";
