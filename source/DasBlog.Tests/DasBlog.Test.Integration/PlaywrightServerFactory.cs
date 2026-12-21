using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DasBlog.Web;
using DasBlog.Services.AtProto;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.FileManagement;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DasBlog.Test.Integration
{
	public class PlaywrightServerFactory<TEntryPoint> : WebApplicationFactory<Program> where TEntryPoint : class
	{
		private IHost _host;
		private string _contentRoot;
		public string RootUri { get; set; }
		public IServiceProvider HostServices => _host?.Services;

		public PlaywrightServerFactory()
		{
			if (AreWe.InDockerOrBuildServer) return;

			_contentRoot = Path.Combine(Path.GetTempPath(), "dasblog-playwright-" + Guid.NewGuid().ToString("N"));
			try
			{
				var sourceRoot = ThemeActivationRenderingTests.FindSourceRoot();
				var web = Path.Combine(sourceRoot, "DasBlog.Web");
				ThemeActivationRenderingTests.PrepareContentRoot(sourceRoot, _contentRoot, "darkly", false);
				ThemeActivationRenderingTests.CopyTree(Path.Combine(web, "wwwroot"), Path.Combine(_contentRoot, "wwwroot"));
				File.Delete(Path.Combine(_contentRoot, "content", "2003-07-31.dayentry.xml"));
				File.Copy(Path.Combine(web, "content", "2025-06-21.dayentry.xml"), Path.Combine(_contentRoot, "content", "2025-06-21.dayentry.xml"));
				File.Copy(Path.Combine(web, "appsettings.json"), Path.Combine(_contentRoot, "appsettings.json"));
				File.Copy(Path.Combine(web, "Config", "IISUrlRewrite.config"), Path.Combine(_contentRoot, "Config", "IISUrlRewrite.config"));
				var sitePath = Path.Combine(_contentRoot, "Config", "site.Development.config");
				var site = XDocument.Load(sitePath);
				site.Root.SetElementValue("PostPinnedToHomePage", "");
				site.Root.SetElementValue("CookieConsentEnabled", "true");
				site.Root.SetElementValue("EnableCommentDays", "false");
				site.Save(sitePath);
				var securityPath = Path.Combine(_contentRoot, "Config", "siteSecurity.Development.config");
				var security = XDocument.Load(securityPath);
				security.Root.Element("Users").Element("User").SetElementValue("Password", new PasswordHasher<object>().HashPassword(null, "admin"));
				security.Save(securityPath);
			}
			catch
			{
				if (Directory.Exists(_contentRoot)) Directory.Delete(_contentRoot, true);
				throw;
			}

			ClientOptions.BaseAddress = new Uri("https://127.0.0.1");
		}

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			builder.UseEnvironment("Development");
			builder.UseContentRoot(_contentRoot);
			builder.ConfigureAppConfiguration((context, _) =>
			{
				if (!string.Equals(Path.GetFullPath(context.HostingEnvironment.ContentRootPath), _contentRoot, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The browser test host must use its isolated content root.");
			});
			builder.ConfigureServices(services =>
			{
				var paths = (IDasBlogPathResolver)services.Single(service => service.ServiceType == typeof(IDasBlogPathResolver)).ImplementationInstance;
				var rootPrefix = Path.GetFullPath(_contentRoot) + Path.DirectorySeparatorChar;
				foreach (var path in new[] { paths.ContentFolderPath, paths.LogFolderPath, paths.BinariesPath, paths.ThemeFolderPath })
				{
					if (!Path.GetFullPath(path).StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("Browser-test storage must remain inside its isolated content root.");
				}

				var worker = services.Single(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType == typeof(AtprotoPublicationWorker));
				services.Remove(worker);
			});
		}

		public void EnsureStarted()
		{
			try
			{
				_ = Services;
			}
			catch (InvalidCastException)
			{
				// Expected: WebApplicationFactory internally casts IServer to TestServer,
				// but we use Kestrel for real browser-based Playwright tests.
				// The host is already created and started at this point.
			}
		}

		protected override IHost CreateHost(IHostBuilder builder)
		{
			builder.ConfigureWebHost(webHostBuilder =>
			{
				webHostBuilder.UseKestrel();
				webHostBuilder.UseUrls("https://127.0.0.1:0");
			});

			_host = builder.Build();
			_host.Start();

			var server = _host.Services.GetRequiredService<IServer>();
			RootUri = server.Features.Get<IServerAddressesFeature>().Addresses.LastOrDefault();

			// Update SiteConfig.Root to match the actual server URL
			var siteConfig = _host.Services.GetService<IOptionsMonitor<SiteConfig>>();
			if (siteConfig != null && !string.IsNullOrEmpty(RootUri))
			{
				siteConfig.CurrentValue.Root = RootUri;
			}

			return _host;
		}

		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);
			if (disposing)
			{
				_host?.Dispose();
				if (_contentRoot != null && Directory.Exists(_contentRoot))
					Directory.Delete(_contentRoot, true);
			}
		}
	}
}
