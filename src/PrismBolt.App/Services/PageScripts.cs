using System.Text.Json;

namespace PrismBolt.App.Services;

/// <summary>
/// JavaScript executed inside pages for M3 page tools. These builders stay in one place so
/// the scripts can be reviewed for what they post back to the host. Passwords are only ever
/// posted to the host from the login detector; they are never written to the log.
/// </summary>
internal static class PageScripts
{
    public const string PeekAndLogin = """
        (() => {
          if (window.__pbPageToolsInstalled) { return; }
          window.__pbPageToolsInstalled = true;

          // Alt+Click a link to request a preview instead of navigating.
          window.addEventListener('click', (event) => {
            if (!event.altKey || event.button !== 0) { return; }
            let node = event.target;
            while (node && node.tagName !== 'A') { node = node.parentElement; }
            if (!node) { return; }
            const href = node.href || '';
            if (!/^https?:/i.test(href)) { return; }
            event.preventDefault();
            event.stopImmediatePropagation();
            if (window.chrome && window.chrome.webview) {
              window.chrome.webview.postMessage({ pb: 'peek', url: href });
            }
          }, true);

          // Capture credentials on submit so the host can offer to save them.
          if (window.top !== window) { return; }
          if (location.protocol !== 'http:' && location.protocol !== 'https:') { return; }
          let lastKey = '';
          const send = (form) => {
            try {
              const password = form.querySelector('input[type="password"]');
              if (!password || !password.value) { return; }
              const fields = Array.from(form.querySelectorAll('input'));
              const index = fields.indexOf(password);
              let username = '';
              for (let i = index - 1; i >= 0; i--) {
                const field = fields[i];
                const type = (field.type || 'text').toLowerCase();
                if (type === 'text' || type === 'email' || type === 'tel') {
                  username = field.value || '';
                  break;
                }
              }
              if (!username) {
                const candidate = form.querySelector('input[autocomplete="username"], input[type="email"]');
                if (candidate) { username = candidate.value || ''; }
              }
              const key = location.origin + '\n' + username + '\n' + password.value;
              if (key === lastKey || password.value.length > 512) { return; }
              lastKey = key;
              setTimeout(() => { lastKey = ''; }, 5000);
              if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage({
                  pb: 'login',
                  origin: location.origin,
                  username,
                  password: password.value
                });
              }
            } catch {}
          };
          document.addEventListener('submit', (event) => {
            if (event.target && event.target.tagName === 'FORM') { send(event.target); }
          }, true);
          document.addEventListener('click', (event) => {
            const button = event.target && event.target.closest
              ? event.target.closest('button[type="submit"], input[type="submit"]')
              : null;
            if (!button) { return; }
            const form = button.form || (button.closest ? button.closest('form') : null);
            if (form) { setTimeout(() => send(form), 0); }
          }, true);
          document.addEventListener('keydown', (event) => {
            const target = event.target;
            if (event.key !== 'Enter' || !target || target.type !== 'password') { return; }
            if (target.form) { setTimeout(() => send(target.form), 0); }
          }, true);
        })();
        """;

