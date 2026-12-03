import { decimalPlaces, exact, formatMoney, parseAmount, toLocaleText } from "./money";

// Read from disk, so the test fails if the server's list changes. Vitest runs in web/.
const { readFileSync } = await vi.importActual<{ readFileSync: (path: string, encoding: string) => string }>("node:fs");
const serverCurrencies = readFileSync("../src/SnapFix.Api/Modules/Shops/Domain/SupportedCurrencies.cs", "utf8");

describe("decimalPlaces", () => {
  it.each([
    ["NoDecimals", 0, 16],
    ["TwoDecimals", 2, 132],
    ["ThreeDecimals", 3, 7],
  ])("matches the server's %s currencies", (group, decimals, count) => {
    const block = new RegExp(`const string ${group} =([^;]*);`).exec(serverCurrencies)?.[1] ?? "";
    const codes = block.match(/[A-Z]{3}/g) ?? [];

    expect(codes).toHaveLength(count);
    expect(codes.filter((code) => decimalPlaces(code) !== decimals)).toEqual([]);
  });
});

describe("parseAmount", () => {
  it.each([
    ["49,90", "de-DE", "EUR", "49.90"],
    ["49.90", "en-US", "USD", "49.90"],
    ["49,9", "fr-FR", "EUR", "49.9"],
    [" 50 ", "en-US", "USD", "50"],
    ["0", "en-US", "USD", "0"],
    ["007", "en-US", "USD", "7"],
    ["0,05", "de-DE", "EUR", "0.05"],
    ["5000", "ja-JP", "JPY", "5000"],
    ["1,234", "de-DE", "KWD", "1.234"],
    ["999999999.99", "en-US", "USD", "999999999.99"],
    ["999999999,999", "de-DE", "KWD", "999999999.999"],
    ["٤٩٫٩٠", "ar-EG", "EGP", "49.90"],
    ["0.10", "en-US", "IQD", "0.10"], // three decimals in ISO 4217, whatever the browser thinks
  ])("reads %j in %s as an exact %s string", (text, locale, currency, amount) => {
    expect(parseAmount(text, locale, currency)).toEqual({ amount });
  });

  it.each([
    ["49.90", "de-DE", "EUR"], // the other locale's decimal separator
    ["49,90", "en-US", "USD"], // dropping the comma would make it 4990
    ["1.500", "de-DE", "EUR"], // 1500 or 1.5?
    ["1,500", "en-US", "USD"],
    ["1.500,00", "de-DE", "EUR"],
    ["1 500", "fr-FR", "EUR"],
    ["€50", "de-DE", "EUR"],
    ["-5", "en-US", "USD"],
    ["+5", "en-US", "USD"],
    ["1e3", "en-US", "USD"],
    [".5", "en-US", "USD"],
    ["5.", "en-US", "USD"],
    ["1.2.3", "en-US", "USD"],
    ["", "en-US", "USD"],
    ["NaN", "en-US", "USD"],
  ])("refuses %j in %s instead of guessing", (text, locale, currency) => {
    expect(parseAmount(text, locale, currency)).toEqual({ error: expect.stringContaining("Enter an amount such as") });
  });

  it.each([
    ["49,905", "de-DE", "EUR", "EUR has at most 2 decimals. Nothing was rounded."],
    ["49.900", "en-US", "USD", "USD has at most 2 decimals. Nothing was rounded."], // even when it would round cleanly
    ["50.0", "en-US", "JPY", "JPY has no decimals. Nothing was rounded."],
    ["1.2345", "en-US", "KWD", "KWD has at most 3 decimals. Nothing was rounded."],
    ["1000000000", "en-US", "USD", "Enter an amount below 1000000000."],
  ])("refuses %j %s %s without rounding", (text, locale, currency, error) => {
    expect(parseAmount(text, locale, currency)).toEqual({ error });
  });
});

describe("amounts", () => {
  it.each(["en-US", "de-DE", "fr-FR", "de-CH", "ar-EG", "hi-IN", "ja-JP"])("survive editing unchanged in %s", (locale) => {
    for (const amount of ["0.00", "49.90", "0.10", "999999999.99"]) {
      expect(parseAmount(toLocaleText(amount, locale), locale, "EUR")).toEqual({ amount });
    }
  });

  it("compare exactly, however they are written", () => {
    expect(exact("50")).toBe(exact("50.00"));
    expect(exact("0.1")).toBe(exact("0.100"));
    expect(exact("999999999.999")).toBeGreaterThan(exact("999999999.99"));
    expect(exact("9")).toBeLessThan(exact("10"));
  });

  it("are shown at the currency's own decimals", () => {
    const plain = (text: string) => text.replace(/\s/g, " ");
    expect(plain(formatMoney("49.90", "EUR", "de-DE"))).toBe("49,90 €");
    expect(formatMoney("5000", "JPY", "en-US")).toBe("¥5,000");
    expect(plain(formatMoney("1.500", "IQD", "en-US"))).toBe("IQD 1.500");
    expect(formatMoney("999999999.99", "USD", "en-US")).toBe("$999,999,999.99");
  });
});
