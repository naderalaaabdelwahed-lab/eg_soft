# EGPOS Architecture Refactoring

## Non-negotiable constraints
- Keep EGPOS as a WPF desktop application.
- Preserve the EGSOFT visual identity, Arabic RTL behavior, current Supabase database, and all existing POS workflows.
- Do not remove code until references, runtime behavior, and replacement coverage have been verified.
- Refactor incrementally; each feature extraction must build before the next feature is moved.

## Current baseline
- .NET target: .NET 10 (net10.0 / net10.0-windows).
- Desktop sales UI is currently concentrated in Pages/SalesPage.xaml and a large code-behind file.
- Hall, takeaway, delivery, order browsing, payment, and reporting logic currently share the SalesPage class.
- API routes and startup configuration are concentrated in EGPOS.API/Program.cs.
- Domain, Application, and Infrastructure projects already exist; Application and some project files still contain scaffolding.

## Target structure

```text
src/
  EGPOS.Desktop/
    Features/
      Sales/
        Shared/
        Hall/
        Takeaway/
        Delivery/
        Orders/
        Payments/
        Reporting/
      Inventory/
      Purchasing/
      Customers/
      Kitchen/
      CashManagement/
      DailyClosing/
      Settings/
    Navigation/
    Presentation/
      Controls/
      Dialogs/
      Themes/
      Converters/
  EGPOS.Application/
    Features/
      Sales/
        Hall/
        Takeaway/
        Delivery/
        Payments/
      Inventory/
      Purchasing/
      Customers/
      Reporting/
      DailyClosing/
    Abstractions/
    Common/
  EGPOS.Domain/
    Entities/
    Enums/
    ValueObjects/
    Events/
    Rules/
  EGPOS.Infrastructure/
    Persistence/
    Repositories/
    Authentication/
    Printing/
    ExternalServices/
  EGPOS.API/
    Endpoints/
      Sales/
      Tables/
      Payments/
      Customers/
      Inventory/
      Reports/
    Middleware/
    Configuration/
  EGPOS.Tests/
    Domain.Tests/
    Application.Tests/
    API.Tests/
```

## Migration order
1. Establish central package version management and build verification.
2. Extract Hall code from SalesPage into a separate partial feature file without changing behavior.
3. Extract Takeaway and Delivery separately; isolate shared order/payment/printing logic only after identifying true shared behavior.
4. Move UI state and commands from code-behind to MVVM ViewModels one workflow at a time.
5. Move business use-cases from API handlers into Application services.
6. Split API endpoints by feature and register dependencies explicitly.
7. Add automated tests for order lifecycle, table occupancy, totals, payment, closing, and customer address selection.
8. Remove only proven dead/duplicate code after reference search and test coverage.

## Package policy
- Use stable releases only.
- Keep package major versions aligned with the target framework.
- Prefer the newest compatible patch release over jumping to a newer major framework.
- Centralize package versions in Directory.Packages.props.
- Review transitive dependency and breaking-change notes before upgrades.

## Current refactoring slice
- Hall-related methods have been moved unchanged into Features/Sales/Hall/SalesPage.Hall.cs.
- Takeaway and delivery list, customer lookup/suggestion, address selection, and remote-order editing workflows have been moved into Features/Sales/RemoteOrders/SalesPage.RemoteOrders.cs.
- Menu loading, product filtering, cart editing, discounts, payment selection, and checkout have been moved into Features/Sales/Cart/SalesPage.Cart.cs.
- Order history, order editing, detail display, and receipt printing have been moved into Features/Sales/Orders/SalesPage.Orders.cs.
- Sales summary loading has been moved into Features/Sales/Reporting/SalesPage.Reporting.cs.
- The original XAML page remains in place and the code-behind remains a partial SalesPage class, preserving existing event-handler names and XAML wiring.
- These are code-organization changes; no business rules, endpoints, or database schema were intentionally changed.