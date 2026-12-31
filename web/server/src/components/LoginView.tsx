import { ConsoleLoginShell } from "@frp-ban/shared";
import { GlobeLock, ShieldCheck, SlidersHorizontal } from "lucide-react";
import { getDict, type Lang } from "../lib/i18n";

interface LoginViewProps {
  lang: Lang;
  error: string;
  loading: boolean;
  onUnlock: (token: string) => Promise<void>;
}

export function LoginView({ lang, error, loading, onUnlock }: LoginViewProps) {
  const t = getDict(lang);

  return (
    <ConsoleLoginShell
      heading={t.loginHeading}
      protocolSubtitle="frp-ban Server · Protocol 2.0"
      subtitle={t.loginSubtitle}
      capabilities={[
        {
          icon: <GlobeLock className="size-4" />,
          iconBgClass: "bg-sky-500/12 text-sky-600 dark:text-sky-400",
          title: t.loginCapShared,
          description: t.loginCapSharedDesc,
        },
        {
          icon: <SlidersHorizontal className="size-4" />,
          iconBgClass: "bg-violet-500/12 text-violet-600 dark:text-violet-400",
          title: t.loginCapManual,
          description: t.loginCapManualDesc,
        },
        {
          icon: <ShieldCheck className="size-4" />,
          iconBgClass: "bg-emerald-500/12 text-emerald-600 dark:text-emerald-400",
          title: t.loginCapExempt,
          description: t.loginCapExemptDesc,
        },
      ]}
      cardTitle={t.loginButton}
      tokenHint={t.loginTokenHint}
      tokenLabel={t.loginTokenLabel}
      tokenPlaceholder={t.loginTokenPlaceholder}
      transportTip={t.loginTransportTip}
      submitLabel={t.loginButton}
      submittingLabel={t.loginUnlocking}
      error={error}
      loading={loading}
      onUnlock={onUnlock}
    />
  );
}
