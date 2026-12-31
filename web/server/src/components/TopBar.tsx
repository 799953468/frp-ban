import { GlobalUtilityButtons } from "@frp-ban/shared";
import { Button, Chip } from "@heroui/react";
import { Plus, Radio, Shield } from "lucide-react";
import { getDict, type Lang } from "../lib/i18n";
import type { ThemeMode } from "../lib/prefs";

interface TopBarProps {
  authenticated: boolean;
  activeCount: number;
  onlineNodesCount: number;
  lang: Lang;
  onToggleLang: () => void;
  theme: ThemeMode;
  onToggleTheme: () => void;
  onOpenAddBan: () => void;
  onLock: () => void;
}

export function TopBar({
  authenticated,
  activeCount,
  onlineNodesCount,
  lang,
  onToggleLang,
  theme,
  onToggleTheme,
  onOpenAddBan,
  onLock,
}: TopBarProps) {
  const t = getDict(lang);

  return (
    <header className="sticky top-0 z-30 flex h-14 shrink-0 items-center justify-between gap-3 border-b border-border bg-surface/90 px-4 backdrop-blur-md">
      <a
        href="./"
        className="flex shrink-0 items-center gap-2.5 rounded-lg px-1 py-0.5 text-foreground no-underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-accent"
        aria-label="frp-ban server home"
      >
        <span className="flex size-8 items-center justify-center rounded-lg bg-accent/15 text-accent ring-1 ring-accent/25">
          <Shield className="size-4.5" strokeWidth={2.2} />
        </span>
        <span className="text-[15px] font-bold tracking-tight">frp-ban</span>
        <Chip size="sm" variant="soft" color="accent" className="h-5 px-2 text-[11px] font-semibold">
          {t.serverRole}
        </Chip>
        {authenticated && (
          <Chip size="sm" variant="soft" color="default" className="hidden h-5 px-2 font-mono text-[11px] sm:inline-flex">
            {activeCount.toLocaleString()}
          </Chip>
        )}
      </a>

      <div className="flex shrink-0 items-center gap-2">
        {authenticated && (
          <>
            <Chip
              size="sm"
              variant="soft"
              color={onlineNodesCount > 0 ? "success" : "default"}
              className="hidden h-8 items-center gap-1.5 px-2.5 text-xs md:inline-flex"
            >
              <Radio className="size-3.5" />
              <span className="font-semibold">
                {t.kpiOnlineNodes} {onlineNodesCount}
              </span>
            </Chip>
            <Button
              size="sm"
              variant="primary"
              className="h-8 gap-1.5 px-3 text-xs font-semibold"
              onPress={onOpenAddBan}
            >
              <Plus className="size-3.5" />
              <span>{t.addBan}</span>
            </Button>
          </>
        )}

        <GlobalUtilityButtons
          authenticated={authenticated}
          langToggleLabel={t.langToggle}
          langTooltip={t.langTooltip}
          theme={theme}
          themeLightTooltip={t.themeLight}
          themeDarkTooltip={t.themeDark}
          lockLabel={t.lock}
          lockTooltip={t.lockTooltip}
          onToggleLang={onToggleLang}
          onToggleTheme={onToggleTheme}
          onLock={onLock}
        />
      </div>
    </header>
  );
}
