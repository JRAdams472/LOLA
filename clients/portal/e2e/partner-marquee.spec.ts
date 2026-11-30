import { expect, test, type Browser, type Page } from "@playwright/test";

const OFFICER_BASE = process.env.E2E_OFFICER_BASE_URL ?? "http://localhost:3200";
const ADMIN_EMAIL = process.env.E2E_ADMIN_EMAIL ?? "admin@lola.dev";
const ADMIN_PASSWORD = process.env.E2E_ADMIN_PASSWORD ?? "lola-admin-dev";
const OFFICER_EMAIL = process.env.E2E_OFFICER_EMAIL ?? "officer@lola.dev";
const OFFICER_PASSWORD = process.env.E2E_OFFICER_PASSWORD ?? "lola-officer-dev";
const TENANT = process.env.E2E_TENANT ?? "demo";
const PARTNER_PASSWORD = "partner-dev-password-12";
const FRESH = { cookies: [], origins: [] };

const PDF_BYTES = Buffer.from(
  "%PDF-1.4\nPartner supplied supporting document\n" +
    "1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n" +
    "trailer<</Root 1 0 R>>\n%%EOF\n",
);

interface PartnerIdentity {
  email: string;
  displayName: string;
  role: "Broker" | "Realtor";
  org: string;
}

async function consoleLogin(
  browser: Browser,
  email: string,
  password: string,
): Promise<Page> {
  const context = await browser.newContext({ storageState: FRESH });
  const page = await context.newPage();
  await page.goto(OFFICER_BASE);
  await expect(page).toHaveURL(/account\/login/);
  await page.fill('input[name="org"]', TENANT);
  await page.fill('input[name="email"]', email);
  await page.fill('input[name="password"]', password);
  await page.click('button[type="submit"]');
  await page.waitForURL(
    (url) => url.origin === OFFICER_BASE && url.pathname === "/",
    { timeout: 30_000 },
  );
  return page;
}

async function inviteAndLoginPartner(
  browser: Browser,
  admin: Page,
  identity: PartnerIdentity,
): Promise<Page> {
  const invite = await admin.request.post(
    `${OFFICER_BASE}/bff/api/admin/tenants/${TENANT}/partner-invites`,
    {
      data: {
        email: identity.email,
        role: identity.role,
        org: identity.org,
      },
    },
  );
  expect(invite.status()).toBe(201);
  const { inviteUrl } = await invite.json();

  const context = await browser.newContext({ storageState: FRESH });
  const page = await context.newPage();
  await page.goto(inviteUrl);
  await expect(
    page.getByRole("heading", { name: "Set up your account" }),
  ).toBeVisible();
  await page.fill("#displayName", identity.displayName);
  await page.fill("#password", PARTNER_PASSWORD);
  await page.fill("#confirm", PARTNER_PASSWORD);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(
    page.getByRole("heading", { name: "Account created" }),
  ).toBeVisible();

  await page.getByRole("link", { name: "Sign in" }).click();
  await expect(page).toHaveURL(/account\/login/);
  await page.fill('input[name="org"]', TENANT);
  await page.fill('input[name="email"]', identity.email);
  await page.fill('input[name="password"]', PARTNER_PASSWORD);
  await page.click('button[type="submit"]');
  await expect(
    page.getByRole("heading", { name: "Partner portal" }),
  ).toBeVisible({ timeout: 30_000 });
  return page;
}

async function createApplication(officer: Page, borrowerLast: string) {
  const created = await officer.request.post(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications`,
    { data: {} },
  );
  expect(created.ok()).toBeTruthy();
  const { id } = await created.json();
  const patched = await officer.request.patch(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${id}`,
    {
      data: {
        patch: {
          "party[0].role": "borrower",
          "party[0].first_name": "Live",
          "party[0].last_name": borrowerLast,
          "party[0].ssn": `000${Date.now().toString().slice(-6)}`,
          "party[0].dob": "1988-02-03",
          "party[0].employment[0].monthly_income": "9100",
          loan_amount: "318000",
          "loan.base_amount": "318000",
          loan_purpose: "purchase",
        },
      },
    },
  );
  expect(patched.ok()).toBeTruthy();
  return id as string;
}

