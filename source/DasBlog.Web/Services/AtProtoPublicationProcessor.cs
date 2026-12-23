using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Core.Extensions;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.AtProto;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Services.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using newtelligence.DasBlog.Runtime;

namespace DasBlog.Web.Services
{
	public sealed class AtProtoPublicationProcessor : IAtprotoPublicationProcessor
	{
		private readonly IDasBlogSettings settings;
		private readonly IBlogDataService data;
		private readonly AtProtoRepositoryClient repository;
		private readonly AtProtoImageLoader images;
		private readonly AtProtoPublicationStateStore states;
		private readonly IAtProtoConnection connection;
		private readonly IMemoryCache cache;
		private readonly IFileSystemBinaryManager fileSystemBinaryManager;
		private readonly IOptionsMonitor<MetaTags> metaTagsMonitor;
		private readonly ILogger<AtProtoPublicationProcessor> logger;

		public AtProtoPublicationProcessor(IDasBlogSettings settings, IBlogDataService data, AtProtoRepositoryClient repository,
			AtProtoImageLoader images, AtProtoPublicationStateStore states, IAtProtoConnection connection, IMemoryCache cache,
			IFileSystemBinaryManager fileSystemBinaryManager, IOptionsMonitor<MetaTags> metaTagsMonitor, ILogger<AtProtoPublicationProcessor> logger)
		{
			this.settings = settings;
			this.data = data;
			this.repository = repository;
			this.images = images;
			this.states = states;
			this.connection = connection;
			this.cache = cache;
			this.fileSystemBinaryManager = fileSystemBinaryManager;
			this.metaTagsMonitor = metaTagsMonitor;
			this.logger = logger;
		}

		public async Task EnsureStandardSitePublicationAsync(SiteConfig siteConfig, MetaTags metaTags, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(siteConfig);
			ArgumentNullException.ThrowIfNull(metaTags);
			if (!siteConfig.EnableStandardSitePublication)
			{
				throw new InvalidOperationException("Enable Standard.site publication before setting it up.");
			}

			var site = new Uri(siteConfig.Root, UriKind.Absolute);
			var session = await connection.ConnectAsync(cancellationToken);
			var siteUrl = site.AbsoluteUri.TrimEnd('/');
			await EnsureStandardSitePublicationAsync(session, site, siteUrl, siteConfig.Title, siteConfig.Description, metaTags, cancellationToken);
		}

