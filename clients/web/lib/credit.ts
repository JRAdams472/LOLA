"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { apiPost, gql } from "@/lib/api";

/// ——— Credit/AVM posture (M26 P3) ——————————————————————————————————
/// Reads ride GraphQL over the same staff-scoped handlers as REST —
/// null for non-staff. Orders POST through the BFF; completion is
/// asynchronous (outbox drain), so hooks poll while the tab is active
/// (M25 P3 lesson). Account identifiers arrive masked at the source —
/// the normalized model never carries full account numbers (invariant
/// 8 is structural here, not cosmetic).

export interface BureauScore {
  bureau: string;
  score: number | null;
  model: string | null;
}

export interface MergedTradeline {
  creditor: string;
  accountMask: string | null;
  type: string;
  balance: number | null;
  monthlyPayment: number | null;
  status: string | null;
  bureaus: string[];
  mergeStatus: string;
  lates30: number;
  lates60: number;
  lates90: number;
}

export interface CreditSummary {
  reportId: string;
  bureausCount: number;
  representativeScore: number | null;
  representativeModel: string | null;
  lates30: number;
  lates60: number;
  lates90: number;
  pullType: string;
  createdUtc: string | null;
}

export interface CreditReport {
  latest: CreditSummary | null;
  lineage: {
    reportId: string;
    bureausCount: number;
    representativeScore: number | null;
    representativeModel: string | null;
    pullType: string;
    createdUtc: string | null;
  }[];
  scores: BureauScore[];
  tradelines: MergedTradeline[];
}

export interface AvmReport {
  latest: {
    resultId: string;
    value: number | null;
    confidence: number | null;
    valuationDate: string | null;
    model: string | null;
    createdUtc: string | null;
  } | null;
  lineage: {
    resultId: string;
    value: number | null;
    confidence: number | null;
    valuationDate: string | null;
    createdUtc: string | null;
  }[];
}

const APP = (t: string, a: string) => `/api/tenants/${t}/applications/${a}`;

export function useCredit(
  tid: string | null | undefined,
  appId: string,
  enabled = true,
) {
  return useQuery({
    queryKey: ["credit", tid, appId],
    enabled: !!tid && !!appId && enabled,
    refetchInterval: 3000,
    queryFn: () =>
      gql<{ credit: CreditReport | null }>(
        `query Credit($t: String!, $id: String!) {
          credit(tenantId: $t, appId: $id) {
            latest {
              reportId bureausCount representativeScore
              representativeModel lates30 lates60 lates90 pullType createdUtc
            }
            lineage {
              reportId bureausCount representativeScore
              representativeModel pullType createdUtc
            }
            scores { bureau score model }
            tradelines {
              creditor accountMask type balance monthlyPayment
              status bureaus mergeStatus lates30 lates60 lates90
            }
          }
        }`,
        { t: tid, id: appId },
      ).then((d) => d.credit),
  });
}

export function useAvm(
  tid: string | null | undefined,
  appId: string,
  enabled = true,
) {
  return useQuery({
    queryKey: ["avm", tid, appId],
    enabled: !!tid && !!appId && enabled,
    refetchInterval: 3000,
    queryFn: () =>
      gql<{ avm: AvmReport | null }>(
        `query Avm($t: String!, $id: String!) {
          avm(tenantId: $t, appId: $id) {
            latest {
              resultId value confidence valuationDate model createdUtc
            }
            lineage {
              resultId value confidence valuationDate createdUtc
            }
          }
        }`,
        { t: tid, id: appId },
      ).then((d) => d.avm),
  });
}

export function useOrderCredit(tid: string | null | undefined, appId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (pullType: "soft" | "hard") =>
      apiPost(`${APP(tid!, appId)}/credit/order`, { pullType }),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: ["credit", tid, appId] });
    },
  });
}

export function useOrderAvm(tid: string | null | undefined, appId: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => apiPost(`${APP(tid!, appId)}/avm/order`),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: ["avm", tid, appId] });
    },
  });
}