async function userIdFor(staff: Page, email: string) {
  const users = await staff.request.get(
    `${OFFICER_BASE}/bff/api/admin/tenants/${TENANT}/users`,
  );
  expect(users.ok()).toBeTruthy();
  const rows = await users.json();
  const row = rows.find((u: { email?: string }) => u.email === email);
  expect(row, `user row for ${email}`).toBeTruthy();
  return row.id as string;
}

async function linkPartner(officer: Page, appId: string, partnerId: string) {
  const linked = await officer.request.put(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${appId}` +
      `/partners/${partnerId}`,
    { data: {} },
  );
  expect(linked.ok()).toBeTruthy();
}

async function waitForLetter(partner: Page, appId: string) {
  const url = `/bff/api/tenants/${TENANT}/applications/${appId}/documents`;
  let docId: string | undefined;
  await expect
    .poll(
      async () => {
        const res = await partner.request.get(url);
        if (!res.ok()) return "request-failed";
        const rows = await res.json();
        const row = rows.find(
          (d: { kind?: string }) => d.kind === "preapproval-letter",
        );
        docId = row?.docId;
        return row?.status;
      },
      { timeout: 90_000, intervals: [1_000, 2_000, 3_000] },
    )
    .toBe("completed");
  expect(docId).toBeTruthy();
  return docId as string;
}

test("M19 live partner marquee — broker end-to-end, realtor variant, revoke closure", async ({
  browser,
}) => {
  test.setTimeout(180_000);
  const stamp = Date.now().toString(36);
  const admin = await consoleLogin(browser, ADMIN_EMAIL, ADMIN_PASSWORD);
  const officer = await consoleLogin(browser, OFFICER_EMAIL, OFFICER_PASSWORD);
  const brokerIdentity: PartnerIdentity = {
    email: `live-broker-${stamp}@example.test`,
    displayName: "Live Demo Broker",
    role: "Broker",
    org: `Live TPO ${stamp}`,
  };
  const realtorIdentity: PartnerIdentity = {
    email: `live-realtor-${stamp}@example.test`,
    displayName: "Live Demo Realtor",
    role: "Realtor",
    org: `Live Realty ${stamp}`,
  };

  const broker = await inviteAndLoginPartner(browser, admin, brokerIdentity);
  const brokerId = await userIdFor(officer, brokerIdentity.email);
  const linkedApp = await createApplication(officer, `Broker${stamp}`);
  const unlinkedApp = await createApplication(officer, `Other${stamp}`);

  // Before any link, the partner's server-scoped list is empty and the
  // detail route is closed.
  const before = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications?page=1&pageSize=100`,
  );
  expect(before.ok()).toBeTruthy();
  expect((await before.json()).items).toEqual([]);
  const closedBefore = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}`,
  );
  expect(closedBefore.status()).toBe(403);

  await linkPartner(officer, linkedApp, brokerId);
  await broker.goto("/partner");
  await expect(broker.getByText(linkedApp)).toBeVisible();
  await expect(broker.getByText(unlinkedApp)).toHaveCount(0);

  const listed = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications?page=1&pageSize=100`,
  );
  const ids = (await listed.json()).items.map((a: { id: string }) => a.id);
  expect(ids).toEqual([linkedApp]);

  // Linked detail is the allowlisted metadata projection: useful loan
  // metadata, but never the seeded PII or staff payload shape.
  const detail = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}`,
  );
  expect(detail.ok()).toBeTruthy();
  const detailBody = JSON.stringify(await detail.json());
  expect(detailBody).toContain("318000");
  expect(detailBody).not.toContain("party");
  expect(detailBody).not.toContain("ssn");
  expect(detailBody).not.toContain("9100");
  const cross = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${unlinkedApp}`,
  );
  expect(cross.status()).toBe(403);

  // A staff-owned vault row exists on the same app; the partner registry
  // still exposes only the partner's own upload.
  const staffUpload = await officer.request.post(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${linkedApp}` +
      "/uploads?classification=other",
    {
      multipart: {
        file: {
          name: "staff-only.pdf",
          mimeType: "application/pdf",
          buffer: PDF_BYTES,
        },
      },
    },
  );
  expect(staffUpload.status()).toBe(202);
  const partnerUpload = await broker.request.post(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}` +
      "/uploads?classification=other",
    {
      multipart: {
        file: {
          name: "partner-support.pdf",
          mimeType: "application/pdf",
          buffer: PDF_BYTES,
        },
      },
    },
  );
  expect(partnerUpload.status()).toBe(202);
  const uploadsUrl =
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}/uploads`;
  await expect
    .poll(
      async () => {
        const res = await broker.request.get(uploadsUrl);
        if (!res.ok()) return "request-failed";
        const rows = await res.json();
        return rows.map((r: { filename?: string }) => r.filename).join(",");
      },
      { timeout: 60_000, intervals: [1_000, 2_000] },
    )
    .toBe("partner-support.pdf");

  // Partner letter generation rides the narrow preapproval channel only;
  // the document completes through the live ISPPr adapter, and download
  // is a fresh capability redirect rather than document bytes.
  const letter = await broker.request.post(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}` +
      "/preapproval-letters",
    {
      data: {
        expiresUtc: new Date(Date.now() + 45 * 86_400_000).toISOString(),
      },
    },
  );
  expect(letter.ok()).toBeTruthy();
  const docId = await waitForLetter(broker, linkedApp);
  const docs = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}/documents`,
  );
  expect(
    (await docs.json()).every(
      (d: { kind?: string }) => d.kind === "preapproval-letter",
    ),
  ).toBeTruthy();
  const download = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}` +
      `/documents/${docId}/download`,
    { maxRedirects: 0 },
  );
  expect(download.status()).toBe(302);
  expect(download.headers()["location"]).toMatch(/sig=|x-amz-signature/i);

  // Staff readback: audit and the loan-event spine both carry the
  // explicit external actor prefix for the partner trigger.
  const audit = await officer.request.get(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${linkedApp}/audit`,
  );
  expect(audit.ok()).toBeTruthy();
  const auditRows = await audit.json();
  expect(
    auditRows.some(
      (a: { action?: string; actor?: string }) =>
        a.action === "preapproval_requested" &&
        a.actor === `partner:${brokerId}`,
    ),
  ).toBeTruthy();
  const events = await officer.request.get(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${linkedApp}/events`,
  );
  expect(events.ok()).toBeTruthy();
  const eventRows = await events.json();
  expect(
    eventRows.some(
      (e: { eventKind?: string; actor?: string }) =>
        e.eventKind === "preapproval_requested" &&
        e.actor === `partner:${brokerId}`,
    ),
  ).toBeTruthy();

  // Realtor variant: same invite/accept/link/scoping model under the
  // second external role, with org attribution visible to staff.
  const realtor = await inviteAndLoginPartner(browser, admin, realtorIdentity);
  const realtorId = await userIdFor(officer, realtorIdentity.email);
  const realtorApp = await createApplication(officer, `Realtor${stamp}`);
  await linkPartner(officer, realtorApp, realtorId);
  await realtor.goto("/partner");
  await expect(realtor.getByText(realtorApp)).toBeVisible();
  const realtorUsers = await admin.request.get(
    `${OFFICER_BASE}/bff/api/admin/tenants/${TENANT}/users`,
  );
  const realtorRow = (await realtorUsers.json()).find(
    (u: { email?: string }) => u.email === realtorIdentity.email,
  );
  expect(realtorRow.orgName).toBe(realtorIdentity.org);
  expect(realtorRow.roles).toContain("Realtor");

  // Unlink closes both variants immediately.
  const unlinkBroker = await officer.request.delete(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${linkedApp}` +
      `/partners/${brokerId}`,
  );
  expect(unlinkBroker.ok()).toBeTruthy();
  const afterBroker = await broker.request.get(
    `/bff/api/tenants/${TENANT}/applications/${linkedApp}`,
  );
  expect(afterBroker.status()).toBe(403);
  const unlinkRealtor = await officer.request.delete(
    `${OFFICER_BASE}/bff/api/tenants/${TENANT}/applications/${realtorApp}` +
      `/partners/${realtorId}`,
  );
  expect(unlinkRealtor.ok()).toBeTruthy();
  const afterRealtor = await realtor.request.get(
    `/bff/api/tenants/${TENANT}/applications/${realtorApp}`,
  );
  expect(afterRealtor.status()).toBe(403);

  await broker.context().close();
  await realtor.context().close();
  await officer.context().close();
  await admin.context().close();
});
