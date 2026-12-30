using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.AtProto;
using DasBlog.Web.Models.AdminViewModels;
using DasBlog.Web.Services.Interfaces;
using idunno.AtProto;
using idunno.AtProto.Authentication;
using Microsoft.Extensions.Logging;

namespace DasBlog.Web.Services
{
	public sealed class AdminSocialViewModelCreator : IAdminSocialViewModelCreator
	{
		private readonly IDasBlogSettings settings;
		private readonly AtProtoOAuthStore oauthStore;
		private readonly AtProtoFeedPublisher feedPublisher;
		private readonly ILogger<AdminSocialViewModelCreator> logger;

		public AdminSocialViewModelCreator(IDasBlogSettings settings, AtProtoOAuthStore oauthStore,
			AtProtoFeedPublisher feedPublisher, ILogger<AdminSocialViewModelCreator> logger)
		{
			this.settings = settings;
			this.oauthStore = oauthStore;
			this.feedPublisher = feedPublisher;
			this.logger = logger;
		}

		public async Task PopulateAsync(DasBlogSettingsViewModel model, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(model);

			var bluesky = new BlueskySettingsViewModel
			{
				SavedFeedServiceEnabled = settings.SiteConfiguration.EnableBlueskyFeed,
				SavedFeedUri = settings.MetaTags.BlueskyFeedUri
			};
			model.Bluesky = bluesky;

			try
			{
				bluesky.ConnectedDid = oauthStore.Load()?.Did.ToString();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException or FormatException or InvalidOperationException)
			{
				AtprotoDiagnostics.LogFailure(logger, "Could not read the Bluesky connection", exception);
				bluesky.ConnectionStateError = true;
			}

			if (model.MetaConfig != null)
			{
				var siteRoot = model.SiteConfig?.Root ?? settings.SiteConfiguration.Root;
				var feedUri = model.MetaConfig.BlueskyFeedUri;
				if (!string.IsNullOrWhiteSpace(bluesky.ConnectedDid))
				{
					var accountFeedPrefix = $"at://{bluesky.ConnectedDid}/app.bsky.feed.generator/";
					if (string.IsNullOrWhiteSpace(feedUri) || !feedUri.StartsWith(accountFeedPrefix, StringComparison.Ordinal))
					{
						feedUri = AtProtoFeedDefaults.GetFeedUri(bluesky.ConnectedDid, siteRoot);
					}
				}

				model.MetaConfig.BlueskyFeedUri = feedUri;
				if (string.IsNullOrWhiteSpace(model.MetaConfig.BlueskyFeedServiceDid))
				{
					model.MetaConfig.BlueskyFeedServiceDid = AtProtoFeedDefaults.GetServiceDid(siteRoot);
				}
			}

			if (!string.IsNullOrWhiteSpace(bluesky.ConnectedDid) && !string.IsNullOrWhiteSpace(settings.MetaTags.BlueskyFeedUri))
			{
				try
				{
					bluesky.FeedStatus = await feedPublisher.GetStatusAsync(cancellationToken);
					if (bluesky.FeedStatus == AtProtoFeedStatus.Published)
					{
						AtProtoFeedDefaults.TryGetFeedUrl(bluesky.SavedFeedUri, out var feedUrl);
						bluesky.FeedUrl = feedUrl;
					}
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
				{
					AtprotoDiagnostics.LogFailure(logger, "Could not check the Bluesky feed declaration", exception);
					bluesky.FeedStatusError = true;
				}
			}
		}
	}
}
