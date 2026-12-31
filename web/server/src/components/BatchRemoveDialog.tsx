import { Alert, AlertDialog, Button, Chip } from "@heroui/react";
import { getDict, type Lang } from "../lib/i18n";

interface BatchRemoveDialogProps {
  lang: Lang;
  ips: string[];
  isOpen: boolean;
  removing: boolean;
  error: string;
  onClose: () => void;
  onConfirm: () => Promise<void>;
}

export function BatchRemoveDialog({
  lang,
  ips,
  isOpen,
  removing,
  error,
  onClose,
  onConfirm,
}: BatchRemoveDialogProps) {
  const t = getDict(lang);
  const preview = ips.slice(0, 12);
  const overflow = ips.length - preview.length;

  return (
    <AlertDialog.Backdrop
      variant="blur"
      isOpen={isOpen}
      isDismissable={!removing}
      isKeyboardDismissDisabled={removing}
      onOpenChange={(open) => {
        if (!open && !removing) onClose();
      }}
    >
      <AlertDialog.Container>
        <AlertDialog.Dialog className="w-full sm:max-w-[480px]">
          <AlertDialog.CloseTrigger />
          <AlertDialog.Header>
            <AlertDialog.Icon status="danger" />
            <AlertDialog.Heading>{t.batchRemoveTitle(ips.length)}</AlertDialog.Heading>
          </AlertDialog.Header>

          <AlertDialog.Body className="flex flex-col gap-3">
            <p className="text-sm leading-relaxed text-muted">{t.batchRemoveDesc(ips.length)}</p>

            <div className="flex max-h-40 flex-wrap gap-1.5 overflow-y-auto rounded-xl border border-border bg-surface-secondary/60 p-3">
              {preview.map((ip) => (
                <Chip key={ip} size="sm" variant="soft" color="default" className="h-6 font-mono text-xs">
                  {ip}
                </Chip>
              ))}
              {overflow > 0 && (
                <Chip size="sm" variant="soft" color="accent" className="h-6 font-mono text-xs">
                  +{overflow}
                </Chip>
              )}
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
              onPress={() => void onConfirm()}
            >
              {removing ? t.removing : t.batchUnban}
            </Button>
          </AlertDialog.Footer>
        </AlertDialog.Dialog>
      </AlertDialog.Container>
    </AlertDialog.Backdrop>
  );
}
