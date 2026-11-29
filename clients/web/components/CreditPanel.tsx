import { useState } from "react";

import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Checkbox from "@mui/material/Checkbox";
import Chip from "@mui/material/Chip";
import FormControlLabel from "@mui/material/FormControlLabel";
import MenuItem from "@mui/material/MenuItem";
import Select from "@mui/material/Select";
import Tooltip from "@mui/material/Tooltip";
import Typography from "@mui/material/Typography";

import type { AvmReport, CreditReport, MergedTradeline } from "@/lib/credit";

const BUREAU_LABEL: Record<string, string> = {
  equifax: "Equifax",
  transunion: "TransUnion",
  experian: "Experian",
};

function money(v: number | null): string {
  return v === null ? "—" : `$${v.toLocaleString("en-US", { maximumFractionDigits: 0 })}`;
}

function LatesChip({ label, count }: { label: string; count: number }) {
  return (
    <Tooltip title={`${label}-day late events (24-month lookback)`} arrow>
      <Chip
        size="small"
        color={count > 0 ? "error" : "default"}
        variant={count > 0 ? "filled" : "outlined"}
        label={`${label}: ${count}`}
        sx={{ mr: 0.5 }}
        data-testid={`lates-${label}`}
      />
    </Tooltip>
  );
}

function TradelineRow({ t }: { t: MergedTradeline }) {
  return (
    <Box
      sx={{
        display: "flex",
        alignItems: "center",
        gap: 1,
        py: 0.5,
        borderBottom: "1px solid",
        borderColor: "divider",
      }}
      data-testid={`tradeline-${t.creditor}`}
    >
      <Typography variant="body2" sx={{ fontWeight: 600, minWidth: 180 }}>
        {t.creditor}
      </Typography>
      <Typography variant="caption" color="text.secondary" sx={{ minWidth: 80 }}>
        {t.accountMask ?? ""}
      </Typography>
      <Chip size="small" variant="outlined" label={t.type} />
      <Typography variant="body2" sx={{ minWidth: 90, textAlign: "right" }}>
        {money(t.balance)}
      </Typography>
      <Typography variant="caption" color="text.secondary" sx={{ minWidth: 80, textAlign: "right" }}>
        {money(t.monthlyPayment)}/mo
      </Typography>
      <Tooltip
        title={
          t.mergeStatus === "merged"
            ? `reported by ${t.bureaus.length} bureaus — most-recent-reporting values win`
            : "reported by one bureau"
        }
        arrow
      >
        <Chip
          size="small"
          color={t.mergeStatus === "merged" ? "info" : "default"}
          variant="outlined"
          label={t.bureaus.join(" + ")}
          data-testid={`tradeline-bureaus-${t.creditor}`}
        />
      </Tooltip>
      {(t.lates30 > 0 || t.lates60 > 0 || t.lates90 > 0) && (
        <Chip
          size="small"
          color="error"
          label={`lates ${t.lates30}/${t.lates60}/${t.lates90}`}
          data-testid={`tradeline-lates-${t.creditor}`}
        />
      )}
    </Box>
  );
}

