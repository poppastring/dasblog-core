using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;

namespace DasBlog.Test.Integration
{
	[Trait("Category", "SkipWhenLiveUnitTesting")]
	public class TagHelperMigrationSmokeTests : IClassFixture<PlaywrightServerFactory<DasBlog.Web.Program>>, IAsyncLifetime
	{
		private const string PostUrl = "/welcome-to-dasblog-core";

		public PlaywrightServerFactory<DasBlog.Web.Program> Server { get; }
		private IPlaywright _playwright;
		private IBrowser _browser;
		public IPage Page { get; private set; }

		public TagHelperMigrationSmokeTests(PlaywrightServerFactory<DasBlog.Web.Program> server)
		{
			if (AreWe.InDockerOrBuildServer) return;
			Server = server;
			Server.EnsureStarted();
		}

		public async Task InitializeAsync()
		{
			if (AreWe.InDockerOrBuildServer) return;

			_playwright = await Playwright.CreateAsync();
			_browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
			Page = await _browser.NewPageAsync();
			Page.SetDefaultTimeout(30000);
		}

		public async Task DisposeAsync()
		{
			if (Page != null) await Page.CloseAsync();
			if (_browser != null) await _browser.CloseAsync();
			_playwright?.Dispose();
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task PostPage_HasOpenGraphTags()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await Page.GotoAsync(Server.RootUri + PostUrl);

			await AssertMetaPropertyExists("og:title", "<open-graph />");
			await AssertMetaPropertyExists("og:type", "<open-graph />");
			await AssertMetaPropertyExists("og:url", "<open-graph />");
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task PostPage_HasTwitterCardTags()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await Page.GotoAsync(Server.RootUri + PostUrl);

			await AssertMetaNameExists("twitter:card", "<twitter-card />");
			await AssertMetaNameExists("twitter:title", "<twitter-card />");
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task PostPage_HasJsonLdBlogPostingSchema()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await Page.GotoAsync(Server.RootUri + PostUrl);

			var script = Page.Locator("head script[type='application/ld+json']").First;
			var count = await Page.Locator("head script[type='application/ld+json']").CountAsync();
			Assert.True(count > 0,
				$"Expected <script type='application/ld+json'> in <head> on '{PostUrl}' (rendered by <blog-posting-schema />). Found 0.");

			var json = await script.TextContentAsync();
			Assert.False(string.IsNullOrWhiteSpace(json),
				"<blog-posting-schema /> emitted an empty <script type='application/ld+json'>.");

			JsonDocument doc;
			try
			{
				doc = JsonDocument.Parse(json);
			}
			catch (JsonException ex)
			{
				Assert.Fail($"<blog-posting-schema /> emitted invalid JSON-LD: {ex.Message}. Payload: {json}");
				return;
			}

			using (doc)
			{
				Assert.True(doc.RootElement.TryGetProperty("@type", out var typeProp),
					$"JSON-LD payload missing '@type' property. Payload: {json}");
				Assert.Equal("BlogPosting", typeProp.GetString());
			}
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task HomePage_HasCollapsibleCommentsToggle()
		{
			Skip.If(AreWe.InDockerOrBuildServer);

			// The 'Add a comment' collapse toggle is only emitted when ViewData[Constants.ShowPageControl]
			// is true. HomeController sets that to true; BlogPostController (single-post permalink) sets it
			// to false. So we exercise <vc:collapse-comment-block /> via the home page list view.
			await Page.GotoAsync(Server.RootUri + "/");

			var toggle = Page.Locator("a[data-bs-toggle='collapse']", new() { HasText = "Add a comment" });
			var toggleCount = await toggle.CountAsync();
			Assert.True(toggleCount > 0,
				"Expected at least one 'Add a comment' collapse toggle on the home page " +
				"(rendered by <vc:collapse-comment-block /> when ShowPageControl is true). " +
				"Looked for: a[data-bs-toggle='collapse'] with text 'Add a comment'. Found 0.");

			// The toggle's data-bs-target must reference a .collapse container that's also present in the DOM.
			var target = await toggle.First.GetAttributeAsync("data-bs-target");
			Assert.False(string.IsNullOrWhiteSpace(target),
				"<vc:collapse-comment-block /> emitted a toggle anchor without a data-bs-target attribute.");

			var collapseContainerCount = await Page.Locator($"div.collapse{target}").CountAsync();
			Assert.True(collapseContainerCount > 0,
				$"Expected a 'div.collapse{target}' container matching the toggle's data-bs-target on the home page " +
				"(rendered by <vc:collapse-comment-block />). Found 0.");
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task NonContentRoutes_EmitNoIndexHeader()
		{
			Skip.If(AreWe.InDockerOrBuildServer);

			var response = await Page.GotoAsync(Server.RootUri + "/account/login");

			Assert.NotNull(response);
			Assert.True(response.Headers.TryGetValue("x-robots-tag", out var robotsTag));
			Assert.Equal("noindex, nofollow", robotsTag);
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task PublicHomePage_DoesNotEmitNoIndexHeader()
		{
			Skip.If(AreWe.InDockerOrBuildServer);

			var response = await Page.GotoAsync(Server.RootUri + "/");

			Assert.NotNull(response);
			Assert.False(response.Headers.ContainsKey("x-robots-tag"));
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task RobotsTxt_ReferencesSitemap()
		{
			Skip.If(AreWe.InDockerOrBuildServer);

			var response = await Page.GotoAsync(Server.RootUri + "/robots.txt");
			var content = await response.TextAsync();

			Assert.Contains("Disallow: /account/login", content);
			Assert.Contains("Sitemap: ", content);
		}

		[SkippableFact(typeof(PlaywrightException))]
		public async Task AdminPage_DefaultCredentialsWarning_IsSuppressedInDevelopment()
		{
			Skip.If(AreWe.InDockerOrBuildServer);

			await LoginToSite();

			// Admin pages hard-code the dasblog theme layout, which contains <default-credentials-warning />.
			// DefaultCredentialsCheck.IsUsingDefaults() intentionally returns false in the Development
			// environment (the env this fixture runs under), so the warning banner must NOT render.
			// This test guards against accidental removal of that dev-skip, and implicitly verifies the
			// new <default-credentials-warning /> TagHelper is correctly registered: if it weren't, the
			// admin layout would fail to render and we'd never reach the /admin/settings page below.
			await Page.GotoAsync(Server.RootUri + "/admin/settings");

			// Confirm we actually landed on the admin settings page (and weren't redirected to login etc.).
			Assert.Contains("/admin/settings", Page.Url);

			var banner = Page.Locator(".alert.alert-danger", new() { HasText = "Security Warning" });
			var count = await banner.CountAsync();
			Assert.True(count == 0,
				"Expected <default-credentials-warning /> to be suppressed in the Development environment " +
				"(DefaultCredentialsCheck.IsUsingDefaults() returns false when IHostEnvironment.IsDevelopment() is true). " +
				$"Found {count} 'Security Warning' alert(s) on /admin/settings. " +
				"Either the dev-skip was removed, or the test fixture is no longer running in Development.");
		}

		[SkippableFact]
		public async Task HomePage_Anonymous_DoesNotRenderAdminQuickAccess()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await Page.GotoAsync(Server.RootUri + "/");

			Assert.Equal(0, await Page.Locator("#dbc-admin-quick-access").CountAsync());
			Assert.Equal(0, await Page.Locator("link[href*='admin-quick-access.css'], script[src*='admin-quick-access.js']").CountAsync());
		}

		[SkippableFact]
		public async Task HomePage_Admin_QuickAccessSupportsHoverAndKeyboardWithoutBootstrap()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await LoginToSite();
			await Page.RouteAsync("https://cdnjs.cloudflare.com/**", route => route.AbortAsync());
			await Page.GotoAsync(Server.RootUri + "/");

			var menu = Page.Locator("#dbc-admin-quick-access");
			var toggle = menu.Locator("summary");
			var navigation = menu.Locator("nav");
			await Assertions.Expect(menu).ToHaveCountAsync(1);
			await Assertions.Expect(navigation).ToBeHiddenAsync();
			await toggle.HoverAsync();
			await Assertions.Expect(navigation).ToBeVisibleAsync();
			await menu.GetByRole(AriaRole.Link, new() { Name = "Themes", Exact = true }).HoverAsync();
			await Assertions.Expect(navigation).ToBeVisibleAsync();
			await Page.Mouse.MoveAsync(0, 0);
			await Assertions.Expect(navigation).ToBeHiddenAsync();

			await toggle.FocusAsync();
			await toggle.PressAsync("Space");
			await Assertions.Expect(navigation).ToBeVisibleAsync();
			await Page.Keyboard.PressAsync("Tab");
			await Assertions.Expect(menu.GetByRole(AriaRole.Link, new() { Name = "Create Post", Exact = true })).ToBeFocusedAsync();
			await Page.Keyboard.PressAsync("Escape");
			await Assertions.Expect(navigation).ToBeHiddenAsync();
			await Assertions.Expect(toggle).ToBeFocusedAsync();

			await toggle.PressAsync("Enter");
			await Assertions.Expect(navigation).ToBeVisibleAsync();
			await Page.Mouse.ClickAsync(0, 0);
			await Assertions.Expect(navigation).ToBeHiddenAsync();
			await toggle.HoverAsync();
			await menu.GetByRole(AriaRole.Link, new() { Name = "Themes", Exact = true }).ClickAsync();
			Assert.EndsWith("/admin/themes", Page.Url);
		}

		[SkippableFact]
		public async Task AdminPages_ExistingDropdown_DoNotRenderQuickAccess()
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await LoginToSite();
			foreach (var path in new[] { "/admin", "/admin/settings", "/admin/post/create", "/admin/themes", "/admin/themes/edit/dasblog", "/admin/media" })
			{
				var response = await Page.GotoAsync(Server.RootUri + path);
				Assert.NotNull(response);
				Assert.Equal(200, response.Status);
				await Assertions.Expect(Page.Locator("header .dropdown > a[data-bs-toggle='dropdown']")).ToBeVisibleAsync();
				var html = await response.TextAsync();
				Assert.DoesNotContain("id=\"dbc-admin-quick-access\"", html);
				Assert.DoesNotContain("admin-quick-access.css", html);
				Assert.DoesNotContain("admin-quick-access.js", html);
			}
		}

		[SkippableTheory]
		[InlineData("light")]
		[InlineData("dark")]
		public async Task ThemePreview_QuickAccessMatchesDropdownTypographyAndIcons(string colorMode)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await LoginToSite();
			await Page.GotoAsync(Server.RootUri + "/admin/settings");
			await Page.EvaluateAsync("mode => document.documentElement.setAttribute('data-bs-theme', mode)", colorMode);
			const string readStyles = @"selector => {
				const panel = document.querySelector(selector);
				const linkStyle = getComputedStyle(panel.querySelector('.dropdown-item'));
				const panelStyle = getComputedStyle(panel);
				const properties = ['fontFamily', 'fontSize', 'fontWeight', 'lineHeight', 'color', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft'];
				const panelProperties = ['backgroundColor', 'borderTopColor', 'borderRadius', 'paddingTop', 'paddingBottom'];
				return [properties.map(property => linkStyle[property]), panelProperties.map(property => panelStyle[property]),
					Array.from(panel.querySelectorAll(':scope > li > a > i')).map(icon => {
						const style = getComputedStyle(icon, '::before');
						return style.content + '|' + style.fontFamily;
					})];
			}";
			var referenceStyles = await Page.EvaluateAsync<string[][]>(readStyles, "header .dropdown-menu");

			await Page.GotoAsync(Server.RootUri + "/admin/themes/preview/dasblog");
			await Page.EvaluateAsync("mode => document.documentElement.setAttribute('data-bs-theme', mode)", colorMode);
			await Page.Locator("#dbc-admin-quick-access > summary").HoverAsync();
			await Assertions.Expect(Page.Locator("#dbc-admin-quick-access nav")).ToBeVisibleAsync();
			await Page.EvaluateAsync("async () => { await document.fonts.load('900 16px \"Font Awesome 6 Free\"'); }");
			Assert.True(await Page.EvaluateAsync<bool>("() => document.fonts.check('900 16px \"Font Awesome 6 Free\"')"));
			var quickStyles = await Page.EvaluateAsync<string[][]>(readStyles, "#dbc-admin-quick-access nav > ul");
			for (var index = 0; index < referenceStyles.Length; index++)
			{
				Assert.Equal(referenceStyles[index], quickStyles[index]);
			}
			var iconsVisible = await Page.Locator("#dbc-admin-quick-access nav").EvaluateAsync<bool>(@"nav =>
				Array.from(nav.querySelectorAll('li > a > i')).every(icon => icon.getBoundingClientRect().width > 0)");
			Assert.True(iconsVisible, "Quick-access icons should remain visible in public-theme previews.");
		}

		[SkippableTheory]
		[InlineData("light", false)]
		[InlineData("dark", false)]
		[InlineData("dark", true)]
		public async Task HomePage_Admin_QuickAccessHoverAndFocusHaveReadableContrast(string colorMode, bool incompleteThemeColors)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await LoginToSite();
			await Page.GotoAsync(Server.RootUri + "/");
			await Page.EvaluateAsync("mode => document.documentElement.setAttribute('data-bs-theme', mode)", colorMode);
			if (incompleteThemeColors)
			{
				await Page.EvaluateAsync(@"() => {
					const root = document.documentElement.style;
					root.setProperty('--bs-body-color', '#fff');
					root.setProperty('--bs-body-bg', '#222');
					root.setProperty('--bs-tertiary-bg', 'initial');
				}");
			}

			var menu = Page.Locator("#dbc-admin-quick-access");
			var toggle = menu.Locator("summary");
			var link = menu.GetByRole(AriaRole.Link, new() { Name = "Create Post", Exact = true });
			await toggle.HoverAsync();
			await link.HoverAsync();
			await AssertQuickAccessContrast(link);

			await Page.Mouse.MoveAsync(0, 0);
			await toggle.FocusAsync();
			await toggle.PressAsync("Enter");
			await Page.Keyboard.PressAsync("Tab");
			await Assertions.Expect(link).ToBeFocusedAsync();
			await AssertQuickAccessContrast(link);
		}

