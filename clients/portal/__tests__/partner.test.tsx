import "@testing-library/jest-dom";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";

import PartnerApplicationPage from "@/app/partner/[appId]/page";

const ME = { sub: "partner-1", name: "Demo Broker", tid: "t1", roles: ["Broker"] };

const okRes = (data: unknown) =>
  Promise.resolve({
    ok: true,
    status: 200,
    json: () => Promise.resolve(data),
  } as unknown as Response);

describe("partner application page", () => {
  it("requests a preapproval letter through the narrow partner route", async () => {
    const calls: { url: string; init?: RequestInit }[] = [];
    let letterRequested = false;
    global.fetch = jest.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = typeof input === "string" ? input : input.toString();
      calls.push({ url, init });
      if (url === "/auth/me") return okRes(ME);
      if (url.endsWith("/preapproval-letters")) {
        letterRequested = true;
        return okRes({ docId: "doc-1", deduplicated: false });
      }
      if (url.endsWith("/documents")) {
        return okRes(
          letterRequested
            ? [
                {
                  docId: "doc-1",
                  applicationId: "app-1",
                  kind: "preapproval-letter",
                  packageName: "preapproval-letter-app-1",
                  status: "pending",
                  filename: null,
                  error: null,
                  createdUtc: "2026-01-01",
                  completedUtc: null,
                },
              ]
            : [],
        );
      }
      if (url.endsWith("/conditions")) return okRes([]);
      if (url.endsWith("/uploads")) return okRes([]);
      if (url.includes("/applications/app-1")) {
        return okRes({
          id: "app-1",
          status: "submitted",
          pipelineStep: "Validate",
          currentVersion: 2,
          submittedUtc: "2026-01-01T00:00:00Z",
          loanAmount: "318000",
        });
      }
      return okRes({});
    }) as jest.Mock;

    await act(async () =>
      render(
        <PartnerApplicationPage
          params={Promise.resolve({ appId: "app-1" })}
        />,
      ),
    );

    expect(
      await screen.findByRole("heading", { name: "Application app-1" }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(/Letters you request/),
    ).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Request letter" }));

    await waitFor(() =>
      expect(
        calls.some(
          (c) =>
            c.url ===
              "/bff/api/tenants/t1/applications/app-1/preapproval-letters" &&
            c.init?.method === "POST",
        ),
      ).toBeTruthy(),
    );
    expect(await screen.findByText("Pre-approval letter")).toBeInTheDocument();
    expect(screen.getByText("Preparing…")).toBeInTheDocument();
  });
});
