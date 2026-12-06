# Frequently Asked Questions


#### Q: What is this?
A: DasBlog Core  is an open source blogging engine based heavily on the  work produced by a community of volunteers and contributors who helped make [the original DasBlog a very popular blogging option](https://github.com/shanselman/dasblog).


#### Q: Does this replace the original DasBlog?
A: We think so. The original DasBlog relies on Web Forms and will not be supported going forward.


#### Q: Does it work on a Mac?  On Linux?
A: Yes! Since .NET runs on Mac OS and Linux, DasBlog Core runs there also. Any original code that relied on Windows-specific APIs have been removed.


#### Q: I found a bug, what should I do?
A: Add to an existing issue or create a [new issue via GitHub](https://github.com/poppastring/dasblog-core/issues). Before creating a new issue, make sure that the issue does not already exist and feel free to add to the issue.


#### Q: How can I get involved?
A: Please jump right in!  We love contributions and we are happy to offer advice via Issues or PRs.


#### Q: How do I configure email notifications with SendGrid or Brevo?
A: Open **Admin > Settings**, expand **Email Notifications**, and select **SendGrid** or **Brevo** from the **Mail provider** list. DasBlog will fill the relay server and port: SendGrid uses `smtp.sendgrid.net:587` with username `apikey` and a SendGrid API key as the password; Brevo uses `smtp-relay.brevo.com:587` with your Brevo login email as the username and a Brevo SMTP key as the password. Keep SMTP authentication enabled and configure the from email address for your verified sender identity. Existing configurations default to **Custom SMTP**, even if they already use SendGrid or Brevo; their settings remain unchanged unless you select a provider. No configuration migration is needed.


#### Q: Does DasBlog Core  support themes?
A: Yes. Themes are developed using Razor! More details can be found [here](https://github.com/poppastring/dasblog-core/wiki/4.-Designing-a-theme).


#### Q: Is there a public Theme gallery?
A: DasBlog Core ships with several built-in themes and includes a [theme editor](https://github.com/poppastring/dasblog-core/wiki/4.-Designing-a-theme#theme-editor) at `/admin/themes` for browsing, switching, and customizing themes directly from the browser.


#### Q: Where do Bootstrap and Font Awesome come from, and how do I configure their security sources?
A: Built-in themes load pinned Bootstrap 5.3.3, Bootswatch 5.3.3, and Font Awesome 6.7.2 assets from `https://cdnjs.cloudflare.com`, with Subresource Integrity checks. These libraries are no longer bundled locally; visitors need access to the CDN, including Font Awesome's webfonts. jQuery and DasBlog's own assets remain local.

At startup, DasBlog always allows `'self'`, `https://cdnjs.cloudflare.com`, and `https://cdn.jsdelivr.net` in `style-src`, `script-src`, and `font-src`; `https://ajax.aspnetcdn.com` in `script-src` for validation; `https://fonts.googleapis.com` in `style-src`; and `https://fonts.gstatic.com` in `font-src` for built-in themes. The Security settings and `SecurityStyleSources` / `SecurityScriptSources` in your environment's site configuration are **additional**, semicolon-separated sources; clearing them cannot remove the built-in sources. `DefaultSources` still controls other resource types and supplies additional font and image sources, preserving the previous fallback. jsDelivr is also allowed in `img-src` for legacy SVG icons. Missing or empty lists do not disable the Content Security Policy. Restart DasBlog after changing security sources. A stricter CSP supplied by a reverse proxy or hosting provider can still block the CDNs, and must allow them too.

Existing custom themes do **not** need changes: requests to the shipped versioned local Bootstrap, Bootswatch, and Font Awesome paths are redirected to pinned CDN equivalents, including fonts and SVG icons. Bootstrap and Bootswatch redirects use cdnjs; Font Awesome redirects use its complete distribution on jsDelivr. Query strings are preserved. Only GET and HEAD requests to those library versions are redirected; other local assets are unchanged.

Optionally, update custom themes to direct CDN links with integrity checks, using the built-in layouts as examples:
- `~/lib/bootstrap/5.3.3/css/bootstrap.min.css` -> `https://cdnjs.cloudflare.com/ajax/libs/twitter-bootstrap/5.3.3/css/bootstrap.min.css`
- `~/lib/bootstrap/5.3.3/js/bootstrap.bundle.min.js` -> `https://cdnjs.cloudflare.com/ajax/libs/twitter-bootstrap/5.3.3/js/bootstrap.bundle.min.js`
- `~/lib/font-awesome/6.7.2/css/all.css` -> `https://cdnjs.cloudflare.com/ajax/libs/font-awesome/6.7.2/css/all.min.css`
- `~/lib/bootswatch/5.3.3/<swatch>/bootstrap.min.css` -> `https://cdnjs.cloudflare.com/ajax/libs/bootswatch/5.3.3/<swatch>/bootstrap.min.css`

Copy the matching `integrity` and `crossorigin="anonymous"` attributes from the updated built-in layouts. Custom themes already using integrity checks on local assets should use direct CDN links with `crossorigin="anonymous"`, because integrity checks on cross-origin responses require CORS. When deploying, replace the application and built-in theme files together, retain your configuration/content and custom themes, and remove the obsolete Bootstrap, Bootswatch, and Font Awesome directories from the published `wwwroot/lib` folder. No configuration migration or theme activation is needed.


#### Q: Can I use Open Live Writer without giving it my account password?
A: Yes. Open **Admin > Authors**, edit the author account, then use **Manage app passwords** to create a named credential. Use the displayed login name and the generated app password in Open Live Writer's existing MetaWeblog username/password fields. App passwords are stored as hashes, shown only once, and can be revoked independently. Your account password continues to work for existing clients and browser login; app passwords are single-purpose credentials for MetaWeblog clients and do not provide additional permissions beyond publishing as that author.


#### Q: Which editor is used for posts and static pages?
A: DasBlog uses Jodit 4.19.10 for both post and static-page editing. The editor is loaded from the pinned jsDelivr release; allow `https://cdn.jsdelivr.net` in `script-src`, `style-src`, and `font-src` if you enforce a stricter CSP outside DasBlog. Editor selection and TinyMCE API-key settings have been removed. Older `EntryEditControl` and `TinyMCEApiKey` values in `site.config` are ignored, so no manual configuration migration is needed. Image uploads, the image browser, and saving static-page content continue to use DasBlog's existing endpoints.


#### Q: Can I preview edits before saving a post?
A: While editing an existing post, select **Preview changes** to open the current unsaved content in the active theme in a new tab. Dismiss the preview badge with its close button, and return to the editor to continue editing or save. The preview does not save or publish the post; links and sharing controls refer to the saved post, and comments are not shown. Embedded external content may contact its providers.


#### Q: How do I modify an existing theme safely?
A: Copy the theme under a new name and keep the active production theme unchanged while you work. The [theme design guide](https://github.com/poppastring/dasblog-core/wiki/4.-Designing-a-theme) covers greenfield creation and brownfield modification.


#### Q: How do I test a theme locally without changing my live site?
A: Use a source checkout or an isolated copy of the published site with environment-specific Preview configuration, a loopback root URL, and the new theme selected only in Preview. Do not replace production configuration merely to make local testing convenient.


#### Q: Why did a content change not appear in my theme preview?
A: DasBlog caches XML content. Restart the preview after changing a `.dayentry.xml` file. Theme CSS and other linked assets may update without restarting.


#### Q: Which files do I deploy after changing a theme?
A: Deploy the complete custom theme folder and any content files or content assets changed separately during the work. Activate the new theme only after those files are present on the site.


#### Q: How does DasBlog control search engine indexing?
A: `robots.txt` controls crawling and references the sitemap, but it does not guarantee that a discovered URL is removed from search results. Administrative, account, setup, and error routes therefore also send `X-Robots-Tag: noindex, nofollow`. Public posts, the homepage, static pages, categories, and archives remain indexable.


#### Q: What changed with Google analytics and captcha settings?
A: DasBlog Core now treats this as a breaking change and no longer supports Google-specific analytics or captcha keys.

For existing blogs:
1. Remove `GoogleAnalyticsID`, `AnalyticsTrackingId`, `AnalyticsProvider`, `EnableCaptcha`, `RecaptchaSiteKey`, `RecaptchaSecretKey`, `RecaptchaMinimumScore`, `CaptchaSiteKey`, `CaptchaSecretKey`, and `CaptchaMinimumScore` from your config files.
2. For spam protection, use Akismet moderation (`EnableSpamModeration` + `AkismetAPIKey`) and/or spam question validation (`CheesySpamQ` + `CheesySpamA`).

#### Q: I am not developer, how can I support this effort?
A: Here are a few ways you can support the DasBlog Core effort:
 * Use the product
 * If you like it, tell your friends
 * If you find an bug or have suggestions please create an [issue](https://github.com/poppastring/dasblog-core/issues).
