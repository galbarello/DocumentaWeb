---
name: blazor-ui-feature
description: >-
  Build or update .NET 10 Blazor Web App pages, components, custom light/dark CSS tokens,
  and bUnit component tests in Documenta.Web and Documenta.Tests.
  Use when adding or modifying UI views, styling, or interactive workflows.
---

# Blazor Web App UI Feature Runbook

## Checklist

1. **Design & Styling Rules**
   - Reuse CSS custom properties in `Documenta.Web/wwwroot/app.css` (both `[data-theme="light"]` and `[data-theme="dark"]`).
   - Do **not** add external CDN links (fonts, stylesheets, scripts); keep the app 100% air-gap compatible.
   - Render user-authored Markdown exclusively through `MarkdownFormatter.ToSafeHtml(...)` to prevent XSS.
   - **Localization Ratchet (`ADR-0026`):** Never introduce new hardcoded UI text nodes or literal `title`/`placeholder`/`aria-label`/`alt` attributes in `.razor` files. Add keys to `Documenta.Web/Localization/locales/en.json` (plus `es.json` / `pt-BR.json` and `es-AR` / `es-CL` deltas as needed) and render via `@inject IUiLocalizer L` (`@L.T("key")`). Verify with `python3 scripts/i18n-check.py`.
2. **Interactive Server & Real-Time Updates**
   - Subscribe to `IDocumentReadStore.Changed` in `OnInitialized()`, call `_ = InvokeAsync(StateHasChanged);`, and unsubscribe in `Dispose()` (`@implements IDisposable`).
   - Dispatch all mutations via `ISender.SendAsync(...)` and surface `DomainError` and `ConcurrencyException` cleanly in `.alert-error` banners.
3. **Component Testing (`Documenta.Tests/BlazorUiTests.cs`)**
   - Use **bUnit 2.x** (`using var ctx = new BunitContext();` and `ctx.Render<MyPage>(...)`) with NUnit constraint assertions (`Assert.That(..., ...)`).
   - Cover both happy-path rendering/interactions and error/filter states.
4. **Verification**
   - Run `./scripts/checks.sh`.
   - For layout or interactive workflow changes, start `docker compose up -d --build --wait` and verify live rendering, zero console/network errors, and Light/Dark themes in the browser at `http://localhost:8080`.
