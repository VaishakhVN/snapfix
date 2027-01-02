import type { StockMovement } from "../../api/client";
import { formatMoney } from "../../money";

const MOVEMENT_LABELS: Record<string, string> = {
  Receipt: "Received",
  AdjustIn: "Counted up",
  AdjustOut: "Counted down",
  WriteOff: "Written off",
  Reserve: "Reserved",
  Release: "Reservation released",
  Consume: "Used",
  Return: "Returned",
  Waive: "Shortage waived",
};

/** What a movement did, in the shop's words. One this screen does not know is shown as the server names it. */
export function movementLabel(kind: string): string {
  return MOVEMENT_LABELS[kind] ?? kind;
}

/** Who made a movement. Only SnapFix's own fill has nobody behind it. */
export function movementActor(movement: StockMovement): string {
  if (movement.actorEmail) return movement.actorEmail;
  return movement.kind === "Reserve" ? "SnapFix" : "Unknown";
}

/** An amount of the stock, rounded only here: the server keeps four decimals. */
export function amountText(amount: number | string, currency: string, locale: string): string {
  return formatMoney(String(amount), currency, locale);
}

const QUANTITY = /^\d{1,7}$/;
const MAX_QUANTITY = 1_000_000;

/** A whole number of units, or null. The server judges it again. */
export function parseQuantity(text: string): number | null {
  const trimmed = text.trim();
  const quantity = QUANTITY.test(trimmed) ? Number(trimmed) : 0;
  return quantity >= 1 && quantity <= MAX_QUANTITY ? quantity : null;
}

/** A reorder level: null when the field is empty, undefined when it is not a whole number. */
export function parseReorderLevel(text: string): number | null | undefined {
  const trimmed = text.trim();
  if (trimmed === "") return null;
  return QUANTITY.test(trimmed) ? Number(trimmed) : undefined;
}

/** The parts whose SKU or name contains the text, whatever its case. */
export function matching<T extends { readonly sku: string; readonly name: string }>(parts: readonly T[], text: string): T[] {
  const wanted = text.trim().toLowerCase();
  return parts.filter(({ sku, name }) => `${sku}\n${name}`.toLowerCase().includes(wanted));
}
