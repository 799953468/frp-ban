import { Button, Chip, Tabs, Tooltip } from "@heroui/react";
import { Languages, Lock, Moon, Radio, Shield, Sun } from "lucide-react";
import { getDict, type Lang } from "../lib/i18n";
import type { ThemeMode } from "../lib/prefs";
import type { ClientConnectionSnapshot, StreamHealth, TabKey } from "../types/api";

interface TopBarProps {
  authenticated: boolean;
  activeTab: TabKey;
  onSelectTab: (tab: TabKey) => void;
  bansBadgeCount: number;
  rulesBadgeCount: number;
  streamHealth: StreamHealth;
  connection: ClientConnectionSnapshot | null;
  lang: Lang;
  onToggleLang: () => void;
  theme: ThemeMode;
  onToggleTheme: () => void;
  onLock: () => void;
}

export function TopBar({
  authenticated,
  activeTab,
  onSelectTab,
  bansBadgeCount,
  rulesBadgeCount,
  streamHealth,
  connection,
  lang,
  onToggleLang,
  theme,
  onToggleTheme,
  onLock,
}: TopBarProps) {
  const t = getDict(lang);

  const streamDotClass =
    streamHealth === "live"
      ? "bg-emerald-500 shadow-[0_0_8px_rgba(16,185,129,0.75)]"
      : streamHealth === "paused"
        ? "bg-amber-500"
        : streamHealth === "error"
          ? "bg-rose-500"
          : "bg-zinc-400";

  const connLabel = !connection
    ? t.checking
    : connection.connected
      ? t.connected
      : connection.reconnectAttempts > 0
        ? t.reconnecting(connection.reconnectAttempts)
        : t.disconnected;

  const connTarget = connection ? `${connection.serverAddress}:${connection.serverPort}` : "";
  const connTitle = !connection
    ? ""
    : connection.connected && connection.lastConnectedAt
      ? `${connTarget} · ${new Date(connection.lastConnectedAt).toLocaleString()}`
      : connection.lastError || connTarget;

  return (
    <header className="sticky top-0 z-30 flex h-14 shrink-0 items-center justify-between gap-3 border-b border-border bg-surface/90 px-4 backdrop-blur-md">
      {/* Brand */}
      <a
        href="./"
        className="flex shrink-0 items-center gap-2.5 text-foreground no-underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-accent rounded-lg px-1 py-0.5"
        aria-label="frp-ban client home"
      >
        <span className="flex size-8 items-center justify-center rounded-lg bg-accent/15 text-accent ring-1 ring-accent/25">
          <Shield className="size-4.5" strokeWidth={2.2} />
        </span>
        <span className="text-[15px] font-bold tracking-tight">frp-ban</span>
        <Chip size="sm" variant="soft" color="accent" className="h-5 px-2 text-[11px] font-semibold">
          {t.clientRole}
        </Chip>
      </a>

      {/* Center Segmented Navigation */}
      {authenticated && (
        <nav className="flex min-w-0 items-center justify-center" aria-label="Console views">
          <Tabs
            selectedKey={activeTab}
            onSelectionChange={(key) => onSelectTab(String(key) as TabKey)}
            variant="primary"
          >
            <Tabs.ListContainer>
              <Tabs.List aria-label="Client views" className="h-9 w-auto p-1">
                <Tabs.Tab id="bans" className="h-7 w-auto shrink-0 whitespace-nowrap px-3 text-[13px] font-medium">
                  <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
                    <span>{t.tabBans}</span>
                    <span className="inline-flex h-[18px] min-w-[20px] items-center justify-center rounded-full bg-default px-1.5 text-[11px] font-semibold tabular-nums text-foreground/80">
                      {bansBadgeCount}
                    </span>
                  </span>
                  <Tabs.Indicator />
                </Tabs.Tab>
                <Tabs.Tab id="logs" className="h-7 w-auto shrink-0 whitespace-nowrap px-3 text-[13px] font-medium">
                  <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
                    <span className={`size-2 rounded-full ${streamDotClass}`} aria-hidden="true" />
                    <span>{t.tabLogs}</span>
                  </span>
                  <Tabs.Indicator />
                </Tabs.Tab>
                <Tabs.Tab id="tester" className="h-7 w-auto shrink-0 whitespace-nowrap px-3 text-[13px] font-medium">
                  <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
                    <span>{t.tabTester}</span>
                    <span className="inline-flex h-[18px] min-w-[20px] items-center justify-center rounded-full bg-default px-1.5 text-[11px] font-semibold tabular-nums text-foreground/80">
                      {rulesBadgeCount}
                    </span>
                  </span>
                  <Tabs.Indicator />
                </Tabs.Tab>
              </Tabs.List>
            </Tabs.ListContainer>
          </Tabs>
        </nav>
      )}

      {/* Right Status & Global Controls */}
      <div className="flex shrink-0 items-center gap-2">
        {authenticated && connection && (
          <Tooltip delay={250}>
            <Tooltip.Trigger>
              <Chip
                size="sm"
                variant="soft"
                color={connection.connected ? "success" : "warning"}
                className="hidden h-8 items-center gap-1.5 px-2.5 text-xs sm:inline-flex"
              >
                <Radio className="size-3.5" />
                <span className="font-semibold">{connLabel}</span>
                <span className="hidden font-mono text-[11px] opacity-80 lg:inline">{connTarget}</span>
              </Chip>
            </Tooltip.Trigger>
            <Tooltip.Content placement="bottom">
              <p className="font-mono text-xs">{connTitle}</p>
            </Tooltip.Content>
          </Tooltip>
        )}

        <Tooltip delay={250}>
          <Tooltip.Trigger>
            <Button
              size="sm"
              variant="tertiary"
              className="h-8 min-w-0 gap-1.5 px-2.5 text-xs font-semibold"
              onPress={onToggleLang}
              aria-label={t.langTooltip}
            >
              <Languages className="size-3.5" />
              <span>{t.langToggle}</span>
            </Button>
          </Tooltip.Trigger>
          <Tooltip.Content placement="bottom">
            <p className="text-xs">{t.langTooltip}</p>
          </Tooltip.Content>
        </Tooltip>

        <Tooltip delay={250}>
          <Tooltip.Trigger>
            <Button
              size="sm"
              variant="tertiary"
              isIconOnly
              className="size-8"
              onPress={onToggleTheme}
              aria-label={theme === "dark" ? t.themeLight : t.themeDark}
            >
              {theme === "dark" ? <Sun className="size-4" /> : <Moon className="size-4" />}
            </Button>
          </Tooltip.Trigger>
          <Tooltip.Content placement="bottom">
            <p className="text-xs">{theme === "dark" ? t.themeLight : t.themeDark}</p>
          </Tooltip.Content>
        </Tooltip>

        {authenticated && (
          <Tooltip delay={250}>
            <Tooltip.Trigger>
              <Button
                size="sm"
                variant="tertiary"
                className="h-8 gap-1.5 px-2.5 text-xs font-medium"
                onPress={onLock}
                aria-label={t.lockTooltip}
              >
                <Lock className="size-3.5" />
                <span className="hidden md:inline">{t.lock}</span>
              </Button>
            </Tooltip.Trigger>
            <Tooltip.Content placement="bottom">
              <p className="text-xs">{t.lockTooltip}</p>
            </Tooltip.Content>
          </Tooltip>
        )}
      </div>
    </header>
  );
}
