# Pre-pilot review

What must be reviewed and decided before a real customer uses SnapFix in the pilot shop (M6 Part B). Each item records
what the product does **now**. Nothing here changes until its review is done and the owner approves the change: the
current wording and the detector's behaviour stay as they are.

The counter cannot be turned on outside Development and Testing before this review. It starts only with
`Counter:HazardWordingReviewed` set (ADR 0013), and the production stack also sets `Counter__Enabled: "false"`.

## Safety at the counter

### 1. The customer-facing safety questions
- **Now.** The counter tablet asks three yes/no questions, with no answer chosen for the customer
  (`web/src/features/counter/CounterScreens.tsx`, `QUESTIONS`):
  1. "Right now, is there smoke, fire, sparks, a burning smell, hissing or extreme heat?"
  2. "Is the battery swollen, damaged or overheating?"
  3. "Has the device been wet, or had any liquid on it?"
- **Why it needs review.** They are worded from the API's descriptions of the three answers (`CounterIntakeRequest`).
  No qualified person has reviewed them for customers.
- **To decide.** The wording, and whether three questions are enough.

### 2. The handoff text names an "automated assistant"
- **Now.** A hazard at the counter shows the approved text from `Handoffs.BeforeModel` (ADR 0006), as it is. The battery
  text, for example, ends: "This automated assistant is passing your message to the shop’s staff."
- **Why it needs review.** No assistant runs at the counter (ADR 0013): the customer is using a form. The text was
  approved for the simulated messaging channel.
- **To decide.** Whether the counter gets its own approved texts, or the shared texts change. This is the owner's
  decision. The text is approved wording (CLAUDE.md), so it is not edited before then.

### 3. "Battery drains fast" is handed to staff
- **Now.** Observed in the counter's end-to-end test (M6 PR 2). A customer who typed "Battery drains fast" as the
  problem, and answered "No" to all three questions, was handed to staff with the battery hazard text. The detector's
  battery rule (`HazardDetector`, `Battery()`) matches any mention of a battery, lithium, a power bank, overheating or
  "hot". It does not tell a swelling battery from one that drains.
- **Why it needs review.** This errs on the side of caution: no hazard is missed, but common battery repairs cannot be
  booked at the counter, and staff must take each one over.
- **To decide.** Whether the cautious behaviour stays for the pilot, or the rule changes. A change to the detector would
  need its own approval, with tests for every hazard it must still catch.

## Already waiting (carried from M6)
- **A qualified review of all hazard wording** before any customer outside the test environment sees it (ADR 0006,
  ADR 0013). Items 1–3 are part of it. Setting `Counter:HazardWordingReviewed` records that it was done.
- **Tax presentation of estimates.** The tablet shows customers estimates, and it is not settled whether they include tax
  in the pilot's country.
- **Retention, export and erasure.** Whether they are required before go-live in the pilot shop's country is the owner's
  decision.
