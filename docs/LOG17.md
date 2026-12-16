# LOG17 - Markdown viewer fails with a cross-thread CoreWebView2 exception

Status: **Fixed - verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG17.md`)
Severity: **Major** (M3) - a site's own Markdown document did not render; the tab logged an error and fell back to the raw network response.
Area: Markdown document interception - `src/PrismBolt.App/Services/TabSession.Tools.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920x1080 @ 150%.
- Local test site on `http://127.0.0.1:8765/` serving `article.md` as `text/markdown`.

## Reproduction

1. Start PrismBolt with a normal tab on `http://127.0.0.1:8765/`.
2. Click the **Markdown article** link (`/article.md`).
3. Observe the rendered page and the application log.

## Expected

- The Markdown file renders as a styled HTML document with headings, emphasis, and blockquotes.

## Actual

- The document was not converted. The log recorded:

  ```
  [ERROR] Markdown rendering failed for 'http://127.0.0.1:8765/article.md':
  System.InvalidOperationException: CoreWebView2 members can only be accessed from the UI thread.
     at PrismBolt.App.Services.TabSession.InterceptMarkdownDocumentAsync(...)
  ```

- The exception was raised while building the synthetic response
  (`CreateWebResourceResponse` / `e.Response`), after the HTTP awaits resumed.

## Suspected cause

- The HTTP request and content read resumed on a thread-pool thread
  (`ConfigureAwait(false)`), but building the `CoreWebView2WebResourceResponse`
  and assigning `e.Response` must happen on the WebView2 UI thread.
- The deferral completed on the pool thread, so the intercepted request never
  received the HTML response.

## Resolution (verified)

- `InterceptMarkdownDocumentAsync` now keeps every continuation on the UI thread:
  both `MarkdownClient.GetAsync(...)` and `ReadAsStringAsync()` use
  `ConfigureAwait(true)`, and the method documents the apartment requirement.
- **Verification:** navigating to `http://127.0.0.1:8765/article.md` returned the
  synthetic `text/html` document with a rendered `<h1>`, `<strong>`, and
  `<blockquote>`; the page rendered normally and the log contains no
  `InvalidOperationException`.
- Build 0 warnings / 0 errors.

## Evidence

- `docs/evidence/m3/markdown-ui-thread-error.log` - original exception at line 549
  of `InterceptMarkdownDocumentAsync`.
- `docs/evidence/m3/markdown-rendered.png` - the Markdown article rendered as HTML.
- Archived original report: `docs/OLD_LOG17.md`.
