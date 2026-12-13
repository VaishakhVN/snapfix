import { useState } from "react";
import type { PricingTerms } from "../../api/client";
import { Refusal } from "../workOrders/WorkOrderActions";
import { usePricingTerms, useSavePricingTerms } from "./pricingTerms";

const TAX_MODES: readonly { readonly value: string; readonly label: string }[] = [
  { value: "Exclusive", label: "Added to the price" },
  { value: "Inclusive", label: "Included in the price" },
  { value: "None", label: "No tax" },
];

/**
 * The owner's tax terms for estimates (ADR 0026). Staff are shown no form. A change names the version it was based on, and the
 * server refuses it when the terms moved since, or when a value is not allowed; those reasons are shown here.
 */
export function PricingTermsForm() {
  const terms = usePricingTerms();
  if (terms.isPending) return <p role="status">Loading the pricing terms…</p>;
  if (terms.isError || terms.data === undefined) return <p role="alert">Could not load the pricing terms.</p>;
  return <PricingTermsEditor key={terms.data.pricingVersion} terms={terms.data} />;
}

/** The generated type allows the rate as a number or a string; the server sends basis points as a number. */
function ratePercent(basisPoints: PricingTerms["taxRateBasisPoints"]): number {
  return Number(basisPoints ?? 0) / 100;
}

function describeTerms(terms: PricingTerms): string {
  if (!terms.configured || terms.taxMode === null) return "No pricing terms are set yet.";
  const mode = TAX_MODES.find((candidate) => candidate.value === terms.taxMode)?.label ?? terms.taxMode;
  if (terms.taxMode === "None") return `${mode}.`;
  return `${terms.taxLabel ?? ""}, ${mode.toLowerCase()}, at ${ratePercent(terms.taxRateBasisPoints)} percent.`;
}

function PricingTermsEditor({ terms }: { readonly terms: PricingTerms }) {
  const save = useSavePricingTerms();
  const [taxMode, setTaxMode] = useState(terms.taxMode ?? "None");
  const [rate, setRate] = useState(terms.taxRateBasisPoints === null ? "0" : String(ratePercent(terms.taxRateBasisPoints)));
  const [label, setLabel] = useState(terms.taxLabel ?? "");

  return (
    <section className="card" aria-labelledby="pricing-title">
      <h2 id="pricing-title">Pricing terms</h2>
      <p>{describeTerms(terms)}</p>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          save.mutate({
            version: terms.pricingVersion,
            taxMode,
            taxRateBasisPoints: Math.round(Number(rate) * 100),
            taxLabel: label,
          });
        }}
      >
        <label htmlFor="pricing-tax-mode">Tax</label>
        <select id="pricing-tax-mode" value={taxMode} onChange={(event) => setTaxMode(event.target.value)}>
          {TAX_MODES.map((mode) => (
            <option key={mode.value} value={mode.value}>
              {mode.label}
            </option>
          ))}
        </select>
        <label htmlFor="pricing-rate">Tax rate, percent</label>
        <input id="pricing-rate" inputMode="decimal" value={rate} onChange={(event) => setRate(event.target.value)} />
        <label htmlFor="pricing-label">Tax name</label>
        <input id="pricing-label" value={label} onChange={(event) => setLabel(event.target.value)} />
        <button type="submit" disabled={save.isPending}>
          Save pricing terms
        </button>
        <Refusal error={save.error} />
      </form>
    </section>
  );
}
