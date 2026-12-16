# LOG17 - Markdown viewer fails with a cross-thread CoreWebView2 exception

Status: **Open** (2026-12-16)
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

- The document is not converted. The log records:

  ```
  [ERROR] Markdown rendering failed for 'http://127.0.0.1:8765/article.md':
  System.InvalidOperationException: CoreWebView2 members can only be accessed from the UI thread.
     at PrismBolt.App.Services.TabSession.InterceptMarkdownDocumentAsync(...)
  ```

- The exception is raised where the synthetic response is built
  (`CreateWebResourceResponse` / `e.Response`), after the HTTP awaits resume.

## Suspected cause

- The HTTP request and content read resume on a thread-pool thread
  (`ConfigureAwait(false)`), but building the `CoreWebView2WebResourceResponse`
  and assigning `e.Response` must happen on the WebView2 UI thread.
- The deferral is completed on the pool thread, so the intercepted request never
  receives the HTML response.

## Proposed fix (pending approval)

- Keep every continuation in `InterceptMarkdownDocumentAsync` on the UI thread
  with `ConfigureAwait(true)` for both the response and content reads.
