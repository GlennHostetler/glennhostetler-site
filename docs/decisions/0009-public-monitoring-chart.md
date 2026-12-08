# 0009: A public monitoring chart from availability tests

Status: accepted

## Context
I want visitors to see that the site is monitored, on the "How this site is built" page. A visitor count would be the obvious chart, but a personal site has few visitors, and a near-flat line says nothing. The chart should always have something real to show, cost almost nothing, and never expose credentials to the browser.

## Decision
- **Metric:** response time from Application Insights availability tests, run every 5 minutes from five regions (West US, East US, West Europe, Southeast Asia, Australia East), plus 30-day uptime. Distance alone makes the regions differ, so the chart is never flat, and it doesn't depend on anyone visiting. Visitor numbers are deliberately not shown.
- **Test type:** the free "URL ping" test. The newer "standard" test is billed per run, which at this frequency would cost more than the rest of the site. Microsoft supports ping tests until September 2028; switch before then.
- **Tooling:** Application Insights (workspace-based, in the existing Log Analytics workspace), not Azure Managed Grafana. Grafana's Standard tier costs far more than this site's whole budget and doesn't easily allow anonymous dashboards.
- **Delivery:** a small `/api/status` endpoint in the app signs in with the app's managed identity (read-only Log Analytics Reader role), runs two fixed KQL queries, caches the result for 10 minutes and returns only aggregated numbers. The page draws the chart as plain SVG with no third-party library.

## Consequences
- No keys, connection strings or query access ever reach the browser, and visitors can't run their own queries.
- A check roughly every minute keeps one replica warm, so the app rarely scales to zero now. That costs a few dollars a month at idle rates.
- Prod only: the test is off in dev (`enableAvailabilityTest`), so dev's `/api/status` returns empty data.
- The ping test targets the app's Azure address, not the custom domain, so it keeps working while DNS is switched off.
