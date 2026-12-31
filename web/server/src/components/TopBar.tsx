import { Button, Chip, Tooltip } from "@heroui/react";
import { Languages, Lock, Moon, Plus, Shield, Sun } from "lucide-react";
import { getDict, type Lang } from "../lib/i18n";
import type { ThemeMode } from "../lib/prefs";

interface TopBarProps {
  authenticated: boolean;
  activeCount: number;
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
      {/* Brand */}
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

      {/* Right Global Controls */}
      <div className="flex shrink-0 items-center gap-2">
        {authenticated && (
          <Button
            size="sm"
            variant="primary"
            className="h-8 gap-1.5 px-3 text-xs font-semibold"
            onPress={onOpenAddBan}
          >
            <Plus className="size-3.5" />
            <span>{t.addBan}</span>
          </Button>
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
