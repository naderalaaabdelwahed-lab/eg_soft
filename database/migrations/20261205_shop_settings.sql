-- EG SOFT: shop details printed on the receipt, and the branch tax rate
-- Run once in the Supabase SQL editor. Additive only: ADD COLUMN IF NOT EXISTS,
-- nothing dropped, renamed or rewritten. Empty values simply print nothing.

BEGIN;

ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS shop_name text;
ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS shop_address text;
ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS shop_phone text;
ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS shop_tax_number text;

-- Same column as the shifts migration; repeated here so this file also works on
-- a database where only this one is run.
ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS tax_rate numeric(5,2) NOT NULL DEFAULT 0;

COMMIT;