    public const string Picker = """
        (() => {
          if (window.__pbPickerInstalled) { return; }
          window.__pbPickerInstalled = true;

          const banner = document.createElement('div');
          banner.textContent = 'Click an element to hide it. Press Esc to cancel.';
          banner.style.cssText = 'position:fixed;z-index:2147483647;top:12px;left:50%;transform:translateX(-50%);'
            + 'background:#111114;color:#f4f4f5;font:13px/1.4 system-ui,sans-serif;padding:10px 16px;'
            + 'border-radius:999px;box-shadow:0 8px 24px rgba(0,0,0,.45);pointer-events:none;';
          document.documentElement.appendChild(banner);

          let current = null;
          const clear = () => {
            if (!current) { return; }
            current.style.outline = current.__pbOldOutline || '';
            current.style.outlineOffset = current.__pbOldOffset || '';
            current = null;
          };
          const highlight = (element) => {
            if (!element || element === current || element === banner) { return; }
            clear();
            current = element;
            element.__pbOldOutline = element.style.outline;
            element.__pbOldOffset = element.style.outlineOffset;
            element.style.outline = '2px solid #6aa9ff';
            element.style.outlineOffset = '-2px';
          };
          const selectorFor = (element) => {
            if (!element || element.nodeType !== 1) { return ''; }
            if (element.id) { return '#' + CSS.escape(element.id); }
            const parts = [];
            let node = element;
            while (node && node.nodeType === 1 && parts.length < 5) {
              let part = node.tagName.toLowerCase();
              const classes = Array.from(node.classList || [])
                .filter((name) => name && !name.startsWith('__pb'))
                .slice(0, 2);
              if (classes.length) { part += '.' + classes.map((name) => CSS.escape(name)).join('.'); }
              const parent = node.parentElement;
              if (parent) {
                const siblings = Array.from(parent.children).filter((child) => child.tagName === node.tagName);
                if (siblings.length > 1) { part += ':nth-of-type(' + (siblings.indexOf(node) + 1) + ')'; }
              }
              parts.unshift(part);
              if (node === document.body || node === document.documentElement) { break; }
              node = parent;
            }
            return parts.join(' > ');
          };
          const post = (selector) => {
            if (window.chrome && window.chrome.webview) {
              window.chrome.webview.postMessage({ pb: 'picked', selector });
            }
          };
          const cleanup = () => {
            clear();
            banner.remove();
            document.removeEventListener('mousemove', onMove, true);
            document.removeEventListener('click', onClick, true);
            document.removeEventListener('keydown', onKey, true);
            window.__pbPickerInstalled = false;
          };
          const finish = (selector) => {
            cleanup();
            post(selector);
          };
          const onMove = (event) => {
            if (!event.target || event.target === banner) { return; }
            event.preventDefault();
            event.stopPropagation();
            highlight(event.target);
          };
          const onClick = (event) => {
            const element = event.target;
            event.preventDefault();
            event.stopImmediatePropagation();
            finish(element && element !== banner ? selectorFor(element) : '');
          };
          const onKey = (event) => {
            if (event.key !== 'Escape') { return; }
            event.preventDefault();
            event.stopImmediatePropagation();
            finish('');
          };
          document.addEventListener('mousemove', onMove, true);
          document.addEventListener('click', onClick, true);
          document.addEventListener('keydown', onKey, true);
        })();
        """;

    public static string BuildFill(string username, string password)
    {
        var userJson = JsonSerializer.Serialize(username ?? string.Empty);
        var passJson = JsonSerializer.Serialize(password ?? string.Empty);
        return """
            (() => {
              const username = __USER__;
              const password = __PASS__;
              const setValue = (field, value) => {
                const proto = field instanceof HTMLTextAreaElement
                  ? HTMLTextAreaElement.prototype
                  : HTMLInputElement.prototype;
                const descriptor = Object.getOwnPropertyDescriptor(proto, 'value');
                if (descriptor && descriptor.set) { descriptor.set.call(field, value); }
                else { field.value = value; }
                field.dispatchEvent(new Event('input', { bubbles: true }));
                field.dispatchEvent(new Event('change', { bubbles: true }));
              };
              const passwordField = document.querySelector('input[type="password"]');
              if (!passwordField) { return { ok: false, reason: 'no-password-field' }; }
              const form = passwordField.form || document;
              const fields = Array.from(form.querySelectorAll('input'));
              const index = fields.indexOf(passwordField);
              let usernameField = null;
              for (let i = index - 1; i >= 0; i--) {
                const type = (fields[i].type || 'text').toLowerCase();
                if (type === 'text' || type === 'email' || type === 'tel') {
                  usernameField = fields[i];
                  break;
                }
              }
              if (!usernameField) {
                usernameField = form.querySelector('input[autocomplete="username"], input[type="email"]');
              }
              if (usernameField && username) { setValue(usernameField, username); }
              setValue(passwordField, password);
              passwordField.focus();
              passwordField.scrollIntoView({ block: 'center' });
              return { ok: true };
            })()
            """.Replace("__USER__", userJson, StringComparison.Ordinal)
               .Replace("__PASS__", passJson, StringComparison.Ordinal);
    }