		private static async Task AssertQuickAccessContrast(ILocator link)
		{
			var ratios = await link.EvaluateAsync<double[]>(@"link => {
				const parseColor = value => value.match(/[\d.]+/g).map(Number);
				const luminance = channels => channels.slice(0, 3).map(value => {
					const channel = value / 255;
					return channel <= 0.04045 ? channel / 12.92 : Math.pow((channel + 0.055) / 1.055, 2.4);
				}).reduce((sum, channel, index) => sum + channel * [0.2126, 0.7152, 0.0722][index], 0);
				const style = getComputedStyle(link);
				const surface = parseColor(getComputedStyle(link.closest('ul')).backgroundColor);
				const background = parseColor(style.backgroundColor);
				const alpha = background.length === 4 ? background[3] : 1;
				const backgroundLuminance = luminance(background.slice(0, 3).map((channel, index) => channel * alpha + surface[index] * (1 - alpha)));
				return [link, link.querySelector('i')].map(element => {
					const foregroundLuminance = luminance(parseColor(getComputedStyle(element).color));
					return (Math.max(foregroundLuminance, backgroundLuminance) + 0.05)
						/ (Math.min(foregroundLuminance, backgroundLuminance) + 0.05);
				});
			}");
			Assert.All(ratios, ratio => Assert.True(ratio >= 4.5, $"Expected at least 4.5:1 text/icon contrast; got {ratio:F2}:1."));
		}

