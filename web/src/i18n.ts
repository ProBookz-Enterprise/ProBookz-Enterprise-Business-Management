/*
 * Words, numbers and dates. Screens call t("key"); the text is in locales/en.ts.
 * The interface language never changes an amount, a date, a permission or what is sent to the API: the API always gets
 * plain numbers and yyyy-mm-dd dates.
 *
 * Only English is released. Arabic (and any other language) needs the customer's decision PB-Q49 and checked translations.
 * "x-long" and "x-rtl" are test languages for finding cut-off text and left/right mistakes; they exist only in development.
 */
import { en, type Key } from "./locales/en";

export type Locale = "en" | "x-long" | "x-rtl";
type Params = Record<string, string | number>;

const TEST_LOCALES: Locale[] = import.meta.env.DEV || import.meta.env.VITE_TEST_LOCALES === "1" ? ["x-long", "x-rtl"] : [];
const wanted = (() => { try { return new URLSearchParams(location.search).get("lang"); } catch { return null; } })();
export const locale: Locale = TEST_LOCALES.includes(wanted as Locale) ? (wanted as Locale) : "en";
export const direction: "ltr" | "rtl" = locale === "x-rtl" ? "rtl" : "ltr";

/** Latin digits always: amounts must look the same on screen, on paper and in the bank. */
const NUMBERS = "en-AE-u-nu-latn";
const DATES = "en-GB-u-nu-latn";
const plural = new Intl.PluralRules("en");

const accents: Record<string, string> = { a: "á", e: "é", i: "í", o: "ó", u: "ú", A: "Á", E: "É", I: "Í", O: "Ó", U: "Ú" };
/** Marks the text and makes it about 40% longer, as a real translation can be. */
const pseudo = (s: string) => {
  const marked = s.split(/(\{\w+\})/).map((p) => (p.startsWith("{") ? p : p.replace(/[aeiouAEIOU]/g, (c) => accents[c]))).join("");
  return `[${marked}${"·".repeat(Math.ceil(s.length * 0.4))}]`;
};

/** Text for a key. {name} is replaced by params.name; a key with a "_one" version uses it when params.n is 1. */
export function t(key: Key, params?: Params): string {
  const one = `${key}_one` as Key;
  let s: string = params && typeof params.n === "number" && one in en && plural.select(params.n) === "one" ? en[one] : en[key];
  if (locale !== "en") s = pseudo(s);
  return params ? s.replace(/\{(\w+)\}/g, (all, k: string) => (k in params ? String(params[k]) : all)) : s;
}

const amount = new Intl.NumberFormat(NUMBERS, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export const formatAmount = (n: number) => amount.format(n);
export const formatDate = (d: Date, o: Intl.DateTimeFormatOptions) => d.toLocaleDateString(DATES, o);
export const formatDateTime = (d: Date) => d.toLocaleString(DATES, { dateStyle: "medium", timeStyle: "short" });

export function applyLocale() {
  document.documentElement.lang = "en";
  document.documentElement.dir = direction;
}