		public async Task ProcessAsync(string entryId, bool deleted, CancellationToken cancellationToken)
		{
			logger.LogInformation("Starting ATProto publication for entry {EntryId} (delete: {Deleted}).", entryId, deleted);
			var state = states.Load(entryId);
			Entry entry = null;
			if (!deleted)
			{
				lock (AtprotoPublicationMutationLock.SyncRoot)
				{
					var current = data.GetEntry(entryId);
					if (current != null && current.IsPublic)
					{
						entry = current.Clone();
					}
				}
			}

			if (entry == null || !entry.IsPublic)
			{
				await DeleteAsync(entryId, state, cancellationToken);
				return;
			}
			if (entry.CreatedUtc > DateTime.UtcNow)
			{
				await DeleteAsync(entryId, state, cancellationToken);
				throw new InvalidOperationException("The post is scheduled for a future date and will be retried after publication.");
			}

			var metaTags = metaTagsMonitor.CurrentValue;
			var standardEnabled = settings.SiteConfiguration.EnableStandardSitePublication;
			if (!entry.PublishToBluesky && !standardEnabled)
			{
				return;
			}
			var site = new Uri(settings.SiteConfiguration.Root, UriKind.Absolute);
			var canonical = new Uri(settings.RelativeToRoot(settings.GeneratePostUrl(entry)), UriKind.Absolute);
			var session = await connection.ConnectAsync(cancellationToken);
			var siteUrl = site.AbsoluteUri.TrimEnd('/');
			if (state == null)
			{
				var created = DateTime.UtcNow;
				state = new AtProtoPublicationState
				{
					AccountDid = session.Did,
					SiteUrl = siteUrl,
					AnnouncementKey = AtProtoRecordKeys.Announcement(site, entryId, created),
					AnnouncementCreatedUtc = created,
					DocumentKey = AtProtoRecordKeys.Document(site, entryId, entry.CreatedUtc)
				};
				states.Save(entryId, state);
			}
			ValidateState(state, session, siteUrl);

			var announcementUri = $"at://{session.Did}/app.bsky.feed.post/{state.AnnouncementKey}";
			var documentUri = $"at://{session.Did}/site.standard.document/{state.DocumentKey}";
			if (entry.PublishToBluesky && !string.IsNullOrWhiteSpace(entry.BlueskyPostUri) &&
				!string.Equals(entry.BlueskyPostUri.Trim(), announcementUri, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The post already references a different Bluesky post. Clear that URI before enabling automatic publication.");
			}
			if (standardEnabled && !string.IsNullOrWhiteSpace(entry.StandardSiteDocumentUri) &&
				!string.Equals(entry.StandardSiteDocumentUri.Trim(), documentUri, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The post already references a different Standard.site document. Clear that URI before enabling automatic publication.");
			}

			string publicationUri = null;
			if (standardEnabled)
			{
				logger.LogInformation("Preparing Standard.site publication for entry {EntryId}.", entryId);
				publicationUri = await EnsureStandardSitePublicationAsync(session, site, siteUrl, settings.SiteConfiguration.Title,
					settings.SiteConfiguration.Description, metaTags, cancellationToken);
			}

			var imageBlob = await UploadImageAsync(session, site, entry.ImageUrl, entryId, cancellationToken);

			AtProtoRecordReference announcement = null;
			if (entry.PublishToBluesky)
			{
				logger.LogInformation("Publishing Bluesky announcement for entry {EntryId}.", entryId);
				var thumbnail = string.IsNullOrWhiteSpace(entry.ImageUrl) ? null : imageBlob;
				var record = AtProtoRecordFactory.CreateAnnouncement(entry, canonical, thumbnail, state.AnnouncementCreatedUtc);
				state.AnnouncementAttempted = true;
				states.Save(entryId, state);
				announcement = await WriteOwnedRecordAsync(session, "app.bsky.feed.post", state.AnnouncementKey, record, "dasblogEntryId", Guid.Parse(entryId).ToString("N"), cancellationToken);
				state.AnnouncementCid = announcement.Cid;
				states.Save(entryId, state);
				logger.LogInformation("Bluesky announcement written for entry {EntryId}.", entryId);
			}
			else if (state.AnnouncementAttempted && !string.IsNullOrWhiteSpace(state.AnnouncementCid))
			{
				announcement = new AtProtoRecordReference(announcementUri, state.AnnouncementCid);
			}

			if (standardEnabled)
			{
				if (string.IsNullOrWhiteSpace(entry.ImageUrl))
				{
					var imageUrl = (entry.Content ?? string.Empty).FindHeroImage().url;
					imageBlob = await UploadImageAsync(session, site, imageUrl, entryId, cancellationToken);
				}
				logger.LogInformation("Publishing Standard.site document for entry {EntryId}.", entryId);
				var document = AtProtoRecordFactory.CreateDocument(entry, site, canonical, publicationUri, announcement, imageBlob);
				state.DocumentAttempted = true;
				states.Save(entryId, state);
				await WriteOwnedRecordAsync(session, "site.standard.document", state.DocumentKey, document, "dasblogEntryId", Guid.Parse(entryId).ToString("N"), cancellationToken);
				logger.LogInformation("Standard.site document written for entry {EntryId}.", entryId);
			}

			logger.LogInformation("Finalizing ATProto publication for entry {EntryId}.", entryId);
			lock (AtprotoPublicationMutationLock.SyncRoot)
			{
				var current = data.GetEntry(entryId);
				if (current == null || !current.IsPublic || current.CreatedUtc > DateTime.UtcNow)
				{
					return;
				}
				var update = current.Clone();
				var changed = false;
				if (announcement != null && current.PublishToBluesky && current.BlueskyPostUri != announcement.Uri)
				{
					update.BlueskyPostUri = announcement.Uri;
					changed = true;
				}
				if (standardEnabled && settings.SiteConfiguration.EnableStandardSitePublication && current.StandardSiteDocumentUri != documentUri)
				{
					update.StandardSiteDocumentUri = documentUri;
					changed = true;
				}
				if (changed)
				{
					if (data.SaveEntry(update) == EntrySaveState.Failed)
					{
						throw new InvalidOperationException("The published AT Protocol record URI could not be saved to the post.");
					}
					cache.Remove(PostListViewModelService.FrontPageCacheKey);
				}
			}
		}

		private async Task<JsonObject> UploadImageAsync(AtProtoSession session, Uri site, string imageUrl, string entryId, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(imageUrl))
			{
				return null;
			}
			if (!Uri.TryCreate(site, imageUrl, out var image) || image.Scheme != Uri.UriSchemeHttps ||
				!string.Equals(image.IdnHost, site.IdnHost, StringComparison.OrdinalIgnoreCase) || image.Port != site.Port || !string.IsNullOrEmpty(image.UserInfo))
			{
				logger.LogWarning("Skipping the external hero image for AT Protocol publication of entry {EntryId}; images must use the site's HTTPS origin.", entryId);
				return null;
			}
			var imageData = await images.LoadAsync(site, imageUrl, cancellationToken);
			return await repository.UploadImageAsync(session, imageData, cancellationToken);
		}

		private async Task<string> EnsureStandardSitePublicationAsync(AtProtoSession session, Uri site, string siteUrl, string title,
			string description, MetaTags metaTags, CancellationToken cancellationToken)
		{
			var publicationUri = metaTags.StandardSitePublicationUri?.Trim();
			if (string.IsNullOrEmpty(publicationUri))
			{
				var previousUri = metaTags.StandardSitePublicationUri;
				var key = AtProtoRecordKeys.Publication(site, DateTime.UtcNow);
				publicationUri = $"at://{session.Did}/site.standard.publication/{key}";
				metaTags.StandardSitePublicationUri = publicationUri;
				if (!fileSystemBinaryManager.SaveMetaConfig(metaTags))
				{
					metaTags.StandardSitePublicationUri = previousUri;
					throw new IOException("Unable to save the generated Standard.site publication URI.");
				}
			}

			if (!MetaTags.IsValidPublicationUri(publicationUri))
			{
				throw new InvalidOperationException("The saved Standard.site publication URI is invalid.");
			}
			var parts = publicationUri.Substring(5).Split('/');
			if (!string.Equals(parts[0], session.Did, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The Standard.site publication URI must belong to the connected account.");
			}
			if (!AtProtoRecordKeys.IsTid(parts[2]))
			{
				throw new InvalidOperationException("The Standard.site publication URI must use a valid 13-character TID record key.");
			}
			metaTagsMonitor.CurrentValue.StandardSitePublicationUri = publicationUri;
			var publication = AtProtoRecordFactory.CreatePublication(site, title, description);
			await WriteOwnedRecordAsync(session, "site.standard.publication", parts[2], publication, "dasblogSiteUrl", siteUrl, cancellationToken);
			return publicationUri;
		}

		private async Task DeleteAsync(string entryId, AtProtoPublicationState state, CancellationToken cancellationToken)
		{
			if (state == null || (!state.DocumentAttempted && !state.AnnouncementAttempted))
			{
				return;
			}
			var session = await connection.ConnectAsync(cancellationToken);
			if (!string.Equals(session.Did, state.AccountDid, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The connected AT Protocol account differs from the account that owns the published records.");
			}
			if (state.DocumentAttempted)
			{
				await DeleteOwnedRecordAsync(session, "site.standard.document", state.DocumentKey, entryId, cancellationToken);
				state.DocumentAttempted = false;
				states.Save(entryId, state);
			}
			if (state.AnnouncementAttempted)
			{
				await DeleteOwnedRecordAsync(session, "app.bsky.feed.post", state.AnnouncementKey, entryId, cancellationToken);
				state.AnnouncementAttempted = false;
				state.AnnouncementCid = null;
				states.Save(entryId, state);
			}
		}

		private async Task<AtProtoRecordReference> WriteOwnedRecordAsync(AtProtoSession session, string collection, string key,
			JsonObject record, string markerName, string markerValue, CancellationToken cancellationToken)
		{
			record[markerName] = markerValue;
			var existing = await repository.GetRecordAsync(session, collection, key, cancellationToken);
			if (existing == null)
			{
				return await repository.CreateRecordAsync(session, collection, key, record, cancellationToken);
			}
			EnsureOwned(existing, markerName, markerValue);
			return await repository.PutRecordAsync(session, collection, key, record, cancellationToken, existing.Cid);
		}

		private async Task DeleteOwnedRecordAsync(AtProtoSession session, string collection, string key, string entryId, CancellationToken cancellationToken)
		{
			var existing = await repository.GetRecordAsync(session, collection, key, cancellationToken);
			if (existing == null)
			{
				return;
			}
			EnsureOwned(existing, "dasblogEntryId", Guid.Parse(entryId).ToString("N"));
			await repository.DeleteRecordAsync(session, collection, key, cancellationToken, existing.Cid);
		}

		private static void EnsureOwned(AtProtoRemoteRecord record, string markerName, string expected)
		{
			if (record.Value[markerName] is not JsonValue marker || !marker.TryGetValue<string>(out var value) ||
				!string.Equals(value, expected, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The AT Protocol record key is already owned by another publication; no remote record was changed.");
			}
		}

		private static void ValidateState(AtProtoPublicationState state, AtProtoSession session, string siteUrl)
		{
			if (!string.Equals(state.AccountDid, session.Did, StringComparison.Ordinal) ||
				!string.Equals(state.SiteUrl, siteUrl, StringComparison.Ordinal) || state.AnnouncementCreatedUtc == default ||
				!AtProtoRecordKeys.IsTid(state.AnnouncementKey) || !AtProtoRecordKeys.IsTid(state.DocumentKey))
			{
				throw new InvalidOperationException("The saved AT Protocol publication identity does not match this account or site, or has invalid record keys. Migration is required.");
			}
		}
	}
}
