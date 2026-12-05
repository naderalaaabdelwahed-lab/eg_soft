-- EG SOFT: cash shifts, sales returns, payment method and branch tax rate
-- Run once in the Supabase SQL editor before deploying the API build that uses it.
-- Additive only: every statement is CREATE ... IF NOT EXISTS or ADD COLUMN IF NOT EXISTS.
-- Nothing is dropped, renamed or rewritten, so the tables already in the database keep working.

BEGIN;

-- ---------------------------------------------------------------------------
-- Shifts / cash drawer
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.cash_shifts (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
  branch_id uuid NOT NULL REFERENCES public.branches(id),
  opened_by uuid,
  opened_by_name text,
  opened_at timestamptz NOT NULL DEFAULT now(),
  opening_float numeric(12,2) NOT NULL DEFAULT 0 CHECK (opening_float >= 0),
  closed_by uuid,
  closed_by_name text,
  closed_at timestamptz,
  counted_cash numeric(12,2),
  expected_cash numeric(12,2),
  difference numeric(12,2),
  status text NOT NULL DEFAULT 'open' CHECK (status IN ('open','closed')),
  notes text,
  created_at timestamptz NOT NULL DEFAULT now()
);

-- One open shift per branch at a time, enforced by the database itself.
CREATE UNIQUE INDEX IF NOT EXISTS ux_cash_shifts_one_open
  ON public.cash_shifts (branch_id) WHERE status = 'open';

CREATE INDEX IF NOT EXISTS ix_cash_shifts_branch_opened
  ON public.cash_shifts (organization_id, branch_id, opened_at DESC);

-- ---------------------------------------------------------------------------
-- Order columns: shift, payment method, refunds
-- ---------------------------------------------------------------------------
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS shift_id uuid;
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS payment_method text;
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS amount_received numeric(12,2);
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS change_given numeric(12,2);
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS returned_amount numeric(12,2) NOT NULL DEFAULT 0;
ALTER TABLE public.orders ADD COLUMN IF NOT EXISTS return_status text;

CREATE INDEX IF NOT EXISTS ix_orders_shift_id ON public.orders (shift_id);
CREATE INDEX IF NOT EXISTS ix_orders_branch_payment
  ON public.orders (branch_id, payment_method, opened_at DESC);

-- ---------------------------------------------------------------------------
-- Branch settings: default tax rate (0 = no tax, which is today's behaviour)
-- ---------------------------------------------------------------------------
ALTER TABLE public.branches ADD COLUMN IF NOT EXISTS tax_rate numeric(5,2) NOT NULL DEFAULT 0;

-- ---------------------------------------------------------------------------
-- Returns / refunds
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.sales_returns (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
  branch_id uuid NOT NULL REFERENCES public.branches(id),
  return_number bigint NOT NULL,
  order_id uuid NOT NULL REFERENCES public.orders(id),
  shift_id uuid,
  reason text,
  refund_method text NOT NULL DEFAULT 'cash',
  subtotal numeric(12,2) NOT NULL DEFAULT 0,
  discount_amount numeric(12,2) NOT NULL DEFAULT 0,
  tax_amount numeric(12,2) NOT NULL DEFAULT 0,
  total_amount numeric(12,2) NOT NULL DEFAULT 0,
  restock boolean NOT NULL DEFAULT true,
  created_by uuid,
  created_by_name text,
  created_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (organization_id, branch_id, return_number)
);

CREATE INDEX IF NOT EXISTS ix_sales_returns_order ON public.sales_returns (order_id);
CREATE INDEX IF NOT EXISTS ix_sales_returns_shift ON public.sales_returns (shift_id);
CREATE INDEX IF NOT EXISTS ix_sales_returns_branch_created
  ON public.sales_returns (organization_id, branch_id, created_at DESC);

CREATE TABLE IF NOT EXISTS public.sales_return_items (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  return_id uuid NOT NULL REFERENCES public.sales_returns(id) ON DELETE CASCADE,
  order_item_id uuid,
  product_id uuid,
  product_name_snapshot text NOT NULL,
  quantity numeric NOT NULL CHECK (quantity > 0),
  unit_price numeric(12,2) NOT NULL DEFAULT 0,
  tax_amount numeric(12,2) NOT NULL DEFAULT 0,
  line_total numeric(12,2) NOT NULL DEFAULT 0,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_sales_return_items_return
  ON public.sales_return_items (return_id);
CREATE INDEX IF NOT EXISTS ix_sales_return_items_order_item
  ON public.sales_return_items (order_item_id);

COMMIT;
