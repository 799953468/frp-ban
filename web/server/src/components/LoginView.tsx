import { Alert, Button, Card, Description, Input, Label, TextField } from "@heroui/react";
import { Eye, EyeOff, GlobeLock, LockKeyhole, Shield, ShieldCheck, SlidersHorizontal } from "lucide-react";
import { type FormEvent, useState } from "react";
import { getDict, type Lang } from "../lib/i18n";

interface LoginViewProps {
  lang: Lang;
  error: string;
  loading: boolean;
  onUnlock: (token: string) => Promise<void>;
}

export function LoginView({ lang, error, loading, onUnlock }: LoginViewProps) {
  const t = getDict(lang);
  const [token, setToken] = useState("");
  const [revealed, setRevealed] = useState(false);

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (!token.trim() || loading) return;
    const submitted = token;
    setToken("");
    await onUnlock(submitted);
  };

  return (
    <div className="login-mesh flex min-h-[calc(100dvh-56px)] items-center justify-center p-4 sm:p-8">
      <div className="grid w-full max-w-4xl grid-cols-1 gap-6 lg:grid-cols-12 lg:items-center">
        {/* Left Feature Pitch */}
        <div className="flex flex-col gap-6 lg:col-span-6 lg:pr-4">
          <div className="flex items-center gap-3">
            <div className="flex size-11 items-center justify-center rounded-2xl bg-accent text-accent-foreground shadow-md shadow-accent/25">
              <Shield className="size-5.5" strokeWidth={2.2} />
            </div>
            <div>
              <h1 className="text-2xl font-bold tracking-tight text-foreground">{t.loginHeading}</h1>
              <p className="text-xs font-medium text-muted">frp-ban Server · Protocol 2.0</p>
            </div>
          </div>

          <p className="text-sm leading-relaxed text-muted">{t.loginSubtitle}</p>

          <div className="grid gap-3">
            <div className="flex items-start gap-3 rounded-xl border border-border/80 bg-surface/80 p-3.5 backdrop-blur-sm">
              <span className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-sky-500/12 text-sky-600 dark:text-sky-400">
                <GlobeLock className="size-4" />
              </span>
              <div className="min-w-0">
                <div className="text-[13px] font-semibold text-foreground">{t.loginCapShared}</div>
                <p className="mt-0.5 text-xs leading-relaxed text-muted">{t.loginCapSharedDesc}</p>
              </div>
            </div>

            <div className="flex items-start gap-3 rounded-xl border border-border/80 bg-surface/80 p-3.5 backdrop-blur-sm">
              <span className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-violet-500/12 text-violet-600 dark:text-violet-400">
                <SlidersHorizontal className="size-4" />
              </span>
              <div className="min-w-0">
                <div className="text-[13px] font-semibold text-foreground">{t.loginCapManual}</div>
                <p className="mt-0.5 text-xs leading-relaxed text-muted">{t.loginCapManualDesc}</p>
              </div>
            </div>

            <div className="flex items-start gap-3 rounded-xl border border-border/80 bg-surface/80 p-3.5 backdrop-blur-sm">
              <span className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-emerald-500/12 text-emerald-600 dark:text-emerald-400">
                <ShieldCheck className="size-4" />
              </span>
              <div className="min-w-0">
                <div className="text-[13px] font-semibold text-foreground">{t.loginCapExempt}</div>
                <p className="mt-0.5 text-xs leading-relaxed text-muted">{t.loginCapExemptDesc}</p>
              </div>
            </div>
          </div>
        </div>

        {/* Right Unlock Card (generous padding matching client) */}
        <Card className="gap-5 border border-border/90 p-6 shadow-lg sm:p-8 lg:col-span-6">
          <Card.Header className="gap-1.5 p-0">
            <Card.Title className="flex items-center gap-2 text-lg font-semibold">
              <LockKeyhole className="size-4.5 text-accent" />
              <span>{t.loginButton}</span>
            </Card.Title>
            <Card.Description className="text-xs leading-relaxed">{t.loginTokenHint}</Card.Description>
          </Card.Header>
          <Card.Content className="p-0">
            <form onSubmit={handleSubmit} className="flex flex-col gap-5">
              <TextField
                name="token"
                value={token}
                onChange={setToken}
                isRequired
                isDisabled={loading}
                className="w-full"
              >
                <Label className="text-xs font-medium">{t.loginTokenLabel}</Label>
                <div className="relative flex items-center">
                  <Input
                    type={revealed ? "text" : "password"}
                    minLength={32}
                    maxLength={256}
                    autoComplete="off"
                    spellCheck={false}
                    autoFocus
                    placeholder={t.loginTokenPlaceholder}
                    className="w-full border border-border bg-background/70 pr-10 font-mono text-xs shadow-none"
                  />
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    isIconOnly
                    className="absolute right-1 size-7 text-muted"
                    onPress={() => setRevealed((prev) => !prev)}
                    aria-label={revealed ? "Hide token" : "Show token"}
                  >
                    {revealed ? <EyeOff className="size-3.5" /> : <Eye className="size-3.5" />}
                  </Button>
                </div>
                <Description className="text-[11px]">{t.loginTransportTip}</Description>
              </TextField>

              {error && (
                <Alert status="danger" className="text-xs">
                  <Alert.Indicator />
                  <Alert.Content>
                    <Alert.Description>{error}</Alert.Description>
                  </Alert.Content>
                </Alert>
              )}

              <Button
                type="submit"
                variant="primary"
                fullWidth
                isPending={loading}
                isDisabled={loading || token.trim().length < 1}
                className="h-10 font-semibold"
              >
                {loading ? t.loginUnlocking : t.loginButton}
              </Button>
            </form>
          </Card.Content>
        </Card>
      </div>
    </div>
  );
}
