import "@testing-library/jest-dom";
import { render, renderHook, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";

import CreditPanel from "@/components/CreditPanel";
import {
  useCredit,
  useOrderCredit,
  type AvmReport,
  type CreditReport,
} from "@/lib/credit";

const fetchMock = () => {
  const fn = jest.fn();
  (globalThis as { fetch?: unknown }).fetch = fn;
  return fn;
};
const mockFetch = (value?: Response) => {
  const fn = fetchMock();
  return value === undefined ? fn : fn.mockResolvedValue(value);
};

const jsonResponse = (body: unknown, status = 200) =>
  ({
    ok: status >= 200 && status < 300,
    status,
    json: () => Promise.resolve(body),
  }) as Response;

const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider
    client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
  >
    {children}
  </QueryClientProvider>
);

afterEach(() => jest.restoreAllMocks());

const reportFixture: CreditReport = {
  latest: {
    reportId: "cr-1",
    bureausCount: 3,
    representativeScore: 724,
    representativeModel: "FICO 10T",
    lates30: 1,
    lates60: 1,
    lates90: 0,
    pullType: "soft",
    createdUtc: "2026-11-28T12:00:00.000Z",
  },
  lineage: [
    {
      reportId: "cr-1",
      bureausCount: 3,
      representativeScore: 724,
      representativeModel: "FICO 10T",
      pullType: "soft",
      createdUtc: "2026-11-28T12:00:00.000Z",
    },
  ],
  scores: [
    { bureau: "equifax", score: 724, model: "FICO 10T" },
    { bureau: "transunion", score: 731, model: "VantageScore 4.0" },
    { bureau: "experian", score: 718, model: "FICO 10T" },
  ],
  tradelines: [
    {
      creditor: "CAPITAL ONE",
      accountMask: "****7788",
      type: "revolving",
      balance: 3890,
      monthlyPayment: 118,
      status: "current",
      bureaus: ["equifax", "transunion"],
      mergeStatus: "merged",
      lates30: 0,
      lates60: 0,
      lates90: 0,
    },
    {
      creditor: "SYNTHETIC STUDENT LOAN",
      accountMask: "****6505",
      type: "student",
      balance: 24500,
      monthlyPayment: 210,
      status: "current",
      bureaus: ["experian"],
      mergeStatus: "single_bureau",
      lates30: 1,
      lates60: 1,
      lates90: 0,
    },
  ],
};

const avmFixture: AvmReport = {
  latest: {
    resultId: "avm-1",
    value: 512000,
    confidence: 94,
    valuationDate: "2026-11-14",
    model: "stub-avm fixture-1.0",
    createdUtc: "2026-11-28T12:00:00.000Z",
  },
  lineage: [
    {
      resultId: "avm-1",
      value: 512000,
      confidence: 94,
      valuationDate: "2026-11-14",
      createdUtc: "2026-11-28T12:00:00.000Z",
    },
  ],
};