    public static string BuildReaderExtraction(bool dark) => """
        (() => {
          if (typeof Readability === 'undefined') { return { ok: false, error: 'extractor-unavailable' }; }
          try {
            const article = new Readability(document.cloneNode(true), { charThreshold: 220 }).parse();
            if (!article || !article.content) { return { ok: false, error: 'no-article' }; }
            const container = document.createElement('div');
            container.innerHTML = article.content;
            container.querySelectorAll('script,style,iframe,object,embed,form,input,button,textarea,select,link,meta,noscript')
              .forEach((node) => node.remove());
            container.querySelectorAll('*').forEach((element) => {
              for (const attribute of Array.from(element.attributes)) {
                const name = attribute.name.toLowerCase();
                const value = attribute.value || '';
                if (name.startsWith('on') || name === 'srcdoc') { element.removeAttribute(attribute.name); }
                else if ((name === 'href' || name === 'src' || name === 'action') && /^\s*javascript:/i.test(value)) {
                  element.removeAttribute(attribute.name);
                }
              }
            });
            const escapeHtml = (value) => String(value == null ? '' : value).replace(/[&<>"']/g, (character) => ({
              '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
            }[character]));
            const title = article.title || document.title || location.hostname;
            const byline = article.byline || '';
            const dark = __DARK__;
            const colors = dark
              ? { bg: '#0c0c0e', fg: '#e7e7ea', muted: '#9a9aa2', rule: '#26262b', link: '#9bd7ff', code: '#161619' }
              : { bg: '#faf9f6', fg: '#1c1c1f', muted: '#5f5f68', rule: '#e2e0da', link: '#0b62a8', code: '#f0eee8' };
            const html = '<!DOCTYPE html><html><head><meta charset="utf-8">'
              + '<meta name="viewport" content="width=device-width, initial-scale=1">'
              + '<title>' + escapeHtml(title) + '</title><style>'
              + 'html,body{margin:0;padding:0;background:' + colors.bg + ';color:' + colors.fg + ';}'
              + 'body{font:19px/1.72 Georgia,"Iowan Old Style","Palatino Linotype",serif;letter-spacing:.005em;}'
              + 'main{max-width:720px;margin:0 auto;padding:56px 26px 96px;}'
              + 'h1{font-size:2.1em;line-height:1.14;margin:0 0 .35em;letter-spacing:-.015em;}'
              + 'h2,h3,h4{line-height:1.25;margin:1.7em 0 .5em;}'
              + '.pb-byline{color:' + colors.muted + ';font:13px/1.5 system-ui,sans-serif;margin:0 0 2.4em;'
              + 'padding-bottom:1.4em;border-bottom:1px solid ' + colors.rule + ';}'
              + 'a{color:' + colors.link + ';text-decoration:none;border-bottom:1px solid rgba(127,127,127,.35);}'
              + 'a:hover{border-bottom-color:currentColor;}'
              + 'img,video,figure{max-width:100%;height:auto;}'
              + 'figure{margin:1.8em 0;}figcaption{color:' + colors.muted + ';font:13px/1.5 system-ui,sans-serif;margin-top:.6em;}'
              + 'blockquote{margin:1.6em 0;padding:.2em 0 .2em 1.1em;border-left:3px solid ' + colors.link + ';color:' + colors.muted + ';}'
              + 'pre{background:' + colors.code + ';padding:16px 18px;border-radius:10px;overflow:auto;font:13.5px/1.6 ui-monospace,Consolas,monospace;}'
              + 'code{font-family:ui-monospace,Consolas,monospace;font-size:.86em;background:' + colors.code + ';padding:.12em .32em;border-radius:5px;}'
              + 'pre code{background:none;padding:0;}'
              + 'hr{border:0;border-top:1px solid ' + colors.rule + ';margin:2.4em 0;}'
              + 'table{border-collapse:collapse;width:100%;font:14px/1.5 system-ui,sans-serif;margin:1.6em 0;}'
              + 'th,td{border:1px solid ' + colors.rule + ';padding:8px 10px;text-align:left;}'
              + '</style></head><body><main><h1>' + escapeHtml(title) + '</h1>'
              + (byline ? '<p class="pb-byline">' + escapeHtml(byline) + '</p>' : '')
              + container.innerHTML + '</main></body></html>';
            document.open();
            document.write(html);
            document.close();
            return { ok: true, title: title };
          } catch (error) {
            return { ok: false, error: String(error && error.message ? error.message : error) };
          }
        })()
        """.Replace("__DARK__", dark ? "true" : "false", StringComparison.Ordinal);

    public static string BuildSiteStyle(string css)
    {
        var cssJson = JsonSerializer.Serialize(css ?? string.Empty);
        return """
            (() => {
              const id = '__pb_site_style';
              let style = document.getElementById(id);
              const css = __CSS__;
              if (!css) {
                if (style) { style.remove(); }
                return;
              }
              if (!style) {
                style = document.createElement('style');
                style.id = id;
                (document.head || document.documentElement).appendChild(style);
              }
              style.textContent = css;
            })()
            """.Replace("__CSS__", cssJson, StringComparison.Ordinal);
    }
}
