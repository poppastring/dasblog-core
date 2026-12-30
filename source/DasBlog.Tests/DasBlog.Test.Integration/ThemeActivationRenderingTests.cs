using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DasBlog.Services;
using DasBlog.Services.AtProto;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;
using DasBlog.Services.Site;
using DasBlog.Web;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using DasBlog.Web.Services.Interfaces;
using Duende.IdentityModel.OidcClient.DPoP;
using idunno.AtProto.Authentication;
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
using Microsoft.IdentityModel.Tokens;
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
		[InlineData("app.bsky.feed.post")]
		[InlineData("site.standard.document")]
		public async Task PublicationWorker_TemporaryRemoteFailure_RetriesWithoutDuplicateAnnouncement(string failingCollection)
		{
			var temporaryRoot = Path.Combine(Path.GetTempPath(), "dasblog-publication-retry-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(temporaryRoot);
			try
			{
				PrepareContentRoot(FindSourceRoot(), temporaryRoot, "darkly", false);
				using var configuration = (ConfigurationRoot)new ConfigurationBuilder()
					.SetBasePath(temporaryRoot)
					.AddXmlFile("Config/site.config", optional: false, reloadOnChange: false)
					.AddXmlFile("Config/site.Development.config", optional: false, reloadOnChange: false)
					.AddXmlFile("Config/meta.config", optional: false, reloadOnChange: false)
					.AddInMemoryCollection(new Dictionary<string, string>
					{
						["Root"] = "https://example.com/",
						["EnableStandardSitePublication"] = "true"
					})
					.Build();
				var paths = new DasBlogPathResolver(temporaryRoot, "Development", configuration);
				var fakePds = new FakeAtProtoPdsHandler { FailNextWriteCollection = failingCollection };
				var logs = new ExceptionLoggerProvider();
				using var server = new TestServer(new WebHostBuilder()
					.UseContentRoot(temporaryRoot)
					.UseWebRoot("wwwroot")
					.UseEnvironment("Development")
					.UseSetting(WebHostDefaults.ApplicationKey, typeof(Program).Assembly.GetName().Name)
					.ConfigureAppConfiguration((_, builder) => builder.AddConfiguration(configuration))
					.ConfigureServices((context, services) =>
					{
						services.AddDasBlogConfiguration(configuration, paths);
						services.Configure<TelemetryConfiguration>(options => options.DisableTelemetry = true);
						services.AddDasBlogSecurity(configuration);
						services.AddDasBlogWebServices(configuration);
						services.AddControllersWithViews().AddApplicationPart(typeof(HomeController).Assembly);
						services.AddDasBlogDataServices();
						services.AddDasBlogManagers();
						services.AddDasBlogServices(context.HostingEnvironment);
						services.AddHttpClient<AtProtoRepositoryClient>().ConfigurePrimaryHttpMessageHandler(() => fakePds);
						services.AddSingleton<IAtProtoConnection, FakeAtProtoConnection>();
						services.AddLogging(logging => logging.ClearProviders().AddProvider(logs));
					})
					.Configure(_ => { }));

				var settings = server.Services.GetRequiredService<IDasBlogSettings>();
				settings.SiteConfiguration.Root = "https://example.com/";
				settings.SiteConfiguration.EnableStandardSitePublication = true;
				settings.MetaTags.StandardSitePublicationUri = null;
				var meta = server.Services.GetRequiredService<IOptionsMonitor<MetaTags>>().CurrentValue;
				meta.StandardSitePublicationUri = null;
				var data = server.Services.GetRequiredService<newtelligence.DasBlog.Runtime.IBlogDataService>();
				var entry = data.GetEntryForEdit(PostId);
				entry.PublishToBluesky = true;
				entry.ImageUrl = null;
				entry.BlueskyPostUri = null;
				entry.StandardSiteDocumentUri = null;
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(entry));
				var originalTitle = entry.Title;
				var originalContent = entry.Content;
				var originalCreated = entry.CreatedUtc;
				var originalUrl = settings.GeneratePostUrl(entry);

				var queueConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
				{
					["ContentDir"] = Path.Combine(temporaryRoot, "retry-queue")
				}).Build();
				var queuePaths = new DasBlogPathResolver(temporaryRoot, "Development", queueConfiguration);
				var queue = new AtprotoPublicationQueue(queuePaths, server.Services.GetRequiredService<IAtomicFileWriter>(),
					server.Services.GetRequiredService<ILogger<AtprotoPublicationQueue>>());
				var workerLog = new RetryWorkerLogger();
				using var worker = new AtprotoPublicationWorker(queue, server.Services.GetRequiredService<IServiceScopeFactory>(), workerLog);
				queue.Enqueue(PostId, false);
				try
				{
					await worker.StartAsync(CancellationToken.None);
					await workerLog.Completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
				}
				finally
				{
					await worker.StopAsync(CancellationToken.None);
				}

				var failedOperation = failingCollection == "site.standard.document" ? "create Standard.site document" : "create Bluesky post";
				Assert.Contains(workerLog.Entries, item => item.Level == LogLevel.Error && item.Exception == null &&
					item.Message.Contains($"AT Protocol publication failed for entry {PostId}; retrying", StringComparison.Ordinal) &&
					item.Message.Contains(failedOperation + ", HTTP 503", StringComparison.Ordinal));
				var messages = logs.PublicationMessages.ToArray();
				var startMessage = $"Starting ATProto publication for entry {PostId} (delete: False).";
				var secondStart = Array.FindIndex(messages, 1, message => message == startMessage);
				Assert.True(secondStart > 0);
				var firstAttempt = messages.Take(secondStart).ToArray();
				Assert.Contains($"Publishing Bluesky announcement for entry {PostId}.", firstAttempt);
				if (failingCollection == "site.standard.document")
				{
					Assert.Contains($"Bluesky announcement written for entry {PostId}.", firstAttempt);
					Assert.Contains($"Publishing Standard.site document for entry {PostId}.", firstAttempt);
					Assert.DoesNotContain($"Standard.site document written for entry {PostId}.", firstAttempt);
					Assert.True(fakePds.Updates >= 2);
				}
				else
				{
					Assert.DoesNotContain($"Bluesky announcement written for entry {PostId}.", firstAttempt);
				}
				Assert.Contains($"Bluesky announcement written for entry {PostId}.", messages);
				Assert.Contains($"Standard.site document written for entry {PostId}.", messages);
				Assert.Empty(Directory.GetFiles(Path.Combine(queuePaths.ContentFolderPath, ".atproto-publication-queue"), "*.json"));
				Assert.Equal(3, fakePds.Creates);
				Assert.Equal(3, fakePds.RecordCount);
				var published = data.GetEntryForEdit(PostId);
				Assert.Equal(originalTitle, published.Title);
				Assert.Equal(originalContent, published.Content);
				Assert.Equal(originalCreated, published.CreatedUtc);
				Assert.Equal(originalUrl, settings.GeneratePostUrl(published));
				Assert.StartsWith("at://did:plc:abc/app.bsky.feed.post/", published.BlueskyPostUri);
				Assert.StartsWith("at://did:plc:abc/site.standard.document/", published.StandardSiteDocumentUri);
				var document = fakePds.GetValue("site.standard.document", published.StandardSiteDocumentUri.Split('/').Last());
				Assert.Equal(published.BlueskyPostUri, document["bskyPostRef"]["uri"].GetValue<string>());
			}
			finally
			{
				Directory.Delete(temporaryRoot, recursive: true);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task PublicationProcessor_HeroImage_PublishesAndRemovesStandardSiteCover(bool announceOnBluesky)
		{
			var temporaryRoot = Path.Combine(Path.GetTempPath(), "dasblog-cover-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(temporaryRoot);
			try
			{
				PrepareContentRoot(FindSourceRoot(), temporaryRoot, "darkly", false);
				using var configuration = (ConfigurationRoot)new ConfigurationBuilder()
					.SetBasePath(temporaryRoot)
					.AddXmlFile("Config/site.config", optional: false, reloadOnChange: false)
					.AddXmlFile("Config/site.Development.config", optional: false, reloadOnChange: false)
					.AddXmlFile("Config/meta.config", optional: false, reloadOnChange: false)
					.AddInMemoryCollection(new Dictionary<string, string>
					{
						["Root"] = "https://example.com/",
						["EnableStandardSitePublication"] = "true"
					})
					.Build();
				var paths = new DasBlogPathResolver(temporaryRoot, "Development", configuration);
				var fakePds = new FakeAtProtoPdsHandler();
				var fakeImages = new FakeCoverImageHandler();
				using var server = new TestServer(new WebHostBuilder()
					.UseContentRoot(temporaryRoot)
					.UseWebRoot("wwwroot")
					.UseEnvironment("Development")
					.ConfigureServices((context, services) =>
					{
						services.AddDasBlogConfiguration(configuration, paths);
						services.Configure<TelemetryConfiguration>(options => options.DisableTelemetry = true);
						services.AddDasBlogDataServices();
						services.AddDasBlogManagers();
						services.AddDasBlogServices(context.HostingEnvironment);
						services.AddHttpClient<AtProtoRepositoryClient>().ConfigurePrimaryHttpMessageHandler(() => fakePds);
						services.AddHttpClient<AtProtoImageLoader>().ConfigurePrimaryHttpMessageHandler(() => fakeImages);
						services.AddSingleton<IAtProtoConnection, FakeAtProtoConnection>();
					})
					.Configure(_ => { }));
				var data = server.Services.GetRequiredService<newtelligence.DasBlog.Runtime.IBlogDataService>();
				var entry = data.GetEntryForEdit(PostId);
				var created = entry.CreatedUtc;
				entry.Content = "<p>Gallery</p><img src=\"/content/binary/first.png\"><img class=\"hero-image\" src=\"/content/binary/hero.png\">";
				var content = entry.Content;
				entry.PublishToBluesky = announceOnBluesky;
				entry.ImageUrl = "/content/binary/cover.png";
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(entry));

				var processor = server.Services.GetRequiredService<IAtprotoPublicationProcessor>();
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				var published = data.GetEntryForEdit(PostId);
				var documentKey = published.StandardSiteDocumentUri.Split('/').Last();
				var document = fakePds.GetValue("site.standard.document", documentKey);
				Assert.Equal("test-image-cid", document["coverImage"]["ref"]["$link"].GetValue<string>());
				Assert.Equal("image/png", document["coverImage"]["mimeType"].GetValue<string>());
				Assert.Equal(1, fakePds.BlobUploads);
				Assert.Equal(1, fakeImages.Calls);
				Assert.Equal("/content/binary/cover.png", fakeImages.LastRequestUri.AbsolutePath);
				Assert.Equal(created, published.CreatedUtc);
				Assert.Equal(content, published.Content);
				if (announceOnBluesky)
				{
					var announcement = fakePds.GetValue("app.bsky.feed.post", published.BlueskyPostUri.Split('/').Last());
					Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(document["coverImage"], announcement["embed"]["external"]["thumb"]));
				}
				else
				{
					Assert.Null(document["bskyPostRef"]);
				}

				fakeImages.FailNext = true;
				await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(PostId, false, CancellationToken.None));
				Assert.Equal("test-image-cid", fakePds.GetValue("site.standard.document", documentKey)["coverImage"]["ref"]["$link"].GetValue<string>());
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Equal(2, fakePds.BlobUploads);
				published.ImageUrl = null;
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
				fakeImages.FailNext = true;
				await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(PostId, false, CancellationToken.None));
				if (announceOnBluesky)
				{
					var announcement = fakePds.GetValue("app.bsky.feed.post", published.BlueskyPostUri.Split('/').Last());
					Assert.Null(announcement["embed"]["external"]["thumb"]);
				}
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Equal("/content/binary/hero.png", fakeImages.LastRequestUri.AbsolutePath);
				Assert.NotNull(fakePds.GetValue("site.standard.document", documentKey)["coverImage"]);
				if (announceOnBluesky)
				{
					var announcement = fakePds.GetValue("app.bsky.feed.post", published.BlueskyPostUri.Split('/').Last());
					Assert.Null(announcement["embed"]["external"]["thumb"]);
				}

				published = data.GetEntryForEdit(PostId);
				published.Content = "<p>Gallery</p><img src=\"/content/binary/first.png\">";
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Equal("/content/binary/first.png", fakeImages.LastRequestUri.AbsolutePath);
				Assert.NotNull(fakePds.GetValue("site.standard.document", documentKey)["coverImage"]);

				published = data.GetEntryForEdit(PostId);
				published.Content = "<img src=\"https://other.example/cover.png\">";
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Null(fakePds.GetValue("site.standard.document", documentKey)["coverImage"]);
				published = data.GetEntryForEdit(PostId);
				published.Content = "<p>No images</p>";
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Null(fakePds.GetValue("site.standard.document", documentKey)["coverImage"]);
				published = data.GetEntryForEdit(PostId);
				published.Content = "<img src=\"/content/binary/first.png\">";
				published.ImageUrl = "https://other.example/cover.png";
				Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
				await processor.ProcessAsync(PostId, false, CancellationToken.None);
				Assert.Null(fakePds.GetValue("site.standard.document", documentKey)["coverImage"]);
				Assert.Equal(4, fakePds.BlobUploads);
				Assert.Equal(6, fakeImages.Calls);
			}
			finally
			{
				Directory.Delete(temporaryRoot, recursive: true);
			}
		}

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
					.AddInMemoryCollection(new Dictionary<string, string>
					{
						["AtProto:AppPassword"] = "test-password"
					})
					.Build();
				var errors = new ExceptionLoggerProvider();
				var fakePds = new FakeAtProtoPdsHandler();
				var fakeBluesky = new FakeBlueskyHandler();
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
						services.AddHttpClient<BlueskyRepliesService>().ConfigurePrimaryHttpMessageHandler(() => fakeBluesky);
						services.AddHttpClient<AtProtoRepositoryClient>().ConfigurePrimaryHttpMessageHandler(() => fakePds);
						services.AddSingleton<IAtProtoConnection, FakeAtProtoConnection>();
						services.AddSingleton<IAtProtoReplyFilterProvider, FakeAtProtoReplyFilterProvider>();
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
				if (theme == "darkly" && !summary)
				{
					await AssertInvalidFeedSettingsRejected(client, paths.SiteConfigFilePath, paths.MetaConfigFilePath);
					using var didEndpoint = await client.GetAsync("/.well-known/atproto-did");
					Assert.Equal(HttpStatusCode.NotFound, didEndpoint.StatusCode);

					settings.SiteConfiguration.EnableStandardSitePublication = false;
					using var disabled = await client.GetAsync("/.well-known/site.standard.publication");
					Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);

					settings.SiteConfiguration.EnableStandardSitePublication = true;
					settings.MetaTags.StandardSitePublicationUri = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/site.standard.publication/self";
					var originalRoot = settings.SiteConfiguration.Root;
					settings.SiteConfiguration.Root = "https://example.com/blog/";
					using var pathResult = await client.GetAsync("/.well-known/site.standard.publication/blog");
					Assert.Equal(HttpStatusCode.OK, pathResult.StatusCode);
					Assert.Equal(settings.MetaTags.StandardSitePublicationUri, await pathResult.Content.ReadAsStringAsync());
					using var wrongPath = await client.GetAsync("/.well-known/site.standard.publication/other");
					Assert.Equal(HttpStatusCode.NotFound, wrongPath.StatusCode);
					settings.SiteConfiguration.Root = originalRoot;
					settings.SiteConfiguration.EnableStandardSitePublication = false;
					settings.MetaTags.StandardSitePublicationUri = null;
				}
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
				var unpinnedId = Guid.NewGuid().ToString();
				configuration.Providers.Last().Set("PostPinnedToHomePage", unpinnedId);
				settings.SiteConfiguration.PostPinnedToHomePage = unpinnedId;
				using var unpinnedPost = await client.GetAsync("/post/" + PostId);
				Assert.Equal(HttpStatusCode.OK, unpinnedPost.StatusCode);
				var postHtml = await unpinnedPost.Content.ReadAsStringAsync();
				Assert.Contains("<div class=\"dbc-post-content\"><p>INTRO_MARKER", postHtml);
				Assert.Contains("FULL_BODY_MARKER", postHtml);
				if (theme == "darkly" && !summary)
				{
					var data = server.Services.GetRequiredService<newtelligence.DasBlog.Runtime.IBlogDataService>();
					var entry = data.GetEntryForEdit(PostId);
					var created = entry.CreatedUtc;
					var modified = entry.ModifiedUtc;
					entry.PublishToBluesky = true;
					entry.BlueskyPostUri = "at://did:plc:abc/app.bsky.feed.post/root";
					entry.StandardSiteDocumentUri = "at://did:plc:abc/site.standard.document/post-one";
					entry.BlueskySummary = "Summary";
					entry.BlueskyImageUrl = "https://example.com/image.jpg";
					Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(entry));
					using (var savedEntryFile = File.OpenRead(Path.Combine(temporaryRoot, "content", "2003-07-31.dayentry.xml")))
					{
						var serializer = new System.Xml.Serialization.XmlSerializer(typeof(newtelligence.DasBlog.Runtime.DayEntry));
						var day = (newtelligence.DasBlog.Runtime.DayEntry)serializer.Deserialize(savedEntryFile);
						var reloaded = day.Entries[PostId];
						Assert.Equal(created, reloaded.CreatedUtc);
						Assert.Equal(modified, reloaded.ModifiedUtc);
						Assert.True(reloaded.PublishToBluesky);
						Assert.Equal(entry.BlueskyPostUri, reloaded.BlueskyPostUri);
						Assert.Equal(entry.StandardSiteDocumentUri, reloaded.StandardSiteDocumentUri);
						Assert.Equal(entry.BlueskySummary, reloaded.BlueskySummary);
						Assert.Equal(entry.BlueskyImageUrl, reloaded.BlueskyImageUrl);
					}
					configuration.Providers.Last().Set("EnableStandardSitePublication", "true");
					configuration.Providers.Last().Set("StandardSitePublicationUri", "at://did:plc:abc/site.standard.publication/self");
					configuration.Providers.Last().Set("ShowCommentsWhenViewingEntry", "true");
					configuration.Providers.Last().Set("EnableBlueskyReplies", "true");
					settings.SiteConfiguration.EnableStandardSitePublication = true;
					settings.MetaTags.StandardSitePublicationUri = "at://did:plc:abc/site.standard.publication/self";
					settings.SiteConfiguration.ShowCommentsWhenViewingEntry = true;
					settings.SiteConfiguration.EnableBlueskyReplies = true;
					using var replyPage = await client.GetAsync("/post/" + PostId);
					var replyHtml = await replyPage.Content.ReadAsStringAsync();
					Assert.Equal(HttpStatusCode.OK, replyPage.StatusCode);
					Assert.Contains($"<link rel=\"site.standard.document\" href=\"{entry.StandardSiteDocumentUri}\"", replyHtml.Split("</head>")[0]);
					Assert.Contains("alice.bsky.social", replyHtml);
					Assert.Contains("1 direct reply on Bluesky", replyHtml);
					Assert.Contains("SITE_NESTED_REPLY_MARKER", replyHtml);
					Assert.Contains("alt=\"alice.bsky.social avatar\"", replyHtml);
					Assert.Contains("https://cdn.bsky.app/nested-avatar.jpg", replyHtml);
					Assert.Contains("uri=" + Uri.EscapeDataString(entry.BlueskyPostUri), fakeBluesky.LastRequestUri.Query);
					Assert.Contains("&lt;script&gt;unsafe&lt;/script&gt;", replyHtml);
					Assert.DoesNotContain("<script>unsafe</script>", replyHtml);

					var filterProvider = (FakeAtProtoReplyFilterProvider)server.Services.GetRequiredService<IAtProtoReplyFilterProvider>();
					filterProvider.Failure = new ArgumentException("The PEM is invalid.", "pem", new CryptographicException("Key import failed."));
					using (var failedReplyPage = await client.GetAsync("/post/" + PostId))
					{
						var failedReplyHtml = await failedReplyPage.Content.ReadAsStringAsync();
						Assert.Equal(HttpStatusCode.OK, failedReplyPage.StatusCode);
						Assert.Contains(PostTitle, failedReplyHtml);
						Assert.Contains("FULL_BODY_MARKER", failedReplyHtml);
						Assert.Contains("Bluesky replies are hidden until DasBlog can verify", failedReplyHtml);
						Assert.DoesNotContain("SITE_NESTED_REPLY_MARKER", failedReplyHtml);
					}
					filterProvider.Failure = null;

					configuration.Providers.Last().Set("PostPinnedToHomePage", PostId);
					settings.SiteConfiguration.PostPinnedToHomePage = PostId;
					server.Services.GetRequiredService<IMemoryCache>().Remove(PostListViewModelService.FrontPageCacheKey);
					foreach (var summaryMode in new[] { false, true })
					{
						configuration.Providers.Last().Set("ShowItemSummaryInAggregatedViews", summaryMode.ToString());
						settings.SiteConfiguration.ShowItemSummaryInAggregatedViews = summaryMode;
						using var pinnedPage = await client.GetAsync("/");
						var pinnedHtml = await pinnedPage.Content.ReadAsStringAsync();
						Assert.Contains($"<link rel=\"site.standard.document\" href=\"{entry.StandardSiteDocumentUri}\"", pinnedHtml.Split("</head>")[0]);
						Assert.Contains("alice.bsky.social", pinnedHtml);
					}
					configuration.Providers.Last().Set("PostPinnedToHomePage", unpinnedId);
					configuration.Providers.Last().Set("ShowItemSummaryInAggregatedViews", "False");
					settings.SiteConfiguration.PostPinnedToHomePage = unpinnedId;
					settings.SiteConfiguration.ShowItemSummaryInAggregatedViews = false;
					server.Services.GetRequiredService<IMemoryCache>().Remove(PostListViewModelService.FrontPageCacheKey);

					configuration.Providers.Last().Set("EnableBlueskyReplies", "false");
					configuration.Providers.Last().Set("EnableStandardSitePublication", "false");
					settings.SiteConfiguration.EnableBlueskyReplies = false;
					settings.SiteConfiguration.EnableStandardSitePublication = false;
					using var disabledPage = await client.GetAsync("/post/" + PostId);
					var disabledHtml = await disabledPage.Content.ReadAsStringAsync();
					Assert.DoesNotContain("alice.bsky.social", disabledHtml);
					Assert.DoesNotContain("site.standard.document", disabledHtml);
					configuration.Providers.Last().Set("EnableStandardSitePublication", "true");
					configuration.Providers.Last().Set("StandardSitePublicationUri", null);
					settings.SiteConfiguration.EnableStandardSitePublication = true;
					settings.MetaTags.StandardSitePublicationUri = null;
					using var noPublication = await client.GetAsync("/post/" + PostId);
					Assert.DoesNotContain("site.standard.document", await noPublication.Content.ReadAsStringAsync());

					var publish = data.GetEntryForEdit(PostId);
					publish.BlueskyPostUri = null;
					publish.StandardSiteDocumentUri = null;
					publish.BlueskyImageUrl = null;
					publish.ImageUrl = null;
					Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(publish));
					configuration.Providers.Last().Set("Root", "https://example.com/");
					configuration.Providers.Last().Set("AtprotoAccountHandle", "alice.bsky.social");
					configuration.Providers.Last().Set("AtprotoPdsOrigin", "https://pds.example");
					configuration.Providers.Last().Set("StandardSitePublicationUri", null);
					settings.SiteConfiguration.Root = "https://example.com/";
					settings.SiteConfiguration.AtprotoAccountHandle = "alice.bsky.social";
					settings.SiteConfiguration.AtprotoPdsOrigin = "https://pds.example";
					using var metadataResponse = await client.GetAsync("/atproto/oauth/client-metadata.json");
					Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);
					var metadata = System.Text.Json.Nodes.JsonNode.Parse(await metadataResponse.Content.ReadAsStringAsync());
					Assert.Equal("https://example.com/atproto/oauth/client-metadata.json", metadata["client_id"].GetValue<string>());
					Assert.Equal("private_key_jwt", metadata["token_endpoint_auth_method"].GetValue<string>());
					Assert.Null(metadata["jwks"]["keys"][0]["d"]);
					var previousFeedUri = settings.MetaTags.BlueskyFeedUri;
					var sessionPath = Path.Combine(paths.ContentFolderPath, ".atproto", "oauth", "session.dat");
					File.WriteAllText(sessionPath, "invalid-protected-session");
					const string feedUri = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/blog";
					configuration.Providers.Last().Set("BlueskyFeedUri", feedUri);
					settings.MetaTags.BlueskyFeedUri = feedUri;
					using var settingsResponse = await client.GetAsync("/admin/settings?theme-test-auth=admin");
					Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);
					var settingsHtml = await settingsResponse.Content.ReadAsStringAsync();
					Assert.Contains("The saved Bluesky connection cannot be read", settingsHtml);
					Assert.Contains("Feed status has not been checked", settingsHtml);
					Assert.DoesNotContain("href=\"https://bsky.app/profile/did:plc:ewvi7nxzyoun6zhxrhs64oiz/feed/blog\"", WebUtility.HtmlDecode(settingsHtml));
					configuration.Providers.Last().Set("BlueskyFeedUri", previousFeedUri);
					settings.MetaTags.BlueskyFeedUri = previousFeedUri;
					File.Delete(sessionPath);
					var metaTags = server.Services.GetRequiredService<IOptionsMonitor<MetaTags>>().CurrentValue;
					metaTags.StandardSitePublicationUri = "at://did:plc:abc/site.standard.publication/blog";
					var processor = server.Services.GetRequiredService<IAtprotoPublicationProcessor>();
					await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessAsync(PostId, false, CancellationToken.None));
					Assert.Equal(0, fakePds.RecordCount);
					metaTags.StandardSitePublicationUri = null;
					await processor.EnsureStandardSitePublicationAsync(monitor.CurrentValue, metaTags, CancellationToken.None);
					var publicationUri = metaTags.StandardSitePublicationUri;
					Assert.StartsWith("at://did:plc:abc/site.standard.publication/", publicationUri);
					Assert.True(AtProtoRecordKeys.IsTid(publicationUri.Split('/').Last()));
					Assert.Equal(publicationUri, XDocument.Load(paths.MetaConfigFilePath).Root.Element("StandardSitePublicationUri").Value);
					Assert.Equal("https://example.com", fakePds.GetValue("site.standard.publication", publicationUri.Split('/').Last())["dasblogSiteUrl"].GetValue<string>());
					var modifiedAfterConcurrentEdit = default(DateTime);
					fakePds.AfterNextWrite = () =>
					{
						var edited = data.GetEntryForEdit(PostId);
						edited.Description = "Concurrent description";
						Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(edited));
						modifiedAfterConcurrentEdit = data.GetEntryForEdit(PostId).ModifiedUtc;
					};
					await processor.ProcessAsync(PostId, false, CancellationToken.None);
					var published = data.GetEntryForEdit(PostId);
					Assert.Equal("Concurrent description", published.Description);
					Assert.Equal(created, published.CreatedUtc);
					Assert.Equal(modifiedAfterConcurrentEdit, published.ModifiedUtc);
					Assert.Equal(3, fakePds.RecordCount);
					Assert.Equal(3, fakePds.Creates);
					Assert.StartsWith("at://did:plc:abc/app.bsky.feed.post/", published.BlueskyPostUri);
					Assert.StartsWith("at://did:plc:abc/site.standard.document/", published.StandardSiteDocumentUri);
					var documentKey = published.StandardSiteDocumentUri.Split('/').Last();
					var document = fakePds.GetValue("site.standard.document", documentKey);
					Assert.Null(document["content"]);
					Assert.Null(document["textContent"]);
					Assert.Equal(metaTags.StandardSitePublicationUri, document["site"].GetValue<string>());
					Assert.Equal(published.BlueskyPostUri, document["bskyPostRef"]["uri"].GetValue<string>());

					published.Description = "Updated description";
					Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
					fakePds.FailNextWriteCollection = "site.standard.document";
					errors.PublicationMessages.Clear();
					await Assert.ThrowsAsync<AtprotoRequestException>(() => processor.ProcessAsync(PostId, false, CancellationToken.None));
					Assert.Contains($"Bluesky announcement written for entry {PostId}.", errors.PublicationMessages);
					Assert.Contains($"Publishing Standard.site document for entry {PostId}.", errors.PublicationMessages);
					Assert.DoesNotContain($"Standard.site document written for entry {PostId}.", errors.PublicationMessages);
					Assert.Equal(3, fakePds.RecordCount);
					await processor.ProcessAsync(PostId, false, CancellationToken.None);
					Assert.Contains($"Standard.site document written for entry {PostId}.", errors.PublicationMessages);
					Assert.Equal(3, fakePds.RecordCount);
					Assert.Equal(6, fakePds.Updates);
					Assert.Equal("Updated description", fakePds.GetValue("site.standard.document", documentKey)["description"].GetValue<string>());
					Assert.Equal(created, data.GetEntryForEdit(PostId).CreatedUtc);

					var announcementKey = published.BlueskyPostUri.Split('/').Last();
					var announcement = fakePds.GetValue("app.bsky.feed.post", announcementKey);
					var ownership = announcement["dasblogEntryId"].GetValue<string>();
					announcement["dasblogEntryId"] = "another-owner";
					await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessAsync(PostId, false, CancellationToken.None));
					Assert.Equal("another-owner", announcement["dasblogEntryId"].GetValue<string>());
					announcement["dasblogEntryId"] = ownership;
					using (var cancelled = new CancellationTokenSource())
					{
						cancelled.Cancel();
						await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.ProcessAsync(PostId, false, cancelled.Token));
					}

					published = data.GetEntryForEdit(PostId);
					published.IsPublic = false;
					Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
					var originalPrincipal = Thread.CurrentPrincipal;
					try
					{
						Thread.CurrentPrincipal = null;
						await processor.ProcessAsync(PostId, false, CancellationToken.None);
						Assert.Equal(2, fakePds.Deletes);
						Assert.Equal(1, fakePds.RecordCount);
						Thread.CurrentPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "admin") }, "test"));
						published = data.GetEntryForEdit(PostId);
						published.IsPublic = true;
						Assert.Equal(newtelligence.DasBlog.Runtime.EntrySaveState.Updated, data.SaveEntry(published));
					}
					finally
					{
						Thread.CurrentPrincipal = originalPrincipal;
					}
					await processor.ProcessAsync(PostId, false, CancellationToken.None);
					Assert.Equal(3, fakePds.RecordCount);
					await processor.ProcessAsync(PostId, true, CancellationToken.None);
					Assert.Equal(4, fakePds.Deletes);
					Assert.Equal(1, fakePds.RecordCount);

					fakePds.AccountDid = "did:plc:abcdefghijklmnopqrstuvwx";
					var originalSiteTitle = settings.SiteConfiguration.Title;
					var originalSiteDescription = settings.SiteConfiguration.Description;
					settings.SiteConfiguration.Title = "Mark Downie - PoppaString";
					settings.SiteConfiguration.Description = "Site description default";
					configuration.Providers.Last().Set("EnableBlueskyFeed", "true");
					configuration.Providers.Last().Set("BlueskyFeedUri", $"at://{fakePds.AccountDid}/app.bsky.feed.generator/blog");
					configuration.Providers.Last().Set("BlueskyFeedServiceDid", "did:web:feeds.example.com");
					settings.SiteConfiguration.EnableBlueskyFeed = true;
					settings.MetaTags.BlueskyFeedUri = $"at://{fakePds.AccountDid}/app.bsky.feed.generator/blog";
					settings.MetaTags.BlueskyFeedServiceDid = "did:web:feeds.example.com";
					var feedPublisher = server.Services.GetRequiredService<AtProtoFeedPublisher>();
					Assert.Equal(settings.MetaTags.BlueskyFeedUri, await feedPublisher.PublishAsync(CancellationToken.None));
					var feed = fakePds.GetValue("app.bsky.feed.generator", "blog");
					Assert.Equal("Mark Downie - PoppaStrin", feed["displayName"].GetValue<string>());
					Assert.Equal("Site description default", feed["description"].GetValue<string>());
					Assert.Equal("did:web:feeds.example.com", feed["did"].GetValue<string>());
					var feedCreatedAt = feed["createdAt"].GetValue<string>();
					settings.SiteConfiguration.Title = "Updated blog";
					settings.SiteConfiguration.Description = "Updated description";
					await feedPublisher.PublishAsync(CancellationToken.None);
					feed = fakePds.GetValue("app.bsky.feed.generator", "blog");
					Assert.Equal("Updated blog", feed["displayName"].GetValue<string>());
					Assert.Equal("Updated description", feed["description"].GetValue<string>());
					Assert.Equal(feedCreatedAt, feed["createdAt"].GetValue<string>());
					settings.MetaTags.BlueskyFeedServiceDid = "did:web:other.example.com";
					await Assert.ThrowsAsync<InvalidOperationException>(() => feedPublisher.PublishAsync(CancellationToken.None));
					Assert.Equal(AtProtoFeedStatus.OtherService, await feedPublisher.GetStatusAsync(CancellationToken.None));
					await Assert.ThrowsAsync<InvalidOperationException>(() => feedPublisher.DeleteAsync(CancellationToken.None));
					Assert.Equal("did:web:feeds.example.com", fakePds.GetValue("app.bsky.feed.generator", "blog")["did"].GetValue<string>());
					settings.MetaTags.BlueskyFeedServiceDid = "did:web:feeds.example.com";
					configuration.Providers.Last().Set("EnableBlueskyFeed", "false");
					settings.SiteConfiguration.EnableBlueskyFeed = false;
					Assert.Equal(AtProtoFeedStatus.Published, await feedPublisher.GetStatusAsync(CancellationToken.None));
					var originalAccount = fakePds.AccountDid;
					fakePds.AccountDid = "did:plc:bbbbbbbbbbbbbbbbbbbbbbbb";
					await Assert.ThrowsAsync<InvalidOperationException>(() => feedPublisher.DeleteAsync(CancellationToken.None));
					fakePds.AccountDid = originalAccount;
					var repository = server.Services.GetRequiredService<AtProtoRepositoryClient>();
					var session = await server.Services.GetRequiredService<IAtProtoConnection>().ConnectAsync(CancellationToken.None);
					await repository.CreateRecordAsync(session, "app.bsky.feed.post", "existing", new System.Text.Json.Nodes.JsonObject { ["text"] = "Existing post" }, CancellationToken.None);
					var tokenHeader = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
					var tokenPayload = Base64UrlEncoder.Encode(System.Text.Json.JsonSerializer.Serialize(new { sub = fakePds.AccountDid, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() }));
					var oauthStore = server.Services.GetRequiredService<AtProtoOAuthStore>();
					oauthStore.Save(new DPoPAccessCredentials(new Uri("https://pds.example"), tokenHeader + "." + tokenPayload + ".AA", "test-refresh", JsonWebKeys.CreateECDsaJson(), "test-nonce"));
					using var feedSettings = await client.GetAsync("/admin/settings?theme-test-auth=admin");
					var feedSettingsHtml = WebUtility.HtmlDecode(await feedSettings.Content.ReadAsStringAsync());
					Assert.Contains("Saved feed service: <strong>Disabled</strong>", feedSettingsHtml);
					Assert.Contains("href=\"https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx/feed/blog\"", feedSettingsHtml);
					Assert.Contains("Confirm delete feed", feedSettingsHtml);
					using var rejectedDelete = await client.PostAsync("/admin/atproto/delete-feed?theme-test-auth=admin", new FormUrlEncodedContent(new Dictionary<string, string>()));
					Assert.Equal(HttpStatusCode.BadRequest, rejectedDelete.StatusCode);
					using var tokenResponse = await client.GetAsync("/preview-test-token?theme-test-auth=admin");
					var token = await tokenResponse.Content.ReadAsStringAsync();
					using var deleteRequest = new HttpRequestMessage(HttpMethod.Post, "/admin/atproto/delete-feed?theme-test-auth=admin");
					deleteRequest.Headers.Add("Cookie", tokenResponse.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
					deleteRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
					using var deletedResponse = await client.SendAsync(deleteRequest);
					Assert.Equal(HttpStatusCode.Redirect, deletedResponse.StatusCode);
					Assert.Equal(AtProtoFeedStatus.NotFound, await feedPublisher.GetStatusAsync(CancellationToken.None));
					using var missingSettings = await client.GetAsync("/admin/settings?theme-test-auth=admin");
					var missingSettingsHtml = WebUtility.HtmlDecode(await missingSettings.Content.ReadAsStringAsync());
					Assert.Contains("No feed declaration exists on Bluesky", missingSettingsHtml);
					Assert.DoesNotContain("href=\"https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx/feed/blog\"", missingSettingsHtml);
					Assert.DoesNotContain("Confirm delete feed", missingSettingsHtml);
					Assert.False(await feedPublisher.DeleteAsync(CancellationToken.None));
					Assert.Equal(2, fakePds.RecordCount);
					Assert.Equal("Existing post", fakePds.GetValue("app.bsky.feed.post", "existing")["text"].GetValue<string>());
					configuration.Providers.Last().Set("EnableBlueskyFeed", "true");
					settings.SiteConfiguration.EnableBlueskyFeed = true;
					await feedPublisher.PublishAsync(CancellationToken.None);
					Assert.Equal(AtProtoFeedStatus.Published, await feedPublisher.GetStatusAsync(CancellationToken.None));
					using var restoredSettings = await client.GetAsync("/admin/settings?theme-test-auth=admin");
					Assert.Contains("Saved feed service: <strong>Enabled</strong>", WebUtility.HtmlDecode(await restoredSettings.Content.ReadAsStringAsync()));
					oauthStore.Delete();
					settings.SiteConfiguration.Root = "http://localhost/";
					settings.SiteConfiguration.Title = originalSiteTitle;
					settings.SiteConfiguration.Description = originalSiteDescription;
					settings.SiteConfiguration.EnableStandardSitePublication = false;
				}
				await AssertPreview(client, false);
				if (theme == "darkly" && !summary)
				{
					await AssertPublishedTitleWarning(client, server.Services.GetRequiredService<newtelligence.DasBlog.Runtime.IBlogDataService>());
				}
				output.WriteLine($"PASS: {initialTheme} -> {theme}, summary={summary}; baseline/immediate/reloaded home=200; persisted theme and rebound options verified.");
			}
			finally
			{
				// Only this test's unique temporary root is ever deleted.
				Directory.Delete(temporaryRoot, recursive: true);
			}
		}

		private static async Task AssertInvalidFeedSettingsRejected(HttpClient client, string sitePath, string metaPath)
		{
			var originalSite = File.ReadAllText(sitePath);
			Assert.False(File.Exists(metaPath));
			using var tokenResponse = await client.GetAsync("/preview-test-token?theme-test-auth=admin");
			var token = await tokenResponse.Content.ReadAsStringAsync();
			using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/settings?theme-test-auth=admin");
			request.Headers.Add("Cookie", tokenResponse.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
			request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["__RequestVerificationToken"] = token,
				["SiteConfig.Title"] = "Test site",
				["SiteConfig.Root"] = "https://example.com/",
				["SiteConfig.FrontPageDayCount"] = "1",
				["SiteConfig.FrontPageEntryCount"] = "1",
				["SiteConfig.EntriesPerPage"] = "1",
				["SiteConfig.RssDayCount"] = "1",
				["SiteConfig.RssMainEntryCount"] = "1",
				["SiteConfig.RssEntryCount"] = "1",
				["SiteConfig.DaysCommentsAllowed"] = "1",
				["SiteConfig.ContentDir"] = "content",
				["SiteConfig.LogDir"] = "logs",
				["SiteConfig.BinariesDir"] = "binary",
				["SiteConfig.ValidCommentTags[0].Tag[0].Name"] = "b",
				["SiteConfig.EnableBlueskyFeed"] = "true",
				["MetaConfig.BlueskyFeedUri"] = "invalid",
				["MetaConfig.BlueskyFeedServiceDid"] = "invalid"
			});
			using var response = await client.SendAsync(request);
			var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.Contains("Connect a Bluesky account before enabling a custom feed.", html);
			Assert.Contains("A valid public HTTPS site URL is needed to serve the feed.", html);
			Assert.Equal(originalSite, File.ReadAllText(sitePath));
			Assert.False(File.Exists(metaPath));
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

		private static async Task AssertPublishedTitleWarning(HttpClient client, newtelligence.DasBlog.Runtime.IBlogDataService data)
		{
			var entry = data.GetEntryForEdit(PostId);
			using var tokenResponse = await client.GetAsync("/preview-test-token?theme-test-auth=admin");
			var token = await tokenResponse.Content.ReadAsStringAsync();
			using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/post/edit?theme-test-auth=admin");
			request.Headers.Add("Cookie", tokenResponse.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
			request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["__RequestVerificationToken"] = token,
				["EntryId"] = PostId,
				["Title"] = "Changed test title",
				["Content"] = "UNSAVED_WARNING_BODY",
				["CreatedDateTime"] = entry.CreatedUtc.ToString("o"),
				["IsPublic"] = "true",
				["submit"] = "Save"
			});
			using var response = await client.SendAsync(request);
			var html = await response.Content.ReadAsStringAsync();
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.Contains("Confirm published post change", html);
			Assert.Contains("Current URL:", html);
			Assert.Contains("Proposed URL:", html);
			Assert.Contains("value=\"ConfirmLinkChange\"", html);
			Assert.Contains("UNSAVED_WARNING_BODY", html);
			Assert.Equal(entry.Title, data.GetEntryForEdit(PostId).Title);
			Assert.Equal(entry.CreatedUtc, data.GetEntryForEdit(PostId).CreatedUtc);

			var created = entry.CreatedUtc;
			var document = new HtmlAgilityPack.HtmlDocument();
			document.LoadHtml(html);
			var fields = new Dictionary<string, string>
			{
				["__RequestVerificationToken"] = token,
				["EntryId"] = PostId,
				["Title"] = "Changed test title",
				["Content"] = "UNSAVED_WARNING_BODY",
				["CreatedDateTime"] = created.ToString("o"),
				["IsPublic"] = "true",
				["submit"] = "ConfirmLinkChange"
			};
			foreach (var name in new[] { "confirmedOriginalTitle", "confirmedOriginalUrl", "confirmedNewTitle", "confirmedNewUrl" })
			{
				fields[name] = WebUtility.HtmlDecode(document.DocumentNode.SelectSingleNode($"//input[@name='{name}']").GetAttributeValue("value", null));
			}
			using var confirmRequest = new HttpRequestMessage(HttpMethod.Post, "/admin/post/edit?theme-test-auth=admin");
			confirmRequest.Headers.Add("Cookie", tokenResponse.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
			confirmRequest.Content = new FormUrlEncodedContent(fields);
			using var confirmed = await client.SendAsync(confirmRequest);
			Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
			var saved = data.GetEntryForEdit(PostId);
			Assert.Equal("Changed test title", saved.Title);
			Assert.Equal("UNSAVED_WARNING_BODY", saved.Content);
			Assert.Equal(created, saved.CreatedUtc);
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

		private sealed class FakeCoverImageHandler : HttpMessageHandler
		{
			public int Calls { get; private set; }
			public bool FailNext { get; set; }
			public Uri LastRequestUri { get; private set; }

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Calls++;
				LastRequestUri = request.RequestUri;
				if (FailNext)
				{
					FailNext = false;
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
				}
				var content = new ByteArrayContent(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 });
				content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
			}
		}

		private sealed class FakeBlueskyHandler : HttpMessageHandler
		{
			public Uri LastRequestUri { get; private set; }

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				LastRequestUri = request.RequestUri;
				const string json = """
					{"thread":{"$type":"app.bsky.feed.defs#threadViewPost","post":{"replyCount":1},"replies":[{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/reply","author":{"did":"did:plc:abc","handle":"alice.bsky.social"},"record":{"text":"<script>unsafe</script>","createdAt":"2026-01-02T03:04:05Z"}},"replies":[{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/nested-reply","author":{"did":"did:plc:abc","handle":"alice.bsky.social","avatar":"https://cdn.bsky.app/nested-avatar.jpg"},"record":{"text":"SITE_NESTED_REPLY_MARKER"}}}] }]}}
					""";
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
			}
		}

		private sealed class RetryWorkerLogger : ILogger<AtprotoPublicationWorker>
		{
			public ConcurrentQueue<(LogLevel Level, string Message, Exception Exception)> Entries { get; } = new();
			public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
			public bool IsEnabled(LogLevel logLevel) => true;
			public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
			{
				var message = formatter(state, exception);
				Entries.Enqueue((logLevel, message, exception));
				if (logLevel == LogLevel.Information && message == $"ATProto publication job completed for entry {PostId}.")
					Completed.TrySetResult();
			}
		}

		// Capture exceptions from activation/rendering and publication diagnostics.
		private sealed class ExceptionLoggerProvider : ILoggerProvider
		{
			public ConcurrentQueue<Exception> Exceptions { get; } = new ConcurrentQueue<Exception>();
			public ConcurrentQueue<string> PublicationMessages { get; } = new ConcurrentQueue<string>();
			public ILogger CreateLogger(string categoryName) => new ExceptionLogger(Exceptions,
				categoryName == typeof(AtProtoPublicationProcessor).FullName ? PublicationMessages : null);
			public void Dispose() { }

			private sealed class ExceptionLogger : ILogger
			{
				private readonly ConcurrentQueue<Exception> exceptions;
				private readonly ConcurrentQueue<string> messages;
				public ExceptionLogger(ConcurrentQueue<Exception> exceptions, ConcurrentQueue<string> messages)
				{
					this.exceptions = exceptions;
					this.messages = messages;
				}
				public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
				public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error || (messages != null && logLevel >= LogLevel.Information);
				public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
				{
					if (exception != null) exceptions.Enqueue(exception);
					if (messages != null) messages.Enqueue(formatter(state, exception));
				}
			}
		}
		internal static void CopyTree(string source, string destination)
		{
			Directory.CreateDirectory(destination);
			foreach (var file in Directory.EnumerateFiles(source))
				File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
			foreach (var directory in Directory.EnumerateDirectories(source))
				CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)));
		}
	}
}