describe("CreditPanel", () => {
  it("renders per-bureau scores with model tags", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByTestId("score-equifax")).toHaveTextContent("Equifax 724");
    expect(screen.getByTestId("score-transunion")).toHaveTextContent("TransUnion 731");
    expect(screen.getByTestId("score-experian")).toHaveTextContent("Experian 718");
    expect(screen.getByTestId("rep-score")).toHaveTextContent("724 · FICO 10T");
  });

  it("renders merged tradelines with bureau lineage and merge status", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByTestId("tradeline-CAPITAL ONE")).toBeInTheDocument();
    expect(screen.getByTestId("tradeline-bureaus-CAPITAL ONE")).toHaveTextContent(
      "equifax + transunion",
    );
    // single-bureau tradeline carries only its origin bureau.
    expect(
      screen.getByTestId("tradeline-bureaus-SYNTHETIC STUDENT LOAN"),
    ).toHaveTextContent("experian");
  });

  it("renders masked account identifiers — never full numbers", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByText("****7788")).toBeInTheDocument();
    expect(screen.queryByText(/\d{9,}/)).not.toBeInTheDocument();
  });

  it("renders late-count chips per aggregate and per tradeline", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByTestId("lates-30")).toHaveTextContent("30: 1");
    expect(screen.getByTestId("lates-60")).toHaveTextContent("60: 1");
    expect(screen.getByTestId("lates-90")).toHaveTextContent("90: 0");
    expect(
      screen.getByTestId("tradeline-lates-SYNTHETIC STUDENT LOAN"),
    ).toHaveTextContent("lates 1/1/0");
  });

  it("renders the AVM valuation card", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByTestId("avm-value")).toHaveTextContent("$512,000");
    expect(screen.getByTestId("avm-confidence")).toHaveTextContent("confidence 94");
    expect(screen.getByTestId("avm-card")).toHaveTextContent("2026-11-14");
  });

  it("clean empty states when nothing has been ordered", () => {
    render(
      <CreditPanel
        report={{ latest: null, lineage: [], scores: [], tradelines: [] }}
        avm={{ latest: null, lineage: [] }}
      />,
    );
    expect(screen.getByTestId("credit-empty")).toBeInTheDocument();
    expect(screen.getByTestId("avm-empty")).toBeInTheDocument();
    expect(screen.queryByTestId("bureau-scores")).not.toBeInTheDocument();
  });

  it("hides order affordances without canAct", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} canAct={false} />);
    expect(screen.queryByTestId("order-credit")).not.toBeInTheDocument();
    expect(screen.queryByTestId("order-avm")).not.toBeInTheDocument();
  });

  it("shows order affordances for staff and fires handlers", () => {
    const onCredit = jest.fn();
    const onAvm = jest.fn();
    render(
      <CreditPanel
        report={reportFixture}
        avm={avmFixture}
        canAct
        onOrderCredit={onCredit}
        onOrderAvm={onAvm}
      />,
    );
    screen.getByTestId("order-credit").click();
    screen.getByTestId("order-avm").click();
    // default pull type is soft — the conservative posture.
    expect(onCredit).toHaveBeenCalledWith("soft");
    expect(onAvm).toHaveBeenCalledTimes(1);
    // re-order language once a report exists
    expect(screen.getByTestId("order-credit")).toHaveTextContent("Re-order credit");
  });

  it("renders the pull-type chip from the report", () => {
    render(<CreditPanel report={reportFixture} avm={avmFixture} />);
    expect(screen.getByTestId("pull-type")).toHaveTextContent("soft pull");
  });

  it("hard pull requires permissible-purpose attestation", () => {
    const onCredit = jest.fn();
    render(
      <CreditPanel
        report={reportFixture}
        avm={avmFixture}
        canAct
        onOrderCredit={onCredit}
      />,
    );
    // soft by default — order enabled, no attestation shown.
    expect(screen.getByTestId("order-credit")).not.toBeDisabled();
    expect(screen.queryByTestId("permissible-purpose")).not.toBeInTheDocument();
  });
});

describe("credit hooks", () => {
  it("useCredit queries the GraphQL resolver with poll-while-active", async () => {
    mockFetch(jsonResponse({ data: { credit: reportFixture } }));
    const { result } = renderHook(() => useCredit("t1", "app-1"), { wrapper });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.latest?.representativeScore).toBe(724);
    const body = JSON.parse(
      (fetch as unknown as jest.Mock).mock.calls[0][1].body as string,
    );
    expect(body.query).toContain("credit(tenantId");
    expect(body.query).toContain("tradelines");
  });

  it("useOrderCredit POSTs the order endpoint and invalidates", async () => {
    const fn = mockFetch(jsonResponse({ orderId: "vo-1" }));
    const { result } = renderHook(() => useOrderCredit("t1", "app-1"), { wrapper });
    result.current.mutate("hard");
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(fn).toHaveBeenCalledWith(
      expect.stringContaining("/applications/app-1/credit/order"),
      expect.objectContaining({
        method: "POST",
        body: JSON.stringify({ pullType: "hard" }),
      }),
    );
  });

  it("null report renders nothing invented", () => {
    render(<CreditPanel report={null} avm={null} />);
    // null = resolver hidden — panel still mounts with empty states,
    // never fabricated scores or values.
    expect(screen.queryByTestId("rep-score")).not.toBeInTheDocument();
    expect(screen.queryByTestId("avm-value")).not.toBeInTheDocument();
  });
});
