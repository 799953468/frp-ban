import {
  Alert,
  Button,
  Description,
  Input,
  Label,
  ListBox,
  Modal,
  Select,
  TextArea,
  TextField,
} from "@heroui/react";
import { ShieldBan } from "lucide-react";
import { type FormEvent, useEffect, useState } from "react";
import { formatDuration, getDict, type Lang } from "../lib/i18n";
import type { CreateBanRequest } from "../types/api";

interface AddBanModalProps {
  lang: Lang;
  isOpen: boolean;
  defaultBanDurationSeconds: number;
  submitting: boolean;
  error: string;
  onClose: () => void;
  onSubmit: (payload: CreateBanRequest) => Promise<boolean>;
}

export function AddBanModal({
  lang,
  isOpen,
  defaultBanDurationSeconds,
  submitting,
  error,
  onClose,
  onSubmit,
}: AddBanModalProps) {
  const t = getDict(lang);
  const [ip, setIp] = useState("");
  const [durationPreset, setDurationPreset] = useState("default");
  const [customSeconds, setCustomSeconds] = useState("3600");
  const [reason, setReason] = useState("");
  const [localError, setLocalError] = useState("");

  useEffect(() => {
    if (isOpen) {
      setIp("");
      setDurationPreset("default");
      setCustomSeconds("3600");
      setReason("");
      setLocalError("");
    }
  }, [isOpen]);

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const trimmedIp = ip.trim();
    const trimmedReason = reason.trim();
    if (!trimmedIp || !trimmedReason) {
      setLocalError(t.invalidFields);
      return;
    }

    const payload: CreateBanRequest = { ip: trimmedIp, reason: trimmedReason };
    if (durationPreset === "custom") {
      if (!/^\d+$/.test(customSeconds.trim())) {
        setLocalError(t.invalidCustomSeconds);
        return;
      }
      const parsed = Number.parseInt(customSeconds.trim(), 10);
      if (!Number.isSafeInteger(parsed) || parsed < 1 || parsed > 2147483647) {
        setLocalError(t.invalidCustomSeconds);
        return;
      }
      payload.durationSeconds = parsed;
    } else if (durationPreset !== "default") {
      payload.durationSeconds = Number.parseInt(durationPreset, 10);
    }

    setLocalError("");
    const ok = await onSubmit(payload);
    if (ok) onClose();
  };

  const displayError = localError || error;
  const defaultLabel = t.durDefault(formatDuration(defaultBanDurationSeconds, lang));

  return (
    <Modal.Backdrop
      variant="blur"
      isOpen={isOpen}
      onOpenChange={(open) => {
        if (!open && !submitting) onClose();
      }}
    >
      <Modal.Container>
        <Modal.Dialog className="w-full sm:max-w-[500px]">
          <Modal.CloseTrigger />
          <Modal.Header className="gap-1 pb-2">
            <Modal.Heading className="flex items-center gap-2 text-base font-bold">
              <span className="flex size-7 items-center justify-center rounded-lg bg-accent/15 text-accent">
                <ShieldBan className="size-4" />
              </span>
              <span>{t.addModalTitle}</span>
            </Modal.Heading>
            <p className="text-xs leading-relaxed text-muted">{t.addModalHint}</p>
          </Modal.Header>

          <form onSubmit={handleSubmit}>
            <Modal.Body className="flex flex-col gap-4 py-3">
              <TextField
                name="ip"
                value={ip}
                onChange={setIp}
                isRequired
                isDisabled={submitting}
                className="w-full"
              >
                <Label className="text-xs font-medium">{t.ipLabel}</Label>
                <Input
                  maxLength={64}
                  autoComplete="off"
                  spellCheck={false}
                  autoFocus
                  placeholder={t.ipPlaceholder}
                  className="w-full border border-border bg-background/70 font-mono text-sm shadow-none"
                />
              </TextField>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <Select
                  aria-label={t.durationLabel}
                  value={durationPreset}
                  onChange={(val) => setDurationPreset(String(val ?? "default"))}
                  isDisabled={submitting}
                  className={durationPreset === "custom" ? "w-full" : "sm:col-span-2"}
                >
                  <Label className="text-xs font-medium">{t.durationLabel}</Label>
                  <Select.Trigger className="h-9 border border-border bg-background/70 text-sm shadow-none">
                    <Select.Value />
                    <Select.Indicator />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="default" textValue={defaultLabel}>
                        {defaultLabel}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="900" textValue={t.dur15m}>
                        {t.dur15m}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="3600" textValue={t.dur1h}>
                        {t.dur1h}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="86400" textValue={t.dur24h}>
                        {t.dur24h}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="604800" textValue={t.dur7d}>
                        {t.dur7d}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="2592000" textValue={t.dur30d}>
                        {t.dur30d}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="0" textValue={t.durPermanent}>
                        {t.durPermanent}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                      <ListBox.Item id="custom" textValue={t.durCustom}>
                        {t.durCustom}
                        <ListBox.ItemIndicator />
                      </ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>

                {durationPreset === "custom" && (
                  <TextField
                    name="customSeconds"
                    value={customSeconds}
                    onChange={setCustomSeconds}
                    isRequired
                    isDisabled={submitting}
                    className="w-full"
                  >
                    <Label className="text-xs font-medium">{t.customSecondsLabel}</Label>
                    <Input
                      type="number"
                      min={1}
                      max={2147483647}
                      step={1}
                      className="h-9 w-full border border-border bg-background/70 font-mono text-sm shadow-none"
                    />
                    <Description className="text-[11px]">{t.customSecondsHint}</Description>
                  </TextField>
                )}
              </div>

              <div className="flex flex-col gap-1.5">
                <label htmlFor="add-ban-reason" className="text-xs font-medium text-foreground">
                  {t.reasonLabel}
                </label>
                <TextArea
                  id="add-ban-reason"
                  value={reason}
                  onChange={(e) => setReason(e.target.value)}
                  rows={3}
                  maxLength={1024}
                  required
                  disabled={submitting}
                  placeholder={t.reasonPlaceholder}
                  className="w-full border border-border bg-background/70 text-sm shadow-none"
                />
              </div>

              {displayError && (
                <Alert status="danger" className="text-xs">
                  <Alert.Indicator />
                  <Alert.Content>
                    <Alert.Description>{displayError}</Alert.Description>
                  </Alert.Content>
                </Alert>
              )}
            </Modal.Body>

            <Modal.Footer className="flex items-center justify-end gap-2 pt-2">
              <Button type="button" variant="tertiary" isDisabled={submitting} onPress={onClose}>
                {t.cancel}
              </Button>
              <Button type="submit" variant="primary" isPending={submitting} isDisabled={submitting}>
                {submitting ? t.saving : t.confirmAdd}
              </Button>
            </Modal.Footer>
          </form>
        </Modal.Dialog>
      </Modal.Container>
    </Modal.Backdrop>
  );
}
