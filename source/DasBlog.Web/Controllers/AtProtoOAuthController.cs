using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Services.Interfaces;
using idunno.AtProto;
using idunno.AtProto.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DasBlog.Web.Controllers
{
	[Authorize(Roles = "admin")]
	[NoIndex]
	public sealed class AtProtoOAuthController : Controller
	{
		private const string CorrelationCookie = "DasBlog.Bluesky.Correlation";
		private readonly IAtProtoOAuthConnection connection;
		private readonly IFileSystemBinaryManager fileSystemBinaryManager;
		private readonly IMapper mapper;
		private readonly IOptionsMonitor<SiteConfig> siteConfigMonitor;
		private readonly IOptionsMonitor<MetaTags> metaTagsMonitor;
		private readonly IAtprotoPublicationProcessor atprotoPublicationProcessor;
		private readonly ILogger<AtProtoOAuthController> logger;

		private string CorrelationCookiePath => Request.PathBase.Add(new PathString("/admin/atproto/callback")).ToUriComponent();

		public AtProtoOAuthController(IAtProtoOAuthConnection connection, IFileSystemBinaryManager fileSystemBinaryManager, IMapper mapper,
			IOptionsMonitor<SiteConfig> siteConfigMonitor, IOptionsMonitor<MetaTags> metaTagsMonitor,
			IAtprotoPublicationProcessor atprotoPublicationProcessor, ILogger<AtProtoOAuthController> logger)
		{
			this.connection = connection;
			this.fileSystemBinaryManager = fileSystemBinaryManager;
			this.mapper = mapper;
			this.siteConfigMonitor = siteConfigMonitor;
			this.metaTagsMonitor = metaTagsMonitor;
			this.atprotoPublicationProcessor = atprotoPublicationProcessor;
			this.logger = logger;
		}

		[AllowAnonymous]
		[HttpGet("/atproto/oauth/client-metadata.json")]
		public IActionResult Metadata() => Json(connection.Metadata());

		[HttpPost("/admin/atproto/connect")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> Connect(
			[FromForm(Name = "SiteConfig.AtprotoAccountHandle")] string blueskyHandle,
			CancellationToken cancellationToken)
		{
			try
			{
				var login = await connection.BeginAsync(blueskyHandle, cancellationToken);
				var normalizedHandle = blueskyHandle.Trim();
				var siteConfig = mapper.Map<SiteConfig, SiteConfig>(siteConfigMonitor.CurrentValue);
				siteConfig.AtprotoAccountHandle = normalizedHandle;
				if (!fileSystemBinaryManager.SaveSiteConfig(siteConfig))
				{
					logger.LogError("Unable to save site configuration after validating the Bluesky account handle.");
					TempData["ErrorMessage"] = "Could not save the Bluesky handle. Check the logs and try again.";
					return RedirectToAction("Settings", "Admin");
				}
				siteConfigMonitor.CurrentValue.AtprotoAccountHandle = normalizedHandle;
				Response.Cookies.Append(CorrelationCookie, login.Correlation, new CookieOptions
				{
					HttpOnly = true,
					Secure = true,
					SameSite = SameSiteMode.Lax,
					MaxAge = TimeSpan.FromMinutes(10),
					Path = CorrelationCookiePath
				});
				return Redirect(login.StartUri.AbsoluteUri);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("Could not start Bluesky authorization or save the account handle ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "Could not start Bluesky authorization or save the handle. Check the handle and site URL, then try again; see the logs for details.";
				return RedirectToAction("Settings", "Admin");
			}
		}

		[HttpGet("/admin/atproto/callback")]
		public async Task<IActionResult> Callback(string state, CancellationToken cancellationToken)
		{
			Response.Headers.CacheControl = "no-store";
			Response.Headers["Referrer-Policy"] = "no-referrer";
			Request.Cookies.TryGetValue(CorrelationCookie, out var correlation);
			Response.Cookies.Delete(CorrelationCookie, new CookieOptions { Path = CorrelationCookiePath, Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax });

			string did;
			try
			{
				did = await connection.CompleteAsync(state, correlation, Request.QueryString.Value, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("Bluesky authorization did not complete ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "Bluesky authorization did not complete. Try connecting again and check the logs if it still fails.";
				return RedirectToAction("Settings", "Admin");
			}

			var siteConfig = siteConfigMonitor.CurrentValue;
			var metaTags = metaTagsMonitor.CurrentValue;
			var previousStandardSiteEnabled = siteConfig.EnableStandardSitePublication;
			var previousPublicationUri = metaTags.StandardSitePublicationUri;
			siteConfig.EnableStandardSitePublication = true;
			var publicationUri = metaTags.StandardSitePublicationUri?.Trim();
			if (!string.IsNullOrEmpty(publicationUri)
				&& (!MetaTags.IsValidPublicationUri(publicationUri)
					|| !string.Equals(publicationUri.Substring(5).Split('/')[0], did, StringComparison.Ordinal)))
			{
				metaTags.StandardSitePublicationUri = string.Empty;
			}

			var metaTagsSaved = false;
			var siteConfigSaved = false;
			try
			{
				if (!fileSystemBinaryManager.SaveMetaConfig(metaTags))
				{
					throw new IOException("Unable to save Standard.site metadata after connecting Bluesky.");
				}
				metaTagsSaved = true;
				if (!fileSystemBinaryManager.SaveSiteConfig(siteConfig))
				{
					throw new IOException("Unable to enable Standard.site publication after connecting Bluesky.");
				}
				siteConfigSaved = true;
				await atprotoPublicationProcessor.EnsureStandardSitePublicationAsync(siteConfig, metaTags, cancellationToken);
				TempData["SuccessMessage"] = "Bluesky connected: " + did + ". Standard.site is ready for future public posts.";
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				if (!siteConfigSaved) siteConfig.EnableStandardSitePublication = previousStandardSiteEnabled;
				if (!metaTagsSaved) metaTags.StandardSitePublicationUri = previousPublicationUri;
				throw;
			}
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				if (!siteConfigSaved) siteConfig.EnableStandardSitePublication = previousStandardSiteEnabled;
				if (!metaTagsSaved) metaTags.StandardSitePublicationUri = previousPublicationUri;
				logger.LogWarning("Bluesky connected, but Standard.site setup failed ({ErrorType}).", exception.GetType().Name);
				TempData["SuccessMessage"] = "Bluesky connected: " + did;
				TempData["ErrorMessage"] = siteConfigSaved
					? "Standard.site could not be set up. A future public-post save will retry; check the logs if it continues."
					: "Standard.site could not be enabled. Try connecting again and check the logs for details.";
			}
			return RedirectToAction("Settings", "Admin");
		}

		[HttpPost("/admin/atproto/disconnect")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> Disconnect(CancellationToken cancellationToken)
		{
			try
			{
				var siteConfig = siteConfigMonitor.CurrentValue;
				var wasStandardSiteEnabled = siteConfig.EnableStandardSitePublication;
				siteConfig.EnableStandardSitePublication = false;
				try
				{
					if (!fileSystemBinaryManager.SaveSiteConfig(siteConfig))
					{
						throw new IOException("Unable to disable Standard.site publication while disconnecting Bluesky.");
					}
				}
				catch
				{
					siteConfig.EnableStandardSitePublication = wasStandardSiteEnabled;
					throw;
				}
				await connection.DisconnectAsync(cancellationToken);
				TempData["SuccessMessage"] = "Bluesky disconnected.";
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or LogoutException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("Bluesky disconnect encountered an error ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "Disconnect encountered an error. Check the logs and verify or revoke DasBlog access in your Bluesky account.";
			}
			return RedirectToAction("Settings", "Admin");
		}
	}
}
