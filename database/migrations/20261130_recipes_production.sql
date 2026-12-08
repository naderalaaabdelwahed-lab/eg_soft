-- EGSOFT recipes and production foundation
-- Run once in Supabase SQL Editor. Products are used for raw, semi-finished and sellable stock items.
CREATE TABLE IF NOT EXISTS public.recipes (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
 output_product_id uuid NOT NULL REFERENCES public.products(id),
 name text NOT NULL,
 recipe_type text NOT NULL DEFAULT 'production' CHECK(recipe_type IN ('production','sales')),
 yield_quantity numeric NOT NULL DEFAULT 1 CHECK(yield_quantity > 0),
 notes text,
 is_active boolean NOT NULL DEFAULT true,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 UNIQUE(organization_id,output_product_id,name)
);
CREATE TABLE IF NOT EXISTS public.recipe_components (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
 recipe_id uuid NOT NULL REFERENCES public.recipes(id) ON DELETE CASCADE,
 ingredient_product_id uuid NOT NULL REFERENCES public.products(id),
 quantity numeric NOT NULL CHECK(quantity > 0),
 sort_order integer NOT NULL DEFAULT 0,
 created_at timestamptz NOT NULL DEFAULT now(),
 UNIQUE(recipe_id,ingredient_product_id)
);
CREATE TABLE IF NOT EXISTS public.production_batches (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
 branch_id uuid NOT NULL REFERENCES public.branches(id),
 recipe_id uuid REFERENCES public.recipes(id),
 output_product_id uuid NOT NULL REFERENCES public.products(id),
 planned_quantity numeric NOT NULL CHECK(planned_quantity > 0),
 actual_quantity numeric NOT NULL CHECK(actual_quantity > 0),
 status text NOT NULL DEFAULT 'posted' CHECK(status IN ('draft','posted','cancelled')),
 notes text,
 created_by uuid,
 created_at timestamptz NOT NULL DEFAULT now(),
 posted_at timestamptz
);
CREATE TABLE IF NOT EXISTS public.production_batch_components (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 batch_id uuid NOT NULL REFERENCES public.production_batches(id) ON DELETE CASCADE,
 ingredient_product_id uuid NOT NULL REFERENCES public.products(id),
 planned_quantity numeric NOT NULL DEFAULT 0,
 actual_quantity numeric NOT NULL CHECK(actual_quantity >= 0),
 unit_cost numeric NOT NULL DEFAULT 0,
 created_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS public.recipe_inventory_ledger (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
 branch_id uuid NOT NULL REFERENCES public.branches(id),
 product_id uuid NOT NULL REFERENCES public.products(id),
 quantity_delta numeric NOT NULL,
 movement_type text NOT NULL CHECK(movement_type IN ('production_consumption','production_output','sale_consumption','reversal')),
 reference_type text NOT NULL,
 reference_id uuid NOT NULL,
 notes text,
 created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_recipes_org_output ON public.recipes(organization_id,output_product_id);
CREATE INDEX IF NOT EXISTS idx_recipe_components_recipe ON public.recipe_components(recipe_id);
CREATE INDEX IF NOT EXISTS idx_production_batches_branch ON public.production_batches(organization_id,branch_id,created_at DESC);
CREATE INDEX IF NOT EXISTS idx_recipe_ledger_ref ON public.recipe_inventory_ledger(reference_type,reference_id);