		[SkippableTheory]
		[InlineData(true)]
		[InlineData(false)]
		public async Task HomePage_Admin_QuickAccessSupportsTouchAndNativeFallback(bool javaScriptEnabled)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			await LoginToSite();
			await using var context = await _browser.NewContextAsync(new()
			{
				StorageState = await Page.Context.StorageStateAsync(),
				HasTouch = true,
				IsMobile = true,
				ViewportSize = new() { Width = 390, Height = 844 },
				JavaScriptEnabled = javaScriptEnabled
			});
			var page = await context.NewPageAsync();
			await page.GotoAsync(Server.RootUri + "/");
			var menu = page.Locator("#dbc-admin-quick-access");
			var toggle = menu.Locator("summary");
			await toggle.TapAsync();
			await Assertions.Expect(menu.Locator("nav")).ToBeVisibleAsync();
			var box = await menu.Locator("nav").BoundingBoxAsync();
			Assert.NotNull(box);
			Assert.InRange(box.X, 0, 390 - box.Width);
			Assert.True(box.Y >= 0);
			await toggle.TapAsync();
			await Assertions.Expect(menu.Locator("nav")).ToBeHiddenAsync();
		}

		private async Task AssertMetaPropertyExists(string property, string source)
		{
			var count = await Page.Locator($"head meta[property='{property}']").CountAsync();
			Assert.True(count > 0,
				$"Expected <meta property='{property}'> in <head> on '{PostUrl}' (rendered by {source}). Found 0.");
		}

		private async Task AssertMetaNameExists(string name, string source)
		{
			var count = await Page.Locator($"head meta[name='{name}']").CountAsync();
			Assert.True(count > 0,
				$"Expected <meta name='{name}'> in <head> on '{PostUrl}' (rendered by {source}). Found 0.");
		}

		private async Task LoginToSite()
		{
			await Page.GotoAsync(Server.RootUri + "/account/login");
			await Page.Locator("#EmailLogin").FillAsync("myemail@myemail.com");
			await Page.Locator("#PasswordLogin").FillAsync("admin");
			await Page.Locator("#LoginButton").ClickAsync();
			await Assertions.Expect(Page).ToHaveURLAsync(Server.RootUri + "/admin/settings");
		}
	}
}
