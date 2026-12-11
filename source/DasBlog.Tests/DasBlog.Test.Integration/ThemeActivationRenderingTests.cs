using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Xml.Linq;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.FileManagement;
using DasBlog.Services.Site;
using DasBlog.Web;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace DasBlog.Test.Integration
{
	// In-process MVC/Razor fixture with temporary writable paths; bypasses Program bootstrap.
	public class ThemeActivationRenderingTests
	{
		private const string PostId = "46fa37da-5bc5-4ec4-a989-6e5a8e6a1d0c";
		private const string PostTitle = "Theme activation regression post";
		private readonly ITestOutputHelper output;

		public ThemeActivationRenderingTests(ITestOutputHelper output) => this.output = output;

		[Theory]
		[InlineData("darkly", false)]
		[InlineData("darkly", true)]
		[InlineData("dasblog", false)]
		[InlineData("dasblog", true)]
		[InlineData("flamingo", false)]
		[InlineData("flamingo", true)]
		[InlineData("flatly", false)]
		[InlineData("flatly", true)]
		[InlineData("kindofblue", false)]
		[InlineData("kindofblue", true)]
		[InlineData("median", false)]
		[InlineData("median", true)]
		public async Task SetActive_ImmediateHomeAndXmlReload_Returns200WithSelectedTheme(string theme, bool summary)
		{
			var sourceRoot = FindSourceRoot();
			var temporaryRoot = Path.Combine(Path.GetTempPath(), "dasblog-theme-reproduction-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(temporaryRoot);
			try
			{
				var initialTheme = theme == "darkly" ? "dasblog" : "darkly";
				PrepareContentRoot(sourceRoot, temporaryRoot, initialTheme, summary);
				using var configuration = (ConfigurationRoot)new ConfigurationBuilder()
					.SetBasePath(temporaryRoot)
					.AddXmlFile("Config/site.config", optional: false, reloadOnChange: true)
					.AddXmlFile("Config/site.Development.config", optional: false, reloadOnChange: true)
					.AddXmlFile("Config/meta.config", optional: false, reloadOnChange: true)
					.Build();
				var errors = new ExceptionLoggerProvider();
				var paths = new DasBlogPathResolver(temporaryRoot, "Development", configuration);
				Assert.Equal(Path.Combine(temporaryRoot, "Config", "site.Development.config"), paths.SiteConfigFilePath);
				Assert.StartsWith(temporaryRoot + Path.DirectorySeparatorChar, paths.ContentFolderPath);
				Assert.StartsWith(temporaryRoot + Path.DirectorySeparatorChar, paths.LogFolderPath);

				using var server = new TestServer(new WebHostBuilder()
					.UseContentRoot(temporaryRoot)
					.UseWebRoot("wwwroot")
					.UseEnvironment("Development")
					.UseSetting(WebHostDefaults.ApplicationKey, typeof(Program).Assembly.GetName().Name)
					.ConfigureAppConfiguration((_, builder) => builder.AddConfiguration(configuration))
					.ConfigureServices((context, services) =>
					{
						services.AddDasBlogConfiguration(configuration, paths);
						// No outbound telemetry or scheduled site-email work in this reproducer.
						services.Configure<TelemetryConfiguration>(options => options.DisableTelemetry = true);
						services.AddDasBlogSecurity(configuration);
						services.AddDasBlogWebServices(configuration);
						services.AddControllersWithViews().AddApplicationPart(typeof(HomeController).Assembly);
						services.AddDasBlogDataServices();
						services.AddDasBlogManagers();
						services.AddDasBlogServices(context.HostingEnvironment);
						services.AddLogging(logging => logging.ClearProviders().AddProvider(errors));
					})
					.Configure(app =>
					{
						app.UseDasBlogLegacyAssets();
						app.UseDasBlogSecurityHeaders(configuration);
						app.UseRouting();
						app.UseAuthentication();
						app.Use(async (context, next) =>
						{
							if (context.Request.Path == "/preview-test-token" || context.Request.Path == "/admin/post/preview"
								|| context.Request.Query.ContainsKey("theme-test-auth"))
							{
								var claims = new List<Claim> { new Claim(ClaimTypes.Name, "test") };
								if (context.Request.Query["theme-test-auth"] == "admin")
								{
									claims.Add(new Claim(ClaimTypes.Role, "admin"));
								}
								context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
							}
							if (context.Request.Path == "/preview-test-token")
							{
								var token = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context).RequestToken;
								await context.Response.WriteAsync(token);
								return;
							}
							await next();
						});
						app.UseAuthorization();
						app.UseHttpContext();
						app.UseDasBlogNoIndexPolicy();
						app.UseDasBlogEndpoints();
					}));
				using var client = server.CreateClient();
				client.BaseAddress = new Uri("http://localhost");
				var previewAction = Assert.Single(server.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
					.ActionDescriptors.Items.OfType<ControllerActionDescriptor>(), action => action.ActionName == "PreviewTheme");
				Assert.Equal(typeof(ThemesController), previewAction.ControllerTypeInfo.AsType());
				Assert.Equal("admin/themes/preview/{name}", previewAction.AttributeRouteInfo.Template.TrimStart('/'));
				if (theme == "darkly" && !summary)
				{
					using var anonymousMedia = await client.GetAsync("/admin/media");
					Assert.Equal(HttpStatusCode.Redirect, anonymousMedia.StatusCode);
					using var media = await client.GetAsync("/admin/media?theme-test-auth=1");
					Assert.Equal(HttpStatusCode.OK, media.StatusCode);
					Assert.Contains("noindex, nofollow", media.Headers.GetValues("X-Robots-Tag"));
					var mediaHtml = await media.Content.ReadAsStringAsync();
					Assert.Contains("href=\"/admin/media\"", mediaHtml);
					Assert.Contains("id=\"open-media-browser\"", mediaHtml);
					Assert.DoesNotContain("id=\"copy-media-url\"", mediaHtml);
					Assert.Contains("button.addEventListener('click', window.dasBlogOpenFileBrowser)", mediaHtml);
					Assert.Contains("name=\"__RequestVerificationToken\"", mediaHtml);
				}
				var monitor = server.Services.GetRequiredService<IOptionsMonitor<SiteConfig>>();
				var settings = server.Services.GetRequiredService<IDasBlogSettings>();
				Assert.Equal(initialTheme, monitor.CurrentValue.Theme);
				var cache = server.Services.GetRequiredService<IMemoryCache>();
				foreach (var caching in new[] { false, true })
				{
					cache.Remove(PostListViewModelService.FrontPageCacheKey);
					settings.SiteConfiguration.EnableStartPageCaching = caching;
					using var microsummary = await client.GetAsync("/site/microsummary");
					Assert.Equal(HttpStatusCode.OK, microsummary.StatusCode);
					Assert.Equal(PostTitle, await microsummary.Content.ReadAsStringAsync());
					Assert.Equal(caching, cache.TryGetValue(PostListViewModelService.FrontPageCacheKey, out ListPostsViewModel cachedHome));
					if (caching) Assert.NotNull(Assert.Single(cachedHome.Posts).Comments);
					await AssertHome(client, initialTheme, summary, $"after microsummary (caching={caching})");
					cache.Remove(PostListViewModelService.FrontPageCacheKey);
					await AssertHome(client, initialTheme, summary, $"before microsummary (caching={caching})");
					using var afterHome = await client.GetAsync("/site/microsummary");
					Assert.Equal(HttpStatusCode.OK, afterHome.StatusCode);
					Assert.Equal(PostTitle, await afterHome.Content.ReadAsStringAsync());
				}
				cache.Remove(PostListViewModelService.FrontPageCacheKey);
				settings.SiteConfiguration.EnableStartPageCaching = false;
				await AssertHome(client, initialTheme, summary, "baseline");
				await AssertCopiedThemePreview(client, server.Services.GetRequiredService<IThemeManager>(), initialTheme, summary);
				Assert.Equal(initialTheme, monitor.CurrentValue.Theme);
				Assert.Equal(initialTheme, XDocument.Load(paths.SiteConfigFilePath).Root.Element("Theme").Value);
				await AssertHome(client, initialTheme, summary, "after theme preview");
				if (theme == "dasblog")
				{
					await AssertMinimalThemeQuickAccess(client, server.Services.GetRequiredService<IThemeManager>());
				}
				using (var legacyStyle = await client.GetAsync("/lib/font-awesome/6.7.2/css/all.css?v=custom-theme"))
				{
					Assert.Equal(HttpStatusCode.Found, legacyStyle.StatusCode);
					Assert.Equal("https://cdn.jsdelivr.net/gh/FortAwesome/Font-Awesome@6.7.2/css/all.css?v=custom-theme", legacyStyle.Headers.Location.AbsoluteUri);
				}

				var beforeActivation = monitor.CurrentValue;
				using (var scope = server.Services.CreateScope())
				{
					var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
					var controller = ActivatorUtilities.CreateInstance<ThemesController>(scope.ServiceProvider);
					controller.ControllerContext = new ControllerContext { HttpContext = httpContext, RouteData = new RouteData(), ActionDescriptor = new ControllerActionDescriptor() };
					controller.TempData = scope.ServiceProvider.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(httpContext);
					// Invoke the exact production action; bypass only authentication/antiforgery transport.
					var redirect = Assert.IsType<RedirectToActionResult>(controller.SetActive(theme));
					Assert.Equal("Index", redirect.ActionName);
					Assert.False(controller.TempData.ContainsKey("ErrorMessage"),
						"ACTIVATION/SAVE FAILURE: " + controller.TempData["ErrorMessage"] + Environment.NewLine + string.Join(Environment.NewLine, errors.Exceptions));
					Assert.Equal($"Active theme set to '{theme}'.", controller.TempData["SuccessMessage"]);
				}

				// No delay, polling, cache clearing, or explicit reload before the first navigation.
				await AssertHome(client, theme, summary, "immediately after SetActive");
				using (var adminHome = await client.GetAsync("/?theme-test-auth=admin"))
				{
					Assert.Equal(HttpStatusCode.OK, adminHome.StatusCode);
					var html = await adminHome.Content.ReadAsStringAsync();
					Assert.Contains("id=\"dbc-admin-quick-access\"", html);
					Assert.DoesNotContain(">[Site Settings]</a>", html);
				}
				Assert.Equal(theme, settings.SiteConfiguration.Theme);
				var saved = XDocument.Load(paths.SiteConfigFilePath);
				Assert.Equal(theme, saved.Root.Element("Theme").Value);
				Assert.Equal("0", saved.Root.Element("ValidCommentTags").Attribute("name").Value);

				using (var list = await client.GetAsync("/admin/themes?theme-test-auth=1"))
				{
					Assert.Equal(HttpStatusCode.OK, list.StatusCode);
					var rows = (await list.Content.ReadAsStringAsync()).Split("<tr>", StringSplitOptions.None);
					var activeRow = Assert.Single(rows, row => row.Contains($"<strong>{theme}</strong>"));
					var previousRow = Assert.Single(rows, row => row.Contains($"<strong>{initialTheme}</strong>"));
					Assert.DoesNotContain("/admin/themes/preview/", activeRow);
					Assert.Contains($"/admin/themes/preview/{initialTheme}", previousRow);
				}

				// Explicit reload verifies XML rebinding without depending on watcher timing.
				configuration.Reload();
				Assert.NotSame(beforeActivation, monitor.CurrentValue);
				Assert.Equal(theme, monitor.CurrentValue.Theme);
				Assert.Equal(summary, monitor.CurrentValue.ShowItemSummaryInAggregatedViews);
				Assert.Equal("0", monitor.CurrentValue.ValidCommentTags[0].Name);
				Assert.Same(monitor.CurrentValue, settings.SiteConfiguration);
				await AssertHome(client, theme, summary, "after XML provider reload");
				await AssertPreview(client, summary);
				using var postRedirect = await client.GetAsync("/post/" + PostId);
				Assert.Equal(HttpStatusCode.Redirect, postRedirect.StatusCode);
				Assert.Equal("/", postRedirect.Headers.Location.OriginalString);
				settings.SiteConfiguration.PostPinnedToHomePage = Guid.NewGuid().ToString();
				using var unpinnedPost = await client.GetAsync("/post/" + PostId);
				Assert.Equal(HttpStatusCode.OK, unpinnedPost.StatusCode);
				var postHtml = await unpinnedPost.Content.ReadAsStringAsync();
				Assert.Contains("<div class=\"dbc-post-content\"><p>INTRO_MARKER", postHtml);
				Assert.Contains("FULL_BODY_MARKER", postHtml);
				await AssertPreview(client, false);
				output.WriteLine($"PASS: {initialTheme} -> {theme}, summary={summary}; baseline/immediate/reloaded home=200; persisted theme and rebound options verified.");
			}
			finally
			{
				// Only this test's unique temporary root is ever deleted.
				Directory.Delete(temporaryRoot, recursive: true);
			}
		}

		private static async Task AssertCopiedThemePreview(HttpClient client, IThemeManager themes, string activeTheme, bool summary)
		{
			const string copy = "preview-copy";
			themes.CreateTheme(copy, activeTheme);
			var layout = themes.ReadFile(copy, "_Layout.cshtml");
			themes.WriteFile(copy, "_Layout.cshtml", layout.Replace("</body>", "<!-- PREVIEW_LAYOUT_MARKER --></body>"));
			var pageName = summary ? "_BlogPageSummary.cshtml" : "_BlogPage.cshtml";
			var page = themes.ReadFile(copy, pageName);
			themes.WriteFile(copy, pageName, page + "\n<!-- PREVIEW_PAGE_MARKER -->");

			using var anonymous = await client.GetAsync("/admin/themes/preview/preview-copy");
			Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);

			using var editor = await client.GetAsync("/admin/themes/edit/preview-copy/file?path=custom.css&theme-test-auth=1");
			var editorHtml = await editor.Content.ReadAsStringAsync();
			Assert.Equal(HttpStatusCode.OK, editor.StatusCode);
			Assert.DoesNotContain("/admin/themes/preview/preview-copy", editorHtml);

			using var themeList = await client.GetAsync("/admin/themes?theme-test-auth=1");
			Assert.Equal(HttpStatusCode.OK, themeList.StatusCode);
			var themeListHtml = await themeList.Content.ReadAsStringAsync();
			foreach (var name in new[] { copy, activeTheme, activeTheme == "dasblog" ? "darkly" : "dasblog" })
			{
				var row = Assert.Single(themeListHtml.Split("<tr>", StringSplitOptions.None),
					candidate => candidate.Contains($"<strong>{name}</strong>"));
				if (name == activeTheme)
				{
					Assert.DoesNotContain("/admin/themes/preview/", row);
				}
				else
				{
					Assert.Equal(2, row.Split($"/admin/themes/preview/{name}", StringSplitOptions.None).Length);
					Assert.Contains("target=\"_blank\"", row);
					Assert.Contains("</i>Preview", row);
				}

				using var themePreview = await client.GetAsync($"/admin/themes/preview/{name}?theme-test-auth=1");
				Assert.Equal(HttpStatusCode.OK, themePreview.StatusCode);
				var previewHtml = await themePreview.Content.ReadAsStringAsync();
				Assert.Contains($"Preview: {name} - saved theme.", previewHtml);
				Assert.Contains(name == "dasblog" ? "/Themes/dasblog/custom.css" : $"/theme/{name}/custom.css", previewHtml);
			}

			using var response = await client.GetAsync("/admin/themes/preview/preview-copy?theme-test-auth=1");
			var html = await response.Content.ReadAsStringAsync();
			Assert.True(response.StatusCode == HttpStatusCode.OK, $"Preview returned {(int)response.StatusCode}: {html}");
			Assert.Contains("PREVIEW_LAYOUT_MARKER", html);
			Assert.Contains("PREVIEW_PAGE_MARKER", html);
			Assert.Contains(PostTitle, html);
			if (summary) Assert.Contains("DESCRIPTION_MARKER", html);
			else Assert.Contains("FULL_BODY_MARKER", html);
			Assert.Contains("/theme/preview-copy/custom.css?v=", html);
			Assert.Contains("/theme/preview-copy/favicon.ico", html);
			Assert.Contains("Preview: preview-copy - saved theme. The active theme is unchanged.", html);
			Assert.True(response.Headers.CacheControl.NoStore);
			Assert.Contains("noindex, nofollow", response.Headers.GetValues("X-Robots-Tag"));
			Assert.Equal(layout, themes.ReadFile(activeTheme, "_Layout.cshtml"));
			Assert.Equal(page, themes.ReadFile(activeTheme, pageName));

			using var missing = await client.GetAsync("/admin/themes/preview/missing?theme-test-auth=1");
			Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
		}

		private static async Task AssertMinimalThemeQuickAccess(HttpClient client, IThemeManager themes)
		{
			const string name = "minimal-quick-access";
			themes.CreateTheme(name, "dasblog");
			themes.WriteFile(name, "_Layout.cshtml", "<!DOCTYPE html><html><head><title>Minimal theme</title></head><body><main>@RenderBody()</main></body></html>");

			foreach (var role in new[] { "1", "admin" })
			{
				using var response = await client.GetAsync($"/admin/themes/preview/{name}?theme-test-auth={role}");
				var html = await response.Content.ReadAsStringAsync();
				Assert.True(response.StatusCode == HttpStatusCode.OK, $"Minimal theme returned {(int)response.StatusCode}: {html}");
				Assert.DoesNotContain("bootstrap.min.css", html);
				Assert.DoesNotContain("bootstrap.bundle.min.js", html);
				if (role == "admin")
				{
					Assert.Contains("https://cdnjs.cloudflare.com/ajax/libs/font-awesome/6.7.2/css/all.min.css", html);
					Assert.Single(html.Split("id=\"dbc-admin-quick-access\"", StringSplitOptions.None).Skip(1));
					Assert.Contains("/css/admin-quick-access.css", html);
					Assert.Contains("/js/admin-quick-access.js", html);
					Assert.Contains("href=\"/admin/settings\"", html);
					Assert.Contains("href=\"/admin/themes\"", html);
					Assert.Contains("href=\"/admin/media\"", html);
					Assert.Contains("<main>", html);
					Assert.True(html.IndexOf("</main>", StringComparison.Ordinal) < html.IndexOf("id=\"dbc-admin-quick-access\"", StringComparison.Ordinal));
				}
				else
				{
					Assert.DoesNotContain("dbc-admin-quick-access", html);
					Assert.DoesNotContain("admin-quick-access.css", html);
					Assert.DoesNotContain("admin-quick-access.js", html);
					Assert.DoesNotContain("font-awesome", html);
				}
			}
		}

		private static async Task AssertPreview(HttpClient client, bool summary)
		{
			using var tokenResponse = await client.GetAsync("/preview-test-token?theme-test-auth=admin");
			var token = await tokenResponse.Content.ReadAsStringAsync();
			using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/post/preview?theme-test-auth=admin");
			request.Headers.Add("Cookie", tokenResponse.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
			request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["__RequestVerificationToken"] = token,
				["EntryId"] = PostId,
				["Title"] = "Unsaved preview title",
				["Content"] = "<p>UNSAVED " + string.Join(" ", Enumerable.Repeat("preview", 120)) + " UNSAVED_FULL_MARKER</p>",
				["Description"] = "UNSAVED_DESCRIPTION",
				["AllowComments"] = "true"
			});
			using var response = await client.SendAsync(request);
			var html = await response.Content.ReadAsStringAsync();
			Assert.True(response.StatusCode == HttpStatusCode.OK, $"Preview returned {(int)response.StatusCode}: {html}");
			Assert.Contains("UNSAVED", html);
			Assert.Contains("Preview - unsaved changes", html);
			Assert.Contains("id=\"dbc-admin-quick-access\"", html);
			Assert.DoesNotContain("Add a comment", html);
			if (summary)
			{
				Assert.Contains("<div class=\"dbc-post-content\">UNSAVED_DESCRIPTION ...</div>", html);
				Assert.DoesNotContain("UNSAVED_FULL_MARKER", html);
			}
			else Assert.Contains("UNSAVED_FULL_MARKER", html);
		}

		private async Task AssertHome(HttpClient client, string theme, bool summary, string stage)
		{
			output.WriteLine($"Rendering {stage}: theme={theme}, summary={summary}");
			using var response = await client.GetAsync("/");
			var html = await response.Content.ReadAsStringAsync();
			Assert.True(response.StatusCode == HttpStatusCode.OK,
				$"{stage}: expected 200, got {(int)response.StatusCode}; body: {html}");
			Assert.Contains("<html", html);
			Assert.Contains(PostTitle, html);
			if (summary) Assert.Contains("<div class=\"dbc-post-content\">DESCRIPTION_MARKER ...</div>", html);
			else Assert.Contains("<div class=\"dbc-post-content\"><p>INTRO_MARKER", html);
			// Actual selected theme stylesheet, not just the mutated options object.
			Assert.Contains(theme == "dasblog" ? "/Themes/dasblog/custom.css" : $"/theme/{theme}/custom.css", html);
			var bootstrapCss = theme == "darkly" || theme == "flatly"
				? $"bootswatch/5.3.3/{theme}/bootstrap.min.css"
				: "twitter-bootstrap/5.3.3/css/bootstrap.min.css";
			Assert.Contains($"href=\"https://cdnjs.cloudflare.com/ajax/libs/{bootstrapCss}\" integrity=\"sha384-", html);
			Assert.Contains("href=\"https://cdnjs.cloudflare.com/ajax/libs/font-awesome/6.7.2/css/all.min.css\" integrity=\"sha384-", html);
			Assert.Contains("src=\"https://cdnjs.cloudflare.com/ajax/libs/twitter-bootstrap/5.3.3/js/bootstrap.bundle.min.js\" integrity=\"sha384-", html);
			Assert.Equal(3, html.Split("crossorigin=\"anonymous\"", StringSplitOptions.None).Length - 1);
			Assert.DoesNotContain("/lib/bootstrap/", html);
			Assert.DoesNotContain("/lib/bootswatch/", html);
			Assert.DoesNotContain("/lib/font-awesome/", html);
			var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
			foreach (var directive in new[] { "style-src", "script-src", "font-src" })
			{
				var sources = Assert.Single(policy.Split(';', StringSplitOptions.TrimEntries), value => value.StartsWith(directive + " "));
				Assert.Contains("https://cdnjs.cloudflare.com", sources.Split(' '));
			}
			if (summary) Assert.DoesNotContain("FULL_BODY_MARKER", html);
			else Assert.Contains("FULL_BODY_MARKER", html);
		}

		internal static string FindSourceRoot()
		{
			for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
			{
				if (File.Exists(Path.Combine(directory.FullName, "DasBlog.Web", "DasBlog.Web.csproj")))
					return directory.FullName;
			}
			throw new DirectoryNotFoundException("The source-tree reproducer requires source/DasBlog.Web and UnitTests/TestContent.");
		}

		internal static void PrepareContentRoot(string sourceRoot, string root, string theme, bool summary)
		{
			var web = Path.Combine(sourceRoot, "DasBlog.Web");
			CopyTree(Path.Combine(web, "Views"), Path.Combine(root, "Views"));
			CopyTree(Path.Combine(web, "Themes"), Path.Combine(root, "Themes"));
			foreach (var directory in new[] { "Config", "content", "content/binary", "logs", "wwwroot" })
				Directory.CreateDirectory(Path.Combine(root, directory));

			// Read-only copy of stock defaults; do not use any environment/developer config.
			var site = XDocument.Load(Path.Combine(web, "Config", "site.config"));
			void Set(string name, string value) => site.Root.SetElementValue(name, value);
			Set("Root", "http://localhost/");
			Set("Theme", theme);
			Set("ContentDir", "content");
			Set("LogDir", "logs");
			Set("BinariesDir", "content/binary");
			Set("EnableStartPageCaching", "false");
			Set("PostPinnedToHomePage", PostId);
			Set("ShowItemSummaryInAggregatedViews", summary ? "true" : "false");
			Set("EnableComments", "true");
			Set("EnableDailyReportEmail", "false");
			Set("SendCommentsByEmail", "false");
			Set("EnableRewritingHashtagsToCategoryLinks", "false");
			Set("EnableRewritingBareLinksToEmbeddings", "false");
			Set("EnableRewritingBareLinksToIcons", "false");
			Set("AkismetAPIKey", "");
			site.Save(Path.Combine(root, "Config", "site.config"));
			// Pre-exist so SaveSiteConfig exercises AtomicFileWriter's File.Replace path.
			site.Save(Path.Combine(root, "Config", "site.Development.config"));
			File.Copy(Path.Combine(web, "Config", "meta.config"), Path.Combine(root, "Config", "meta.config"));
			File.Copy(Path.Combine(web, "Config", "siteSecurity.config"), Path.Combine(root, "Config", "siteSecurity.Development.config"));

			// Reuse the canonical runtime fixture's shape, with deterministic inert content.
			var day = XDocument.Load(Path.Combine(sourceRoot, "DasBlog.Tests", "UnitTests", "TestContent", "2003-07-31.dayentry.xml"));
			XNamespace ns = "urn:newtelligence-com:dasblog:runtime:data";
			var entries = day.Root.Element(ns + "Entries");
			var post = entries.Elements(ns + "Entry").Single(entry => entry.Element(ns + "EntryId").Value == PostId);
			post.SetElementValue(ns + "Title", PostTitle);
			post.SetElementValue(ns + "Content", "<p>INTRO_MARKER " + string.Join(" ", Enumerable.Repeat("fixture", 120)) + " FULL_BODY_MARKER</p>");
			post.SetElementValue(ns + "Description", "DESCRIPTION_MARKER");
			post.SetElementValue(ns + "AllowComments", "false");
			entries.ReplaceNodes(post);
			day.Save(Path.Combine(root, "content", "2003-07-31.dayentry.xml"));
		}

		// Capture exceptions from the real activation and rendering services.
		private sealed class ExceptionLoggerProvider : ILoggerProvider
		{
			public ConcurrentQueue<Exception> Exceptions { get; } = new ConcurrentQueue<Exception>();
			public ILogger CreateLogger(string categoryName) => new ExceptionLogger(Exceptions);
			public void Dispose() { }

			private sealed class ExceptionLogger : ILogger
			{
				private readonly ConcurrentQueue<Exception> exceptions;
				public ExceptionLogger(ConcurrentQueue<Exception> exceptions) => this.exceptions = exceptions;
				public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
				public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
				public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
				{
					if (exception != null) exceptions.Enqueue(exception);
				}
			}
		}
		private static void CopyTree(string source, string destination)
		{
			Directory.CreateDirectory(destination);
			foreach (var file in Directory.EnumerateFiles(source))
				File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
			foreach (var directory in Directory.EnumerateDirectories(source))
				CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)));
		}
	}
}
