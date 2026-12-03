/**
 * Prices as the shop's locale writes them, and as exact decimal strings for the API. Amounts are handled as
 * text throughout, never as floating-point numbers, and nothing is ever rounded.
 */

/**
 * ISO 4217 decimal places, as in SupportedCurrencies on the server (a test compares the two). The browser's
 * own data is not used: it follows everyday usage and disagrees for currencies such as IQD and HUF.
 */
const NO_DECIMALS = "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX VND VUV XAF XOF XPF".split(" ");
const THREE_DECIMALS = "BHD IQD JOD KWD LYD OMR TND".split(" ");

export function decimalPlaces(currency: string): number {
  if (NO_DECIMALS.includes(currency)) return 0;
  return THREE_DECIMALS.includes(currency) ? 3 : 2;
}

const MAX_WHOLE_DIGITS = 9;

interface Separators {
  decimal: string;
  digits: readonly string[];
}

function separators(locale: string): Separators {
  let formatter: Intl.NumberFormat;
  try {
    formatter = new Intl.NumberFormat(locale, { useGrouping: false });
  } catch {
    formatter = new Intl.NumberFormat("en", { useGrouping: false });
  }
  const decimal = formatter.formatToParts(1.5).find((part) => part.type === "decimal")?.value ?? ".";
  return { decimal, digits: Array.from({ length: 10 }, (_, digit) => formatter.format(digit)) };
}

/** An example amount, so the expected separator is visible. */
export function exampleAmount(currency: string, locale: string): string {
  const decimals = decimalPlaces(currency);
  return toLocaleText(decimals === 0 ? "49" : `49.${"90".padEnd(decimals, "0")}`, locale);
}

/** A decimal string from the API as text to edit, for example "49.90" as "49,90". */
export function toLocaleText(amount: string, locale: string): string {
  return amount.replace(".", separators(locale).decimal);
}

export type ParsedAmount = { amount: string } | { error: string };

/**
 * Reads an amount typed in the shop's locale as an exact decimal string. Thousands separators are refused:
 * "1.500" means different amounts in different places, and guessing could change a price.
 */
export function parseAmount(text: string, locale: string, currency: string): ParsedAmount {
  const { decimal, digits } = separators(locale);
  const decimals = decimalPlaces(currency);
  const ascii = Array.from(text.trim(), (character) => {
    const digit = digits.indexOf(character);
    return digit >= 0 ? String(digit) : character;
  }).join("");

  const parts = ascii.split(decimal);
  const [whole = "", fraction] = parts;
  const isNumber = parts.length <= 2 && /^\d+$/.test(whole) && (fraction === undefined || /^\d+$/.test(fraction));
  if (!isNumber) {
    return {
      error: `Enter an amount such as ${exampleAmount(currency, locale)}, without a currency sign or thousands separators.`,
    };
  }

  if (fraction !== undefined && fraction.length > decimals) {
    return {
      error:
        decimals === 0
          ? `${currency} has no decimals. Nothing was rounded.`
          : `${currency} has at most ${decimals} decimals. Nothing was rounded.`,
    };
  }

  const significant = whole.replace(/^0+(?=\d)/, "");
  if (significant.length > MAX_WHOLE_DIGITS) {
    return { error: `Enter an amount below ${"1".padEnd(MAX_WHOLE_DIGITS + 1, "0")}.` };
  }
  return { amount: fraction === undefined ? significant : `${significant}.${fraction}` };
}

/** An exact value for comparing amounts that may be written differently, such as "50" and "50.00". */
export function exact(amount: string): bigint {
  const [whole = "0", fraction = ""] = amount.split(".");
  return BigInt(whole + fraction.padEnd(3, "0"));
}

/** A decimal string with its currency, at exactly the currency's decimals. */
export function formatMoney(amount: string, currency: string, locale: string): string {
  const decimals = decimalPlaces(currency);
  const options: Intl.NumberFormatOptions = {
    style: "currency",
    currency,
    minimumFractionDigits: decimals,
    maximumFractionDigits: decimals,
  };
  // Twelve significant digits at most, which a number holds exactly enough to show them all.
  const value = Number(amount);
  try {
    return new Intl.NumberFormat(locale, options).format(value);
  } catch {
    return `${currency} ${amount}`;
  }
}
