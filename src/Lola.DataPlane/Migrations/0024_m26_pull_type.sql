-- M26 gap (MPE-324): soft/hard pull type on credit report rows.
-- Append-only column addition — existing rows are pre-gap orders and
-- were all effectively hard-pull-equivalent tri-merges, but honesty
-- beats retrofitting: they get 'unknown', never a fabricated type.
ALTER TABLE credit_reports
    ADD COLUMN pull_type TEXT NOT NULL DEFAULT 'unknown';
