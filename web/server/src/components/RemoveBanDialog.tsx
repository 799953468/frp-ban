import { Alert, AlertDialog, Button } from "@heroui/react";
import { getDict, type Lang } from "../lib/i18n";
import type { BanEntry } from "../types/api";

interface RemoveBanDialogProps {
  lang: Lang;
  target: BanEntry | null;
  removing: boolean;
  error: string;
  onClose: () => void;
  onConfirm: (ip: string) => Promise<void>;
}

export function RemoveBanDialog({
  lang,
  target,
  removing,
  error,
  onClose,
  onConfirm,
}: RemoveBanDialogProps) {
  const t = getDict(lang);

  return (
    <AlertDialog.Backdrop
      variant="blur"
      isOpen={target !== null}
      isDismissable={!removing}
      isKeyboardDismissDisabled={removing}
      onOpenChange={(open) => {
        if (!open && !removing) onClose();
      }}
    >
      <AlertDialog.Container>
        <AlertDialog.Dialog className="w-full sm:max-w-[440px]">
          <AlertDialog.CloseTrigger />
          {target && (
            <>
              <AlertDialog.Header>
                <AlertDialog.Icon status="danger" />
                <AlertDialog.Heading>{t.removeTitle}</AlertDialog.Heading>
              </AlertDialog.Header>

              <AlertDialog.Body className="flex flex-col gap-3">
                <p className="text-sm leading-relaxed text-muted">{t.removeDesc(target.ip)}</p>

                <div className="rounded-xl border border-border bg-surface-secondary/60 p-3">
                  <div className="font-mono text-sm font-bold text-foreground">{target.ip}</div>
                  <div className="mt-1 text-xs text-muted">
                    {t.removeReasonLabel}：{target.reason}
                  </div>
                </div>

                {error && (
                  <Alert status="danger" className="text-xs">
                    <Alert.Indicator />
                    <Alert.Content>
                      <Alert.Description>{error}</Alert.Description>
                    </Alert.Content>
                  </Alert>
                )}
              </AlertDialog.Body>

              <AlertDialog.Footer className="flex items-center justify-end gap-2">
                <Button variant="tertiary" isDisabled={removing} onPress={onClose}>
                  {t.cancel}
                </Button>
                <Button
                  variant="danger"
                  isPending={removing}
                  isDisabled={removing}
                  onPress={() => void onConfirm(target.ip)}
                >
                  {removing ? t.removing : t.confirmRemove}
                </Button>
              </AlertDialog.Footer>
            </>
          )}
        </AlertDialog.Dialog>
      </AlertDialog.Container>
    </AlertDialog.Backdrop>
  );
}
