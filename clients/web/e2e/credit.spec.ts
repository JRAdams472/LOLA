import { expect, test, type Page } from "@playwright/test";

// Serial — shares the mutable demo tenant with the other specs.
test.describe.configure({ mode: "serial" });

async function seedDraft(page: Page) {
  const created = await page.request.post(
    "/bff/api/tenants/demo/applications",
    { data: {} },
  );
  expect(created.ok()).toBeTruthy();
  const { id } = await created.json();
  const patched = await page.request.patch(
    `/bff/api/tenants/demo/applications/${id}`,
    {
      data: {
        patch: {
          "party[0].role": "borrower",
          "party[0].first_name": "Grace",
          "party[0].last_name": "Hopper",
          "party[0].ssn": `5${Date.now().toString().slice(-8)}`,
          "party[0].dob": "1980-06-15",
          "party[0].address[0].street": "42 Main St",
          "party[0].address[0].city": "Springfield",
          "party[0].address[0].state": "IL",
          "party[0].address[0].zip": "62701",
          "subject_property.street": "1 Elm Ave",
          "subject_property.city": "Springfield",
          "subject_property.state": "IL",
          "subject_property.zip": "62702",
          "subject_property.est_value": "350000",
          loan_purpose: "purchase",
          loan_amount: "300000",
        },
      },
    },
  );
  expect(patched.ok()).toBeTruthy();
  return id as string;
}

test("order → merged report renders → AVM lands in the doc → lineage grows", async ({
  page,
}) => {
  const id = await seedDraft(page);
  await page.goto(`/loans/${id}`);

  // —— Empty state: clean, never invented values.
  await page.getByRole("tab", { name: "Credit" }).click();
  await expect(page.getByTestId("credit-panel")).toBeVisible();
  await expect(page.getByTestId("credit-empty")).toBeVisible();
  await expect(page.getByTestId("avm-empty")).toBeVisible();

  // —— Order tri-merge — stub adapter completes synchronously; the
  // outbox drain is async, so everything downstream is a wait-for.
  await page.getByTestId("order-credit").click();
  await expect(page.getByTestId("rep-score")).toBeVisible({ timeout: 20000 });

  // —— Per-bureau scores render with bureau labels.
  await expect(page.getByTestId("bureau-scores")).toBeVisible();
  await expect(page.getByTestId("score-transunion")).toBeVisible();
  await expect(page.getByTestId("score-experian")).toBeVisible();

  // —— Merged tradelines render: multi-bureau lineage on the shared
  // account, single-bureau origin on the unique one.
  await expect(page.getByTestId("merged-tradelines")).toBeVisible();
  // Merged creditor picks one bureau's spelling — match the prefix.
  const capBureaus = page.locator(
    '[data-testid^="tradeline-bureaus-CAPITAL ONE"]',
  );
  await expect(capBureaus).toContainText("+");
  await expect(
    page.getByTestId("tradeline-bureaus-SYNTHETIC STUDENT LOAN"),
  ).toHaveText("experian");

  // —— Masked identifiers only — no 9+ digit sequences anywhere.
  const panelText = await page.getByTestId("credit-panel").innerText();
  expect(panelText).not.toMatch(/\d{9,}/);

  // —— Reconciled liabilities landed in the doc: the tri-merge-sourced
  // unmatched tradelines append with provenance. Cross-check via the
  // REST posture the workspace field reads.
  const creditGet = await page.request.get(
    `/bff/api/tenants/demo/applications/${id}/credit`,
  );
  expect(creditGet.ok()).toBeTruthy();
  const posture = await creditGet.json();
  expect(posture.latest.lates30).toBeGreaterThanOrEqual(0);
  expect(posture.tradelines.length).toBeGreaterThanOrEqual(2);

  // —— Order AVM — value renders on the card.
  await page.getByTestId("order-avm").click();
  await expect(page.getByTestId("avm-value")).toBeVisible({ timeout: 20000 });
  await expect(page.getByTestId("avm-confidence")).toBeVisible();

  // —— AVM cross-check: the completion normalized avm.value into the
  // application document itself.
  const docGet = await page.request.get(
    `/bff/api/tenants/demo/applications/${id}`,
  );
  expect(docGet.ok()).toBeTruthy();
  const docBody = await docGet.json();
  const docText = JSON.stringify(docBody);
  expect(docText).toContain("avm");

  // —— Repeat order with an UNCHANGED file dedupes on request_hash —
  // vendor idempotency by design, lineage stays at 1.
  const dedupe = await page.request.post(
    `/bff/api/tenants/demo/applications/${id}/credit/order`,
  );
  expect(dedupe.ok()).toBeTruthy();
  const dedupeBody = await dedupe.json();
  expect(dedupeBody.deduplicated).toBe(true);

  // —— MPE-324: but ordering HARD after soft on the same unchanged
  // file must NOT dedupe — the pull type is payload data, so the
  // idempotency hash differs.
  const hardOrder = await page.request.post(
    `/bff/api/tenants/demo/applications/${id}/credit/order`,
    { data: { pullType: "hard" } },
  );
  expect(hardOrder.ok()).toBeTruthy();
  const hardBody = await hardOrder.json();
  expect(hardBody.deduplicated).toBe(false);

  // —— Re-order after a data change — a genuinely new order: the
  // payload hash differs, so append-only lineage grows, never
  // overwrites. The order AFFORDANCE is already proven above; this
  // leg exercises lineage semantics through the same endpoint.
  const move = await page.request.patch(
    `/bff/api/tenants/demo/applications/${id}`,
    { data: { patch: { "party[0].address[0].zip": "62703" } } },
  );
  expect(move.ok()).toBeTruthy();
  const reorder = await page.request.post(
    `/bff/api/tenants/demo/applications/${id}/credit/order`,
  );
  expect(reorder.ok()).toBeTruthy();
  const reorderBody = await reorder.json();
  expect(reorderBody.deduplicated).toBe(false);
  await expect
    .poll(
      async () => {
        const res = await page.request.get(
          `/bff/api/tenants/demo/applications/${id}/credit`,
        );
        const body = await res.json();
        return body.lineage.length;
      },
      { timeout: 20000 },
    )
    .toBeGreaterThanOrEqual(3);
});