/// M26 P3 — credit tri-merge + AVM posture on the loan workspace.
/// Presentational: staff affordances only render when `canAct`. Null
/// report = resolver hidden (non-staff). No data = clean empty state,
/// never invented values. Account identifiers are masked at the
/// source — invariant 8 is structural here.
export default function CreditPanel({
  report,
  avm,
  canAct = false,
  orderPending = false,
  onOrderCredit,
  onOrderAvm,
}: {
  report: CreditReport | null | undefined;
  avm: AvmReport | null | undefined;
  canAct?: boolean;
  orderPending?: boolean;
  onOrderCredit?: (pullType: "soft" | "hard") => void;
  onOrderAvm?: () => void;
}) {
  // MPE-324: explicit pull-type choice. Soft is the default — the
  // conservative posture. Hard creates an inquiry on the borrower's
  // file, so it stays inert until the officer certifies permissible
  // purpose; the attestation is client-side UX, the type itself is
  // server-validated.
  const [pullType, setPullType] = useState<"soft" | "hard">("soft");
  const [attested, setAttested] = useState(false);
  const orderBlocked =
    orderPending || (pullType === "hard" && !attested);
  const latest = report?.latest ?? null;
  const scores = report?.scores ?? [];
  const tradelines = report?.tradelines ?? [];
  const lineageCount = report?.lineage.length ?? 0;
  const avmLatest = avm?.latest ?? null;
  const avmLineage = avm?.lineage.length ?? 0;

  return (
    <Box data-testid="credit-panel">
      {/* ——— tri-merge posture ——— */}
      <Box sx={{ display: "flex", alignItems: "center", gap: 1, mb: 1 }}>
        <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>
          Credit — tri-merge
        </Typography>
        {latest && (
          <Chip
            size="small"
            color="info"
            variant="outlined"
            label={`representative ${latest.representativeScore ?? "—"}${
              latest.representativeModel ? ` · ${latest.representativeModel}` : ""
            }`}
            data-testid="rep-score"
          />
        )}
        {latest && (
          <Chip
            size="small"
            color={latest.pullType === "hard" ? "warning" : "success"}
            variant="outlined"
            label={`${latest.pullType} pull`}
            data-testid="pull-type"
          />
        )}
        {canAct && (
          <Box sx={{ ml: "auto", display: "flex", alignItems: "center", gap: 1 }}>
            <Select
              size="small"
              value={pullType}
              onChange={(e) => {
                setPullType(e.target.value as "soft" | "hard");
                setAttested(false);
              }}
              data-testid="pull-type-select"
              sx={{ height: 32 }}
            >
              <MenuItem value="soft">soft pull</MenuItem>
              <MenuItem value="hard">hard pull</MenuItem>
            </Select>
            <Button
              size="small"
              variant="outlined"
              disabled={orderBlocked}
              onClick={() => onOrderCredit?.(pullType)}
              data-testid="order-credit"
            >
              {latest ? "Re-order credit" : "Order credit"}
            </Button>
          </Box>
        )}
      </Box>

      {canAct && pullType === "hard" && (
        <FormControlLabel
          control={
            <Checkbox
              size="small"
              checked={attested}
              onChange={(e) => setAttested(e.target.checked)}
              data-testid="permissible-purpose"
            />
          }
          label={
            <Typography variant="caption">
              I certify permissible purpose for this credit inquiry
              under FCRA — a hard pull creates an inquiry on the
              borrower&apos;s file.
            </Typography>
          }
          sx={{ display: "flex", mb: 1 }}
        />
      )}

      {!latest && (
        <Typography variant="body2" color="text.secondary" data-testid="credit-empty">
          No credit report yet — order a tri-merge to pull bureau liabilities
          into the application.
        </Typography>
      )}

      {scores.length > 0 && (
        <Box sx={{ display: "flex", gap: 1, mb: 1 }} data-testid="bureau-scores">
          {scores.map((s) => (
            <Tooltip key={s.bureau} title={s.model ?? "score model unknown"} arrow>
              <Chip
                size="small"
                variant="outlined"
                label={`${BUREAU_LABEL[s.bureau] ?? s.bureau} ${s.score ?? "—"}`}
                data-testid={`score-${s.bureau}`}
              />
            </Tooltip>
          ))}
        </Box>
      )}

      {latest && (
        <Box sx={{ display: "flex", alignItems: "center", gap: 0.5, mb: 1 }}>
          <Typography variant="caption" color="text.secondary" sx={{ mr: 0.5 }}>
            24-month lates
          </Typography>
          <LatesChip label="30" count={latest.lates30} />
          <LatesChip label="60" count={latest.lates60} />
          <LatesChip label="90" count={latest.lates90} />
        </Box>
      )}

      {tradelines.length > 0 && (
        <Box data-testid="merged-tradelines" sx={{ mb: 2 }}>
          {tradelines.map((t) => (
            <TradelineRow key={`${t.creditor}-${t.accountMask ?? ""}`} t={t} />
          ))}
          <Typography variant="caption" color="text.secondary">
            {tradelines.length} merged tradeline{tradelines.length === 1 ? "" : "s"} ·{" "}
            {lineageCount} report{lineageCount === 1 ? "" : "s"} in lineage
          </Typography>
        </Box>
      )}

      {/* ——— AVM valuation ——— */}
      <Box sx={{ display: "flex", alignItems: "center", gap: 1, mt: 2, mb: 1 }}>
        <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>
          AVM valuation
        </Typography>
        {canAct && (
          <Button
            size="small"
            variant="outlined"
            disabled={orderPending}
            onClick={onOrderAvm}
            data-testid="order-avm"
            sx={{ ml: "auto" }}
          >
            {avmLatest ? "Re-order AVM" : "Order AVM"}
          </Button>
        )}
      </Box>

      {!avmLatest && (
        <Typography variant="body2" color="text.secondary" data-testid="avm-empty">
          No AVM valuation yet.
        </Typography>
      )}

      {avmLatest && (
        <Box sx={{ display: "flex", alignItems: "center", gap: 1 }} data-testid="avm-card">
          <Typography variant="h6" data-testid="avm-value">
            {money(avmLatest.value)}
          </Typography>
          {avmLatest.confidence !== null && (
            <Chip
              size="small"
              color={avmLatest.confidence >= 80 ? "success" : "warning"}
              variant="outlined"
              label={`confidence ${avmLatest.confidence}`}
              data-testid="avm-confidence"
            />
          )}
          <Typography variant="caption" color="text.secondary">
            {avmLatest.model ?? ""}
            {avmLatest.valuationDate ? ` · ${avmLatest.valuationDate}` : ""}
            {avmLineage > 1 ? ` · ${avmLineage} in lineage` : ""}
          </Typography>
        </Box>
      )}
    </Box>
  );
}
