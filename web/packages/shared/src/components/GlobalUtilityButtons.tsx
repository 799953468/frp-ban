import { Button, Tooltip } from "@heroui/react";
import { Languages, Lock, Moon, Sun } from "lucide-react";
import type { ThemeMode } from "../time";

export interface GlobalUtilityButtonsProps {
  authenticated: boolean;
  langToggleLabel: string;
  langTooltip: string;
  theme: ThemeMode;
  themeLightTooltip: string;
  themeDarkTooltip: string;
  lockLabel: string;
  lockTooltip: string;
  onToggleLang: () => void;
  onToggleTheme: () => void;
  onLock: () => void;
}

export function GlobalUtilityButtons({
  authenticated,
  langToggleLabel,
  langTooltip,
  theme,
  themeLightTooltip,
  themeDarkTooltip,
  lockLabel,
  lockTooltip,
  onToggleLang,
  onToggleTheme,
  onLock,
}: GlobalUtilityButtonsProps) {
  const themeTip = theme === "dark" ? themeLightTooltip : themeDarkTooltip;

  return (
    <>
      <Tooltip delay={250}>
        <Tooltip.Trigger>
          <Button
            size="sm"
            variant="tertiary"
            className="h-8 min-w-0 gap-1.5 px-2.5 text-xs font-semibold"
            onPress={onToggleLang}
            aria-label={langTooltip}
          >
            <Languages className="size-3.5" />
            <span>{langToggleLabel}</span>
          </Button>
        </Tooltip.Trigger>
        <Tooltip.Content placement="bottom">
          <p className="text-xs">{langTooltip}</p>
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
            aria-label={themeTip}
          >
            {theme === "dark" ? <Sun className="size-4" /> : <Moon className="size-4" />}
          </Button>
        </Tooltip.Trigger>
        <Tooltip.Content placement="bottom">
          <p className="text-xs">{themeTip}</p>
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
              aria-label={lockTooltip}
            >
              <Lock className="size-3.5" />
              <span className="hidden md:inline">{lockLabel}</span>
            </Button>
          </Tooltip.Trigger>
          <Tooltip.Content placement="bottom">
            <p className="text-xs">{lockTooltip}</p>
          </Tooltip.Content>
        </Tooltip>
      )}
    </>
  );
}
