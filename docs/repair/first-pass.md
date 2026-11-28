# EG SOFT repair pass — 2026-11-28

Status: first safety fixes committed to an isolated branch. No production database migration has been applied.

## Changes in this pass

1. **Prevent accidental legacy schema creation**
   - The legacy EF migration now refuses to run when it detects the current EG SOFT public schema (`public.products` and `public.orders`).
   - This prevents accidental creation of a parallel `pos_*` schema alongside the live schema.
   - The migration remains available for isolated legacy development databases that do not contain the current schema.

2. **Prevent false checkout success and cart loss**
   - The WPF checkout screen no longer displays a success-like order summary.
   - It explicitly explains that checkout is not connected to invoice persistence.
   - It does not increment the order number or clear the cart.

3. **Make the Desktop API address configurable**
   - The Desktop app reads `EGPOS_API_BASE_URL`.
   - Local development defaults to `http://localhost:5097/`.
   - Non-loopback API endpoints must use HTTPS.
   - The HTTP timeout is increased to 10 seconds.

## Known blockers not silently bypassed

- Sales still needs an authenticated, transactional API operation that creates an invoice and invoice lines before the cart can be cleared.
- Product cards and category filters are still sample UI data and must be loaded from the API.
- Tables and kitchen screens still need repository-backed endpoints.
- The API database login role and RLS enforcement model must be verified before broad write endpoints are enabled.
- The current Supabase database has 44 tables with RLS enabled but no policies. No blanket policy was added.
- HR and invoice-line schema changes require a reviewed migration; none was applied in this pass.
- The old `pos_*` EF model should not be used against the current production schema.

## Verification

- Repository source and live schema were inspected before editing.
- A local .NET SDK is not available in the editing environment, so compilation has not been claimed.
- GitHub Actions is configured to build the solution on pull requests to `main`; CI results must be checked before merge.

## Next implementation sequence

1. Align infrastructure mappings and repositories with the actual Supabase schema.
2. Implement authenticated API contracts and enforce organization/branch permissions.
3. Implement transactional order checkout, invoice header, invoice lines, and payments with idempotency.
4. Load products/categories from the API and clear the cart only after confirmed persistence.
5. Connect tables and kitchen ticket lifecycle.
6. Add HR schema only after finalizing role, RLS, and payroll/cash transaction behavior.
